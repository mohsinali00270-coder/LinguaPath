using LinguaPath.Shared;

namespace LinguaPath.Application.Features.Admin;

/// <summary>
/// A seed pack: one JSON file that can carry a language, its courses (modules, lectures, questions, monthly exams),
/// placement questions, practice items and feed posts. Every part is optional except <see cref="Language"/>.
/// Imports are idempotent: items are matched by title (questions by stem), so the same file can be uploaded twice.
/// See database/seed/README.md for the full format.
/// </summary>
public sealed class SeedPack
{
    /// <summary>Must be "linguapath-seed" (guards against uploading an unrelated JSON file).</summary>
    public string? Format { get; set; }
    public int Version { get; set; } = 1;
    public string? Description { get; set; }

    public SeedLanguage? Language { get; set; }
    public List<SeedCourse> Courses { get; set; } = [];
    /// <summary>Language-wide questions (no lecture) used by the placement test (FR-L11).</summary>
    public List<SeedQuestion> PlacementQuestions { get; set; } = [];
    public List<SeedPractice> Practice { get; set; } = [];
    public List<SeedPost> Posts { get; set; } = [];
}

public sealed class SeedLanguage
{
    /// <summary>ISO 639-1 code; the language is matched (or created) by this.</summary>
    public string IsoCode { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? NativeName { get; set; }
    public TextDirection? Direction { get; set; }
    public string? TtsVoice { get; set; }
    public string? SttLocale { get; set; }
    public CefrLevel? MinLevel { get; set; }
    public CefrLevel? MaxLevel { get; set; }
    /// <summary>Left unchanged when omitted.</summary>
    public LanguageStatus? Status { get; set; }
    public int? SortOrder { get; set; }
}

public sealed class SeedCourse
{
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? CoverUrl { get; set; }
    public CefrLevel StartLevel { get; set; } = CefrLevel.A1;
    public CefrLevel EndLevel { get; set; } = CefrLevel.A2;
    public int? SortOrder { get; set; }
    public List<SeedModule> Modules { get; set; } = [];
    public List<SeedExam> Exams { get; set; } = [];
}

public sealed class SeedModule
{
    public string Title { get; set; } = string.Empty;
    public string? Objective { get; set; }
    public CefrLevel Level { get; set; } = CefrLevel.A1;
    public int MonthNo { get; set; } = 1;
    public List<SeedLecture> Lectures { get; set; } = [];
    /// <summary>Questions about the module as a whole (no single lecture).</summary>
    public List<SeedQuestion> Questions { get; set; } = [];
}

public sealed class SeedLecture
{
    public string Title { get; set; } = string.Empty;
    public string? Topic { get; set; }
    public string? Objectives { get; set; }
    /// <summary>Defaults to the module's level.</summary>
    public CefrLevel? Level { get; set; }
    public int Minutes { get; set; } = 15;
    public bool IsCore { get; set; } = true;
    public string? BodyHtml { get; set; }
    public List<SeedExample> Examples { get; set; } = [];
    public List<SeedWord> Vocabulary { get; set; } = [];
    public List<SeedLink> Links { get; set; } = [];
    public List<SeedQuestion> Questions { get; set; } = [];
    /// <summary>Optional: who presents it in the lesson player, and a real presenter video.</summary>
    public SeedPresenter? Presenter { get; set; }
}

/// <summary>Lesson player presenter: <c>{ "name": "Sara", "gender": "Female", "videoUrl": "https://…/lesson1.mp4" }</c>.</summary>
public sealed class SeedPresenter
{
    public string? Name { get; set; }
    public LinguaPath.Shared.Contracts.Tutor.TutorGender? Gender { get; set; }
    public string? VideoUrl { get; set; }
    public string? PosterUrl { get; set; }

    public Content.PresenterSeed ToSeed() => new(Name, Gender, VideoUrl, PosterUrl);
}

public sealed class SeedExample
{
    public string Text { get; set; } = string.Empty;
    public string? Translation { get; set; }
    public string? Note { get; set; }
}

public sealed class SeedWord
{
    public string Word { get; set; } = string.Empty;
    public string Meaning { get; set; } = string.Empty;
    public string? Pronunciation { get; set; }
    public string? PartOfSpeech { get; set; }
}

public sealed class SeedLink
{
    public string Title { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public LinkType Type { get; set; } = LinkType.Website;
}

/// <summary>
/// A question. Give the answers in whichever form suits the type:
/// <c>options</c> (objects with text/correct/match), <c>answers</c> (strings, all correct) or <c>pairs</c> (left → right).
/// </summary>
public sealed class SeedQuestion
{
    /// <summary>Optional id inside the file, so an exam section can pick this exact question.</summary>
    public string? Ref { get; set; }
    public QuestionType Type { get; set; } = QuestionType.MultipleChoice;
    /// <summary>Defaults from the type (Writing → Writing, Speak → Speaking, ListenChoose → Listening, else Vocabulary).</summary>
    public Skill? Skill { get; set; }
    /// <summary>Defaults to the lecture's (or module's) level.</summary>
    public CefrLevel? Level { get; set; }
    public int Difficulty { get; set; } = 2;
    public int Points { get; set; } = 1;
    public string Stem { get; set; } = string.Empty;
    public string? Prompt { get; set; }
    public string? MediaUrl { get; set; }
    public string? Explanation { get; set; }
    public List<SeedOption> Options { get; set; } = [];
    public List<string> Answers { get; set; } = [];
    public Dictionary<string, string> Pairs { get; set; } = new();
}

public sealed class SeedOption
{
    public string Text { get; set; } = string.Empty;
    public bool Correct { get; set; }
    public string? Match { get; set; }
}

public sealed class SeedExam
{
    public string Title { get; set; } = string.Empty;
    public int MonthNo { get; set; } = 1;
    public string? Instructions { get; set; }
    public int TimeLimitMinutes { get; set; } = 45;
    public int? PassMark { get; set; }
    public List<SeedExamSection> Sections { get; set; } = [];
}

public sealed class SeedExamSection
{
    public string Title { get; set; } = string.Empty;
    /// <summary>Random sections draw published questions of this skill from the month's lectures.</summary>
    public Skill? Skill { get; set; }
    public QuestionType? QuestionType { get; set; }
    public int Count { get; set; } = 5;
    /// <summary>When given, the section is Fixed and holds exactly these questions (their "ref" values).</summary>
    public List<string> Questions { get; set; } = [];
}

public sealed class SeedPractice
{
    public PracticeType Type { get; set; }
    public CefrLevel Level { get; set; } = CefrLevel.A1;
    public string Title { get; set; } = string.Empty;
    public string? Topic { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? Translation { get; set; }
    /// <summary>Reading comprehension questions; <c>correct</c> is the 0-based index of the right option.</summary>
    public List<SeedReadingQuestion> Questions { get; set; } = [];
}

public sealed class SeedReadingQuestion
{
    public string Question { get; set; } = string.Empty;
    public List<string> Options { get; set; } = [];
    public int Correct { get; set; }
    public string? Explanation { get; set; }
}

public sealed class SeedPost
{
    public PostType Type { get; set; } = PostType.Tip;
    public string Title { get; set; } = string.Empty;
    public string? Body { get; set; }
    public string? Url { get; set; }
    public string? ImageUrl { get; set; }
    public CefrLevel? Level { get; set; }
    public string? Tags { get; set; }
    public bool Pinned { get; set; }
    public SeedPresenter? Presenter { get; set; }
}

/// <summary>How an upload is applied.</summary>
/// <param name="Publish">Imported content goes live (Published); otherwise it lands as Draft for review.</param>
/// <param name="UpdateExisting">Items that already exist are overwritten from the file; otherwise they are skipped.</param>
/// <param name="DryRun">Check the file and report what would happen without saving anything.</param>
public sealed record SeedImportOptions(bool Publish, bool UpdateExisting, bool DryRun);

public sealed class SeedCounter
{
    public int Created { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
    public override string ToString() => $"{Created} added, {Updated} updated, {Skipped} skipped";
}

public sealed class SeedImportReport
{
    public string FileName { get; set; } = string.Empty;
    public bool DryRun { get; set; }
    public bool Saved { get; set; }
    public string? Language { get; set; }
    public SortedDictionary<string, SeedCounter> Counts { get; } = new(StringComparer.Ordinal);
    public List<string> Errors { get; } = [];
    public List<string> Warnings { get; } = [];

    public SeedCounter this[string kind] => Counts.TryGetValue(kind, out var c) ? c : Counts[kind] = new SeedCounter();
}
