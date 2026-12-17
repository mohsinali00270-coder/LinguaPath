using System.Net;
using System.Text;
using LinguaPath.Application.Features.Admin;
using LinguaPath.Application.Features.Content;
using LinguaPath.Domain.Entities;
using LinguaPath.Infrastructure.Persistence;
using LinguaPath.Shared;
using LinguaPath.Shared.Contracts.Auth;
using LinguaPath.Shared.Contracts.Learning;
using LinguaPath.Shared.Contracts.Narration;
using LinguaPath.Shared.Contracts.Tutor;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LinguaPath.IntegrationTests;

/// <summary>Lesson player: scenes made when lectures/stories are saved or seeded, presenter and video settings, learner access.</summary>
public sealed class NarrationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Password = "Learner123";

    private const string Body = """
        <h2>En la cafetería</h2>
        <p>Hoy aprendemos a pedir un café. Es muy fácil. ¿Estás listo?</p>
        <p>Camarero: ¡Hola! ¿Qué desea?<br>Ana: Un café, por favor.<br>Camarero: Son dos euros.</p>
        <blockquote>Usa "por favor" para ser amable.</blockquote>
        <table><tr><th>Español</th><th>English</th></tr><tr><td>café</td><td>coffee</td></tr></table>
        """;

    private async Task<(int CourseId, int First, int Second, int Story, int Draft)> SeedAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var iso = "n" + Guid.NewGuid().ToString("N")[..5];
        var language = new Language { Name = "Lang " + iso, NativeName = iso, IsoCode = iso, SttLocale = "es-ES", Status = LanguageStatus.Published, MaxLevel = CefrLevel.A2 };
        var course = new Course { Language = language, Title = "Player course", StartLevel = CefrLevel.A1, EndLevel = CefrLevel.A2, Status = ContentStatus.Published };
        var module = new CourseModule { Title = "Month one", Level = CefrLevel.A1, MonthNo = 1, SortOrder = 1 };
        var first = new Lecture { Title = "Pedir un café", EstimatedMinutes = 10, IsCore = true, SortOrder = 1, Level = CefrLevel.A1, Status = ContentStatus.Published, BodyHtml = Body };
        first.Examples.Add(new LectureExample { TargetText = "Un té, por favor.", Translation = "A tea, please.", SortOrder = 1 });
        first.Vocabulary.Add(new LectureVocabulary { Word = "la cuenta", Meaning = "the bill", SortOrder = 1 });
        var second = new Lecture { Title = "Locked one", EstimatedMinutes = 10, IsCore = true, SortOrder = 2, Level = CefrLevel.A1, Status = ContentStatus.Published, BodyHtml = "<p>Later.</p>" };
        module.Lectures.Add(first);
        module.Lectures.Add(second);
        course.Modules.Add(module);
        db.Courses.Add(course);
        var story = new Post
        {
            Language = language, PostType = PostType.Story, Title = "Story: el tren", Status = ContentStatus.Published, PublishAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            Body = "Luis llega a la estación.\nLuis: ¿A qué hora sale el tren?\nMaría: A las ocho.\nLuis corre. ¡Qué suerte!"
        };
        var draft = new Post { Language = language, PostType = PostType.Story, Title = "Draft story", Status = ContentStatus.Draft, Body = "Not yet." };
        db.Posts.AddRange(story, draft);
        await db.SaveChangesAsync();
        return (course.Id, first.Id, second.Id, story.Id, draft.Id);
    }

    private async Task<HttpClient> LearnerAsync(int? courseId)
    {
        var email = $"player-{Guid.NewGuid():N}@test.local";
        var client = factory.CreateClient();
        await client.PostJsonAsync("/api/v1/auth/register", new RegisterRequest("Player Learner", email, Password, null, "UTC", "en"));
        var verify = await client.PostJsonAsync("/api/v1/auth/verify-email", new VerifyEmailRequest(email, factory.Emails.LatestCodeFor(email), null));
        var authed = factory.CreateClient().WithBearer((await verify.ReadDataAsync<AuthResponse>()).AccessToken);
        if (courseId is { } id)
        {
            var plan = new LearningPlanRequest(id, CefrLevel.A1, CefrLevel.A2, LearningGoal.Travel, null, 3, null, 10,
                StudyDays.Everyday, new TimeOnly(19, 0), FocusSkill.All);
            Assert.Equal(HttpStatusCode.OK, (await authed.PostJsonAsync("/api/v1/learner-courses", plan)).StatusCode);
        }
        return authed;
    }

    [Fact]
    public async Task Lecture_scenes_are_made_once_and_rebuilt_when_the_text_changes()
    {
        var (courseId, first, second, _, _) = await SeedAsync();
        var client = await LearnerAsync(courseId);

        var response = await client.GetAsync($"/api/v1/lectures/{first}/narration");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var n = await response.ReadDataAsync<NarrationDto>();

        Assert.Equal("Pedir un café", n.Title);
        Assert.Equal(SceneKind.Title, n.Scenes[0].Kind);
        Assert.Contains(n.Scenes, s => s.Kind == SceneKind.Heading && s.Text == "En la cafetería");
        var dialogue = n.Scenes.Where(s => s.Kind == SceneKind.Dialogue).ToList();
        Assert.Equal(3, dialogue.Count);
        Assert.Equal([1, 2, 1], dialogue.Select(d => d.Speaker));
        Assert.Equal("Camarero", dialogue[0].SpeakerName);
        Assert.Contains(n.Scenes, s => s.Kind == SceneKind.Tip && s.Mood == TutorMood.Thinking);
        Assert.Contains(n.Scenes, s => s.Kind == SceneKind.Table && s.Text.Contains("café — coffee"));
        Assert.Contains(n.Scenes, s => s.Kind == SceneKind.Example && s.Translation == "A tea, please.");
        Assert.Equal(TutorMood.Proud, n.Scenes[^1].Mood);
        Assert.Equal("la cuenta", n.Scenes[^1].Text);
        Assert.Equal("es-ES", n.SpeechLocale);
        Assert.True(n.Words > 20 && n.Seconds > 0);
        Assert.Null(n.VideoUrl);

        // Stored once; reading it again doesn't rebuild.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.ContentNarrations.SingleAsync(r => r.Target == NarrationTarget.Lecture && r.EntityId == first);
            Assert.Equal(n.Hash, row.Hash);
            var builtAt = row.BuiltAt;
            var again = await (await client.GetAsync($"/api/v1/lectures/{first}/narration")).ReadDataAsync<NarrationDto>();
            Assert.Equal(n.Hash, again.Hash);
            Assert.Equal(builtAt, (await db.ContentNarrations.AsNoTracking().SingleAsync(r => r.Id == row.Id)).BuiltAt);
        }

        // An editor saves new text: the scenes are rebuilt at save time.
        using (var scope = factory.Services.CreateScope())
        {
            var editor = scope.ServiceProvider.GetRequiredService<ILectureContentAdminService>();
            var model = (await editor.GetEditorAsync(first))!;
            model.Input.BodyHtml = "<p>Texto nuevo. Muy corto.</p>";
            Assert.True((await editor.SaveAsync(model.Input)).IsSuccess);
            var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ContentNarrations.AsNoTracking()
                .SingleAsync(r => r.Target == NarrationTarget.Lecture && r.EntityId == first);
            Assert.NotEqual(n.Hash, row.Hash);
            Assert.Contains("Texto nuevo.", row.ScenesJson);
        }

        // Same access rules as the reader.
        var locked = await client.GetAsync($"/api/v1/lectures/{second}/narration");
        Assert.Equal(HttpStatusCode.Forbidden, locked.StatusCode);
        Assert.Contains("lecture_locked", await locked.Content.ReadAsStringAsync());
        var stranger = await LearnerAsync(null);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/lectures/{first}/narration")).StatusCode);
    }

    [Fact]
    public async Task Presenter_and_video_settings_reach_the_learner()
    {
        var (courseId, first, _, _, _) = await SeedAsync();
        var client = await LearnerAsync(courseId);

        using (var scope = factory.Services.CreateScope())
        {
            var narration = scope.ServiceProvider.GetRequiredService<INarrationService>();
            var bad = await narration.SavePresenterAsync(NarrationTarget.Lecture, first, new PresenterInput { Name = "Sara", HairStyle = "nope" });
            Assert.True(bad.IsFailure);
            Assert.True(bad.Error!.Details!.ContainsKey("HairStyle"));

            var input = new PresenterInput { Name = "Sara", Gender = TutorGender.Female, HairStyle = "hijab", Outfit = "blazer", PartnerName = "Omar", PartnerGender = TutorGender.Male };
            Assert.True((await narration.SavePresenterAsync(NarrationTarget.Lecture, first, input)).IsSuccess);

            Assert.True((await narration.SetVideoLinkAsync(NarrationTarget.Lecture, first, "ftp://x/video.mp4", null)).IsFailure);
            Assert.True((await narration.SetVideoLinkAsync(NarrationTarget.Lecture, first, "https://example.com/page.html", null)).IsFailure);
            Assert.True((await narration.SetVideoLinkAsync(NarrationTarget.Lecture, first, "https://youtu.be/dQw4w9WgXcQ", null)).IsSuccess);
        }

        var n = await (await client.GetAsync($"/api/v1/lectures/{first}/narration")).ReadDataAsync<NarrationDto>();
        Assert.Equal("Sara", n.Presenter.Name);
        Assert.Equal("hijab", n.Presenter.Appearance.HairStyle);
        Assert.Equal("Omar", n.Presenter.PartnerName);
        Assert.Equal(TutorGender.Male, n.Presenter.Partner.Gender);
        Assert.Equal("https://youtu.be/dQw4w9WgXcQ", n.VideoUrl);

        // An uploaded file replaces the link; removing it deletes our copy.
        using (var scope = factory.Services.CreateScope())
        {
            var narration = scope.ServiceProvider.GetRequiredService<INarrationService>();
            var bytes = Encoding.ASCII.GetBytes("....ftypisom fake mp4 bytes");
            Assert.True((await narration.UploadVideoAsync(NarrationTarget.Lecture, first, new MemoryStream(bytes), "intro.avi", "video/x-msvideo", bytes.Length)).IsFailure);
            Assert.True((await narration.UploadVideoAsync(NarrationTarget.Lecture, first, new MemoryStream(bytes), "intro.mp4", "video/mp4", bytes.Length)).IsSuccess);
            var view = (await narration.AdminAsync(NarrationTarget.Lecture, first))!;
            Assert.Contains("/lessonvideos/", view.Narration.VideoUrl);
            Assert.True(view.CustomPresenter);

            Assert.True((await narration.RemoveVideoAsync(NarrationTarget.Lecture, first)).IsSuccess);
            Assert.Null((await narration.AdminAsync(NarrationTarget.Lecture, first))!.Narration.VideoUrl);

            // Back to the default pair.
            Assert.True((await narration.SavePresenterAsync(NarrationTarget.Lecture, first, null)).IsSuccess);
            Assert.False((await narration.AdminAsync(NarrationTarget.Lecture, first))!.CustomPresenter);
        }
    }

    [Fact]
    public async Task Published_stories_play_and_drafts_do_not()
    {
        var (courseId, _, _, story, draft) = await SeedAsync();
        var client = await LearnerAsync(courseId);

        var n = await (await client.GetAsync($"/api/v1/posts/{story}/narration")).ReadDataAsync<NarrationDto>();
        Assert.Equal(SceneKind.Title, n.Scenes[0].Kind);
        Assert.Equal(["Luis", "María"], n.Scenes.Where(s => s.Kind == SceneKind.Dialogue).Select(s => s.SpeakerName!));
        Assert.Contains(n.Scenes, s => s.Text == "Luis llega a la estación." && s.Icon == "🚆");
        Assert.Equal("es-ES", n.SpeechLocale);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/posts/{draft}/narration")).StatusCode);
    }

    [Fact]
    public async Task Seeding_builds_scenes_with_the_presenter_and_video_from_the_file()
    {
        var iso = "s" + Guid.NewGuid().ToString("N")[..5];
        var json = $$"""
            {
              "format": "linguapath-seed",
              "language": { "isoCode": "{{iso}}", "name": "Seedish {{iso}}", "sttLocale": "fr-FR" },
              "courses": [ { "title": "Seeded player course", "modules": [ { "title": "M1", "monthNo": 1, "lectures": [
                { "title": "Bonjour", "bodyHtml": "<p>Bonjour ! Comment ça va ?</p>",
                  "presenter": { "name": "Claire", "gender": "Female", "videoUrl": "https://cdn.example.com/bonjour.mp4" } } ] } ] } ],
              "posts": [ { "type": "Story", "title": "Une histoire", "body": "Marie va au marché.\nMarie: Bonjour !\nPaul: Salut !",
                "presenter": { "gender": "Male" } } ]
            }
            """;
        using var scope = factory.Services.CreateScope();
        var report = await scope.ServiceProvider.GetRequiredService<ISeedImportService>()
            .ImportAsync("player.json", new MemoryStream(Encoding.UTF8.GetBytes(json)), new SeedImportOptions(Publish: true, UpdateExisting: false, DryRun: false));
        Assert.True(report.Saved, string.Join("; ", report.Errors));
        Assert.Equal(2, report.Counts["Lesson player scenes"].Created);

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var lectureId = await db.Lectures.Where(l => l.Title == "Bonjour" && l.Module.Course.Language.IsoCode == iso).Select(l => l.Id).SingleAsync();
        var narration = scope.ServiceProvider.GetRequiredService<INarrationService>();
        var lecture = (await narration.AdminAsync(NarrationTarget.Lecture, lectureId))!;
        Assert.Equal("Claire", lecture.Narration.Presenter.Name);
        Assert.Equal("https://cdn.example.com/bonjour.mp4", lecture.Narration.VideoUrl);
        Assert.Equal(TutorMood.Proud, lecture.Narration.Scenes[^1].Mood);

        var postId = await db.Posts.Where(p => p.Title == "Une histoire" && p.Language.IsoCode == iso).Select(p => p.Id).SingleAsync();
        var post = (await narration.AdminAsync(NarrationTarget.Post, postId))!;
        Assert.Equal(TutorGender.Male, post.Narration.Presenter.Appearance.Gender);
        Assert.Equal("Leo", post.Narration.Presenter.Name);

        // A bad video link in a seed file is refused before anything is saved.
        var bad = json.Replace("https://cdn.example.com/bonjour.mp4", "not a link").Replace(iso, iso + "x");
        var badReport = await scope.ServiceProvider.GetRequiredService<ISeedImportService>()
            .ImportAsync("bad.json", new MemoryStream(Encoding.UTF8.GetBytes(bad)), new SeedImportOptions(true, false, false));
        Assert.False(badReport.Saved);
        Assert.Contains(badReport.Errors, e => e.Contains("videoUrl"));
    }
}
