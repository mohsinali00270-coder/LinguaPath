using System.Text.Json;
using System.Text.Json.Serialization;
using LinguaPath.Application.Common;
using LinguaPath.Application.Common.Interfaces;
using LinguaPath.Application.Features.Practice;
using LinguaPath.Domain.Entities;
using LinguaPath.Shared;
using Microsoft.EntityFrameworkCore;

namespace LinguaPath.Application.Features.Admin;

/// <summary>Imports seed packs (JSON) uploaded on the admin "Data seeding" page.</summary>
public interface ISeedImportService
{
    Task<SeedImportReport> ImportAsync(string fileName, Stream json, SeedImportOptions options, CancellationToken ct = default);
}

internal sealed class SeedImportService(
    IApplicationDbContext db,
    IQuestionAdminService questionRules,
    IHtmlSanitizerService sanitizer,
    IAuditLogger audit,
    TimeProvider clock,
    Content.INarrationService narration) : ISeedImportService
{
    public const string FormatName = "linguapath-seed";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<SeedImportReport> ImportAsync(string fileName, Stream json, SeedImportOptions options, CancellationToken ct = default)
    {
        var report = new SeedImportReport { FileName = fileName, DryRun = options.DryRun };

        SeedPack? pack;
        try
        {
            pack = await JsonSerializer.DeserializeAsync<SeedPack>(json, Json, ct);
        }
        catch (JsonException ex)
        {
            report.Errors.Add($"The file isn't a valid seed pack: {ex.Message}");
            return report;
        }

        if (pack is null)
        {
            report.Errors.Add("The file is empty.");
            return report;
        }

        Validate(pack, report);
        if (report.Errors.Count > 0) return report;

        var run = new Run(db, sanitizer, pack, options, report, clock.GetUtcNow());
        await run.ApplyAsync(ct);
        if (report.Errors.Count > 0 || options.DryRun) return report;

        await db.SaveChangesAsync(ct);
        report.Saved = true;

        // Lesson player: scenes (and presenter/video from the file) are made now, at seeding time.
        var scenes = report["Lesson player scenes"];
        void Count(Content.NarrationChange change)
        {
            if (change == Content.NarrationChange.Created) scenes.Created++;
            else if (change == Content.NarrationChange.Updated) scenes.Updated++;
            else scenes.Skipped++;
        }
        foreach (var (lecture, presenter) in run.NarratedLectures.DistinctBy(x => x.Lecture.Id))
        {
            if (string.IsNullOrWhiteSpace(lecture.BodyHtml) && presenter is null) continue;
            Count(await narration.ApplySeedAsync(Shared.Contracts.Narration.NarrationTarget.Lecture, lecture.Id, presenter?.ToSeed(), ct));
        }
        foreach (var (post, presenter) in run.NarratedPosts.DistinctBy(x => x.Post.Id))
        {
            if (string.IsNullOrWhiteSpace(post.Body) && presenter is null) continue;
            Count(await narration.ApplySeedAsync(Shared.Contracts.Narration.NarrationTarget.Post, post.Id, presenter?.ToSeed(), ct));
        }
        await audit.LogAsync("SeedImported", "SeedPack", fileName, newValues: new
        {
            report.Language,
            options.Publish,
            options.UpdateExisting,
            Counts = report.Counts.ToDictionary(c => c.Key, c => c.Value.ToString())
        }, ct: ct);
        return report;
    }

    // ---------------------------------------------------------------- validation (nothing is touched until it passes)

    private void Validate(SeedPack pack, SeedImportReport report)
    {
        if (!string.Equals(pack.Format, FormatName, StringComparison.OrdinalIgnoreCase))
            report.Errors.Add($"\"format\" must be \"{FormatName}\".");
        if (pack.Language is null || string.IsNullOrWhiteSpace(pack.Language.IsoCode))
        {
            report.Errors.Add("\"language.isoCode\" is required (e.g. \"en\").");
            return;
        }

        var refs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var course in pack.Courses)
        {
            var cPath = $"Course \"{course.Title}\"";
            if (string.IsNullOrWhiteSpace(course.Title)) report.Errors.Add("A course has no title.");
            if (course.EndLevel < course.StartLevel) report.Errors.Add($"{cPath}: endLevel is below startLevel.");
            Duplicates(course.Modules.Select(m => m.Title), $"{cPath}: module", report);

            foreach (var module in course.Modules)
            {
                var mPath = $"{cPath} › module \"{module.Title}\"";
                if (string.IsNullOrWhiteSpace(module.Title)) report.Errors.Add($"{cPath}: a module has no title.");
                if (module.MonthNo < 1) report.Errors.Add($"{mPath}: monthNo must be 1 or more.");
                Duplicates(module.Lectures.Select(l => l.Title), $"{mPath}: lecture", report);
                ValidateQuestions(module.Questions, mPath, refs, report);

                foreach (var lecture in module.Lectures)
                {
                    var lPath = $"{mPath} › lecture \"{lecture.Title}\"";
                    if (string.IsNullOrWhiteSpace(lecture.Title)) report.Errors.Add($"{mPath}: a lecture has no title.");
                    if (lecture.Minutes is < 1 or > 240) report.Errors.Add($"{lPath}: minutes must be 1-240.");
                    if (lecture.Examples.Any(e => string.IsNullOrWhiteSpace(e.Text))) report.Errors.Add($"{lPath}: an example has no text.");
                    if (lecture.Vocabulary.Any(v => string.IsNullOrWhiteSpace(v.Word) || string.IsNullOrWhiteSpace(v.Meaning)))
                        report.Errors.Add($"{lPath}: every vocabulary item needs a word and a meaning.");
                    if (lecture.Links.Any(l => !Uri.TryCreate(l.Url, UriKind.Absolute, out _)))
                        report.Errors.Add($"{lPath}: every link needs an absolute URL.");
                    if (string.IsNullOrWhiteSpace(lecture.BodyHtml)) report.Warnings.Add($"{lPath}: no bodyHtml, so learners will see an empty lecture.");
                    if (lecture.Presenter?.VideoUrl is { Length: > 0 } video && !Content.NarrationRules.IsVideoLink(video))
                        report.Errors.Add($"{lPath}: presenter.videoUrl must be an https link to an MP4/WebM file or a YouTube video.");
                    ValidateQuestions(lecture.Questions, lPath, refs, report);
                }
            }

            Duplicates(course.Exams.Select(e => e.Title), $"{cPath}: exam", report);
            var months = course.Modules.Select(m => m.MonthNo).ToHashSet();
            foreach (var exam in course.Exams)
            {
                var ePath = $"{cPath} › exam \"{exam.Title}\"";
                if (string.IsNullOrWhiteSpace(exam.Title)) report.Errors.Add($"{cPath}: an exam has no title.");
                if (!months.Contains(exam.MonthNo)) report.Warnings.Add($"{ePath}: no module in this file has monthNo {exam.MonthNo}.");
                if (exam.Sections.Count == 0) report.Errors.Add($"{ePath}: add at least one section.");
                foreach (var section in exam.Sections)
                {
                    if (section.Count < 1) report.Errors.Add($"{ePath} › section \"{section.Title}\": count must be 1 or more.");
                    foreach (var r in section.Questions.Where(r => !refs.Contains(r)))
                        report.Errors.Add($"{ePath} › section \"{section.Title}\": no question has ref \"{r}\".");
                }
            }
        }

        ValidateQuestions(pack.PlacementQuestions, "Placement questions", refs, report);
        for (var i = 0; i < pack.PlacementQuestions.Count; i++)
        {
            var q = pack.PlacementQuestions[i];
            if (q.Level is null) report.Errors.Add($"Placement questions › question {i + 1}: give a level (the test picks questions per CEFR level).");
            if (q.Type is QuestionType.Writing or QuestionType.Speak)
                report.Warnings.Add($"Placement questions › question {i + 1}: writing and speaking questions are never used by the placement test.");
        }

        Duplicates(pack.Practice.Select(p => $"{p.Type}: {p.Title}"), "Practice item", report);
        foreach (var p in pack.Practice)
        {
            var pPath = $"Practice \"{p.Title}\"";
            if (!Enum.IsDefined(p.Type)) report.Errors.Add($"{pPath}: give a type (Read, Write, Speak, Listen or Conversation).");
            if (string.IsNullOrWhiteSpace(p.Title) || string.IsNullOrWhiteSpace(p.Text)) report.Errors.Add($"{pPath}: title and text are required.");
            foreach (var q in p.Questions)
            {
                if (q.Options.Count < 2 || q.Correct < 0 || q.Correct >= q.Options.Count)
                    report.Errors.Add($"{pPath} › \"{q.Question}\": needs 2+ options and \"correct\" must be a 0-based index into them.");
            }
            if (p.Type != PracticeType.Read && p.Questions.Count > 0)
                report.Warnings.Add($"{pPath}: only reading items use comprehension questions.");
        }

        foreach (var post in pack.Posts.Where(p => string.IsNullOrWhiteSpace(p.Title)))
            report.Errors.Add("A post has no title.");
    }

    private void ValidateQuestions(List<SeedQuestion> questions, string path, HashSet<string> refs, SeedImportReport report)
    {
        for (var i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            var qPath = $"{path} › question {i + 1} ({q.Type})";
            if (!string.IsNullOrWhiteSpace(q.Ref) && !refs.Add(q.Ref)) report.Errors.Add($"{qPath}: ref \"{q.Ref}\" is used twice.");
            if (q.Difficulty is < 1 or > 5) report.Errors.Add($"{qPath}: difficulty must be 1-5.");
            if (q.Points is < 1 or > 20) report.Errors.Add($"{qPath}: points must be 1-20.");
            if (string.IsNullOrWhiteSpace(q.Stem)) report.Errors.Add($"{qPath}: stem is required.");
            foreach (var (field, messages) in questionRules.Validate(ToInput(q)))
            foreach (var message in messages)
                report.Errors.Add($"{qPath} [{field}]: {message}");
        }
    }

    private static void Duplicates(IEnumerable<string> names, string what, SeedImportReport report)
    {
        foreach (var dup in names.GroupBy(n => n.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            report.Errors.Add($"{what} \"{dup.Key}\" appears {dup.Count()} times.");
    }

    private static QuestionInput ToInput(SeedQuestion q) => new()
    {
        Type = q.Type,
        Stem = q.Stem ?? string.Empty,
        Prompt = q.Prompt,
        MediaUrl = q.MediaUrl,
        Options = Options(q).Select(o => new OptionInput { Text = o.Text, IsCorrect = o.Correct, MatchKey = o.Match }).ToList()
    };

    /// <summary>The question's answers, whichever of options / answers / pairs the file used.</summary>
    private static List<SeedOption> Options(SeedQuestion q)
    {
        var list = new List<SeedOption>(q.Options);
        list.AddRange(q.Answers.Select(a => new SeedOption { Text = a, Correct = true }));
        list.AddRange(q.Pairs.Select(p => new SeedOption { Text = p.Key, Correct = true, Match = p.Value }));
        if (q.Type == QuestionType.TrueFalse && list.Count == 1)
        {
            // Shorthand: "answers": ["True"] → True/False with that one correct.
            var correct = list[0].Text.Trim();
            list = new[] { "True", "False" }.Select(t => new SeedOption { Text = t, Correct = t.Equals(correct, StringComparison.OrdinalIgnoreCase) }).ToList();
        }
        return list;
    }

    private static Skill DefaultSkill(QuestionType type) => type switch
    {
        QuestionType.Writing => Skill.Writing,
        QuestionType.Speak => Skill.Speaking,
        QuestionType.ListenChoose => Skill.Listening,
        QuestionType.ReorderWords => Skill.Grammar,
        QuestionType.Translate => Skill.Reading,
        _ => Skill.Vocabulary
    };

    // ---------------------------------------------------------------- apply

    private sealed class Run(IApplicationDbContext db, IHtmlSanitizerService sanitizer, SeedPack pack, SeedImportOptions options, SeedImportReport report, DateTimeOffset now)
    {
        private readonly IApplicationDbContext _db = db;
        private readonly ContentStatus _status = options.Publish ? ContentStatus.Published : ContentStatus.Draft;
        private readonly Dictionary<string, Question> _refs = new(StringComparer.Ordinal);

        /// <summary>Lectures and posts with text, for the lesson player's scenes once the import is saved.</summary>
        public List<(Lecture Lecture, SeedPresenter? Presenter)> NarratedLectures { get; } = [];
        public List<(Post Post, SeedPresenter? Presenter)> NarratedPosts { get; } = [];
        private List<Question> _existingQuestions = [];
        private Language _language = null!;

        public async Task ApplyAsync(CancellationToken ct)
        {
            _language = await LanguageAsync(pack.Language!, ct);
            report.Language = $"{_language.Name} ({_language.IsoCode})";
            if (_language.Id != 0)
            {
                _existingQuestions = await _db.Questions.Include(q => q.Options)
                    .Where(q => q.LanguageId == _language.Id && !q.IsDeleted).ToListAsync(ct);
            }

            foreach (var course in pack.Courses) await CourseAsync(course, ct);
            foreach (var q in pack.PlacementQuestions) Question(q, null, null, null, q.Level ?? CefrLevel.A1);
            foreach (var p in pack.Practice) await PracticeAsync(p, ct);
            foreach (var p in pack.Posts) await PostAsync(p, ct);
        }

        private async Task<Language> LanguageAsync(SeedLanguage s, CancellationToken ct)
        {
            var iso = s.IsoCode.Trim().ToLowerInvariant();
            var language = await _db.Languages.FirstOrDefaultAsync(l => l.IsoCode == iso && !l.IsDeleted, ct);
            if (language is null)
            {
                if (string.IsNullOrWhiteSpace(s.Name))
                {
                    report.Errors.Add($"Language \"{iso}\" doesn't exist yet: give \"language.name\" to create it.");
                    return new Language { Name = iso, IsoCode = iso };
                }
                language = new Language { IsoCode = iso, Name = s.Name.Trim(), NativeName = (s.NativeName ?? s.Name).Trim(), CreatedAt = now };
                _db.Languages.Add(language);
                report["Languages"].Created++;
            }
            else if (HasLanguageChanges(s))
            {
                report["Languages"].Updated++;
            }
            else
            {
                report["Languages"].Skipped++;
            }

            if (!string.IsNullOrWhiteSpace(s.Name)) language.Name = s.Name.Trim();
            if (!string.IsNullOrWhiteSpace(s.NativeName)) language.NativeName = s.NativeName.Trim();
            if (s.Direction is { } dir) language.Direction = dir;
            if (!string.IsNullOrWhiteSpace(s.TtsVoice)) language.TtsVoice = s.TtsVoice.Trim();
            if (!string.IsNullOrWhiteSpace(s.SttLocale)) language.SttLocale = s.SttLocale.Trim();
            if (s.MinLevel is { } min) language.MinLevel = min;
            if (s.MaxLevel is { } max) language.MaxLevel = max;
            if (s.Status is { } status) language.Status = status;
            if (s.SortOrder is { } order) language.SortOrder = order;
            if (language.Id != 0) language.UpdatedAt = now;
            return language;
        }

        private static bool HasLanguageChanges(SeedLanguage s) =>
            s.Name is not null || s.NativeName is not null || s.Direction is not null || s.TtsVoice is not null || s.SttLocale is not null ||
            s.MinLevel is not null || s.MaxLevel is not null || s.Status is not null || s.SortOrder is not null;

        private async Task CourseAsync(SeedCourse s, CancellationToken ct)
        {
            var title = s.Title.Trim();
            Course? course = null;
            if (_language.Id != 0)
            {
                course = await _db.Courses.Include(c => c.Modules)
                    .FirstOrDefaultAsync(c => c.LanguageId == _language.Id && c.Title == title && !c.IsDeleted, ct);
            }

            if (course is null)
            {
                course = new Course { Language = _language, Title = title, Source = ContentSource.Manual, CreatedAt = now };
                _db.Courses.Add(course);
                Fill(course, s);
                report["Courses"].Created++;
            }
            else if (options.UpdateExisting)
            {
                Fill(course, s);
                course.UpdatedAt = now;
                report["Courses"].Updated++;
            }
            else
            {
                report["Courses"].Skipped++;
            }

            var lectures = course.Id == 0
                ? []
                : await _db.Lectures.Where(l => l.Module.CourseId == course.Id && !l.IsDeleted).ToListAsync(ct);

            for (var m = 0; m < s.Modules.Count; m++)
                await ModuleAsync(course, s.Modules[m], m + 1, lectures, ct);

            foreach (var exam in s.Exams) await ExamAsync(course, exam, ct);
        }

        private void Fill(Course course, SeedCourse s)
        {
            course.Description = s.Description;
            course.CoverUrl = s.CoverUrl;
            course.StartLevel = s.StartLevel;
            course.EndLevel = s.EndLevel;
            course.SortOrder = s.SortOrder ?? course.SortOrder;
            if (course.Id == 0 || options.Publish) course.Status = _status;
            if (options.Publish) course.PublishedAt ??= now;
        }

        private async Task ModuleAsync(Course course, SeedModule s, int order, List<Lecture> existingLectures, CancellationToken ct)
        {
            var title = s.Title.Trim();
            var module = course.Modules.FirstOrDefault(x => !x.IsDeleted && string.Equals(x.Title, title, StringComparison.OrdinalIgnoreCase));
            if (module is null)
            {
                module = new CourseModule { Title = title, CreatedAt = now };
                course.Modules.Add(module);
                FillModule(module, s, order);
                report["Modules"].Created++;
            }
            else if (options.UpdateExisting)
            {
                FillModule(module, s, order);
                module.UpdatedAt = now;
                report["Modules"].Updated++;
            }
            else
            {
                report["Modules"].Skipped++;
            }

            for (var l = 0; l < s.Lectures.Count; l++)
            {
                var sl = s.Lectures[l];
                var lecture = await LectureAsync(module, sl, l + 1, s.Level, existingLectures, ct);
                NarratedLectures.Add((lecture, sl.Presenter));
                foreach (var q in sl.Questions) Question(q, course, module, lecture, sl.Level ?? s.Level);
            }
            foreach (var q in s.Questions) Question(q, course, module, null, s.Level);
        }

        private static void FillModule(CourseModule module, SeedModule s, int order)
        {
            module.Objective = s.Objective;
            module.Level = s.Level;
            module.MonthNo = s.MonthNo;
            module.SortOrder = order;
        }

        private async Task<Lecture> LectureAsync(CourseModule module, SeedLecture s, int order, CefrLevel moduleLevel,
            List<Lecture> existing, CancellationToken ct)
        {
            var title = s.Title.Trim();
            var lecture = module.Id == 0
                ? null
                : existing.FirstOrDefault(l => l.ModuleId == module.Id && string.Equals(l.Title, title, StringComparison.OrdinalIgnoreCase));

            if (lecture is null)
            {
                lecture = new Lecture { Title = title, Source = ContentSource.Manual, CreatedAt = now };
                module.Lectures.Add(lecture);
                FillLecture(lecture, s, order, moduleLevel);
                report["Lectures"].Created++;
                return lecture;
            }

            if (!options.UpdateExisting)
            {
                report["Lectures"].Skipped++;
                return lecture;
            }

            // Replace the extras so the lecture matches the file exactly.
            _db.LectureExamples.RemoveRange(await _db.LectureExamples.Where(e => e.LectureId == lecture.Id).ToListAsync(ct));
            _db.LectureVocabulary.RemoveRange(await _db.LectureVocabulary.Where(e => e.LectureId == lecture.Id).ToListAsync(ct));
            _db.LectureLinks.RemoveRange(await _db.LectureLinks.Where(e => e.LectureId == lecture.Id).ToListAsync(ct));
            lecture.Examples.Clear();
            lecture.Vocabulary.Clear();
            lecture.Links.Clear();
            var oldBody = lecture.BodyHtml;
            FillLecture(lecture, s, order, moduleLevel);
            if (oldBody != lecture.BodyHtml) lecture.Version++;
            lecture.UpdatedAt = now;
            report["Lectures"].Updated++;
            return lecture;
        }

        private void FillLecture(Lecture lecture, SeedLecture s, int order, CefrLevel moduleLevel)
        {
            lecture.Topic = s.Topic;
            lecture.Objectives = s.Objectives;
            lecture.Level = s.Level ?? moduleLevel;
            lecture.EstimatedMinutes = s.Minutes;
            lecture.IsCore = s.IsCore;
            lecture.SortOrder = order;
            lecture.BodyHtml = string.IsNullOrWhiteSpace(s.BodyHtml) ? lecture.BodyHtml : sanitizer.Sanitize(s.BodyHtml.Trim());
            if (lecture.Id == 0 || options.Publish) lecture.Status = _status;
            if (options.Publish) lecture.PublishedAt ??= now;

            for (var i = 0; i < s.Examples.Count; i++)
                lecture.Examples.Add(new LectureExample { TargetText = s.Examples[i].Text.Trim(), Translation = s.Examples[i].Translation, Note = s.Examples[i].Note, SortOrder = i + 1 });
            for (var i = 0; i < s.Vocabulary.Count; i++)
            {
                var v = s.Vocabulary[i];
                lecture.Vocabulary.Add(new LectureVocabulary
                {
                    Word = v.Word.Trim(), Meaning = v.Meaning.Trim(), Pronunciation = v.Pronunciation, PartOfSpeech = v.PartOfSpeech, SortOrder = i + 1
                });
            }
            for (var i = 0; i < s.Links.Count; i++)
                lecture.Links.Add(new LectureLink { Title = s.Links[i].Title, Url = s.Links[i].Url, LinkType = s.Links[i].Type, SortOrder = i + 1 });
        }

        private void Question(SeedQuestion s, Course? course, CourseModule? module, Lecture? lecture, CefrLevel defaultLevel)
        {
            var stem = s.Stem.Trim();
            var prompt = string.IsNullOrWhiteSpace(s.Prompt) ? null : s.Prompt.Trim();
            var existing = lecture?.Id == 0 || (lecture is null && module?.Id == 0)
                ? null
                : _existingQuestions.FirstOrDefault(q =>
                    q.Type == s.Type && q.Stem == stem && q.Prompt == prompt &&
                    (lecture is not null ? q.LectureId == lecture.Id
                        : module is not null ? q.LectureId == null && q.ModuleId == module.Id
                        : q.LectureId == null && q.ModuleId == null && q.CourseId == null));

            Question question;
            if (existing is null)
            {
                question = new Question
                {
                    Language = _language, Course = course, Module = module, Lecture = lecture,
                    Type = s.Type, Stem = stem, Prompt = prompt, Status = _status, Source = ContentSource.Manual, CreatedAt = now
                };
                FillQuestion(question, s, defaultLevel);
                _db.Questions.Add(question);
                report[lecture is null && module is null ? "Placement questions" : "Questions"].Created++;
            }
            else if (options.UpdateExisting)
            {
                question = existing;
                if (question.TimesAnswered == 0)
                {
                    var old = question.Options.ToList();
                    question.Options.Clear();
                    _db.QuestionOptions.RemoveRange(old);
                }
                else
                {
                    report.Warnings.Add($"Question \"{Short(stem)}\" has been answered by learners, so its options were kept.");
                }
                FillQuestion(question, s, defaultLevel, keepOptions: question.TimesAnswered > 0);
                if (options.Publish) question.Status = ContentStatus.Published;
                question.Version++;
                question.UpdatedAt = now;
                report[lecture is null && module is null ? "Placement questions" : "Questions"].Updated++;
            }
            else
            {
                question = existing;
                report[lecture is null && module is null ? "Placement questions" : "Questions"].Skipped++;
            }

            if (!string.IsNullOrWhiteSpace(s.Ref)) _refs[s.Ref] = question;
        }

        private static void FillQuestion(Question q, SeedQuestion s, CefrLevel defaultLevel, bool keepOptions = false)
        {
            q.Skill = s.Skill ?? DefaultSkill(s.Type);
            q.Level = s.Level ?? defaultLevel;
            q.Difficulty = s.Difficulty;
            q.Points = s.Points;
            q.MediaUrl = s.MediaUrl;
            q.Explanation = s.Explanation;
            if (keepOptions) return;
            var order = 0;
            foreach (var o in Options(s).Where(o => !string.IsNullOrWhiteSpace(o.Text)))
                q.Options.Add(new QuestionOption { Text = o.Text.Trim(), IsCorrect = o.Correct, MatchKey = o.Match?.Trim(), SortOrder = ++order });
        }

        private async Task ExamAsync(Course course, SeedExam s, CancellationToken ct)
        {
            var title = s.Title.Trim();
            Quiz? quiz = null;
            if (course.Id != 0)
            {
                quiz = await _db.Quizzes.Include(q => q.Sections)
                    .FirstOrDefaultAsync(q => q.CourseId == course.Id && q.Type == QuizType.Monthly && q.Title == title && !q.IsDeleted, ct);
            }

            if (quiz is null)
            {
                quiz = new Quiz { Course = course, Type = QuizType.Monthly, Title = title, Status = _status, CreatedAt = now };
                _db.Quizzes.Add(quiz);
                report["Exams"].Created++;
            }
            else if (options.UpdateExisting)
            {
                var old = quiz.Sections.ToList();
                quiz.Sections.Clear();
                _db.QuizSections.RemoveRange(old);
                if (options.Publish) quiz.Status = ContentStatus.Published;
                quiz.UpdatedAt = now;
                report["Exams"].Updated++;
            }
            else
            {
                report["Exams"].Skipped++;
                return;
            }

            quiz.MonthNo = s.MonthNo;
            quiz.Instructions = s.Instructions;
            quiz.TimeLimitMinutes = s.TimeLimitMinutes;
            quiz.PassMark = s.PassMark;
            for (var i = 0; i < s.Sections.Count; i++)
            {
                var ss = s.Sections[i];
                var section = new QuizSection
                {
                    Title = ss.Title, Skill = ss.Skill, QuestionType = ss.QuestionType, SortOrder = i + 1,
                    SelectionMode = ss.Questions.Count > 0 ? SelectionMode.Fixed : SelectionMode.Random,
                    QuestionCount = ss.Questions.Count > 0 ? ss.Questions.Count : ss.Count
                };
                for (var j = 0; j < ss.Questions.Count; j++)
                    section.Questions.Add(new QuizQuestion { Question = _refs[ss.Questions[j]], SortOrder = j + 1 });
                quiz.Sections.Add(section);
            }
        }

        private async Task PracticeAsync(SeedPractice s, CancellationToken ct)
        {
            var title = s.Title.Trim();
            PracticeItem? item = null;
            if (_language.Id != 0)
            {
                item = await _db.PracticeItems.FirstOrDefaultAsync(p =>
                    p.LanguageId == _language.Id && p.Type == s.Type && p.Title == title && !p.IsDeleted, ct);
            }

            if (item is null)
            {
                item = new PracticeItem { Language = _language, Type = s.Type, Title = title, Status = _status, Source = ContentSource.Manual, CreatedAt = now };
                _db.PracticeItems.Add(item);
                report["Practice items"].Created++;
            }
            else if (options.UpdateExisting)
            {
                if (options.Publish) item.Status = ContentStatus.Published;
                item.UpdatedAt = now;
                report["Practice items"].Updated++;
            }
            else
            {
                report["Practice items"].Skipped++;
                return;
            }

            item.Level = s.Level;
            item.Topic = s.Topic;
            item.Text = s.Text.Trim();
            item.Translation = s.Translation;
            item.QuestionsJson = s.Questions.Count == 0
                ? null
                : ReadingQuestions.Serialize(s.Questions.Select(q => new ReadingQuestions.Stored
                {
                    Question = q.Question, Options = q.Options, Correct = q.Correct, Explanation = q.Explanation
                }));
        }

        private async Task PostAsync(SeedPost s, CancellationToken ct)
        {
            var title = s.Title.Trim();
            Post? post = null;
            if (_language.Id != 0)
                post = await _db.Posts.FirstOrDefaultAsync(p => p.LanguageId == _language.Id && p.Title == title && !p.IsDeleted, ct);

            if (post is null)
            {
                post = new Post { Language = _language, Title = title, Status = _status, Source = ContentSource.Manual, CreatedAt = now };
                _db.Posts.Add(post);
                report["Posts"].Created++;
            }
            else if (options.UpdateExisting)
            {
                if (options.Publish) post.Status = ContentStatus.Published;
                post.UpdatedAt = now;
                report["Posts"].Updated++;
            }
            else
            {
                report["Posts"].Skipped++;
                return;
            }

            post.PostType = s.Type;
            post.Body = s.Body;
            post.Url = s.Url;
            post.ImageUrl = s.ImageUrl;
            post.Level = s.Level;
            post.Tags = s.Tags;
            post.IsPinned = s.Pinned;
            NarratedPosts.Add((post, s.Presenter));
            if (options.Publish) post.PublishAt ??= now;
        }

        private static string Short(string text) => text.Length <= 60 ? text : text[..57] + "...";
    }
}
