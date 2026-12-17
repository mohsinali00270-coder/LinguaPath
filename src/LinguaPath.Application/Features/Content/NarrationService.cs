using System.Text.Json;
using LinguaPath.Application.Common;
using LinguaPath.Application.Common.Interfaces;
using LinguaPath.Domain.Entities;
using LinguaPath.Shared;
using LinguaPath.Shared.Contracts.Narration;
using LinguaPath.Shared.Contracts.Tutor;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaPath.Application.Features.Content;

/// <summary>What the admin "Lesson player" page edits.</summary>
public sealed class PresenterInput
{
    public string Name { get; set; } = "Mia";
    public TutorGender Gender { get; set; } = TutorGender.Female;
    public string SkinTone { get; set; } = "light";
    public string FaceShape { get; set; } = "oval";
    public string EyeColor { get; set; } = "brown";
    public string HairStyle { get; set; } = "long";
    public string HairColor { get; set; } = "brown";
    public string Outfit { get; set; } = "sweater";
    public string OutfitColor { get; set; } = "teal";
    public string Accessory { get; set; } = "none";
    public string Background { get; set; } = "sky";
    public string PartnerName { get; set; } = "Leo";
    public TutorGender PartnerGender { get; set; } = TutorGender.Male;

    public static PresenterInput From(PresenterDto p) => new()
    {
        Name = p.Name, Gender = p.Appearance.Gender, SkinTone = p.Appearance.SkinTone, FaceShape = p.Appearance.FaceShape,
        EyeColor = p.Appearance.EyeColor, HairStyle = p.Appearance.HairStyle, HairColor = p.Appearance.HairColor, Outfit = p.Appearance.Outfit,
        OutfitColor = p.Appearance.OutfitColor, Accessory = p.Appearance.Accessory, Background = p.Appearance.Background,
        PartnerName = p.PartnerName, PartnerGender = p.Partner.Gender
    };

    public PresenterDto ToDto()
    {
        var look = new TutorAppearanceDto(Gender, SkinTone, FaceShape, EyeColor, HairStyle, HairColor, Outfit, OutfitColor, Accessory, Background);
        // The partner keeps the scene's background so both people seem to be in the same place.
        var partner = TutorLooks.Default(PartnerGender) with { Background = Background };
        return new PresenterDto(Name.Trim(), look, PartnerName.Trim(), partner);
    }
}

public sealed record NarrationAdminView(
    NarrationTarget Target, int EntityId, string Title, string? LanguageCode, NarrationDto Narration, bool CustomPresenter, DateTimeOffset BuiltAt);

public enum NarrationChange { Unchanged, Created, Updated }

/// <summary>Seed-file presenter settings for a lecture or story.</summary>
public sealed record PresenterSeed(string? Name, TutorGender? Gender, string? VideoUrl, string? PosterUrl);

public interface INarrationService
{
    /// <summary>The scenes of a lecture in the learner's roadmap (same access rules as opening it).</summary>
    Task<Result<NarrationDto>> ForLearnerLectureAsync(Guid userId, int lectureId, int? learnerCourseId, CancellationToken ct = default);

    /// <summary>The scenes of a published post or story.</summary>
    Task<Result<NarrationDto>> ForPostAsync(int postId, CancellationToken ct = default);

    /// <summary>Builds (or rebuilds, when the text changed) and stores the scenes. Null when the lecture/post doesn't exist.</summary>
    Task<NarrationDto?> EnsureAsync(NarrationTarget target, int id, CancellationToken ct = default);

    /// <summary>Applies presenter settings from a seed file and builds the scenes.</summary>
    Task<NarrationChange> ApplySeedAsync(NarrationTarget target, int id, PresenterSeed? seed, CancellationToken ct = default);

    /// <summary>Builds scenes for published content that has none yet or whose text changed (start-up, after imports).</summary>
    Task<int> BuildMissingAsync(int max = 500, CancellationToken ct = default);

    Task<NarrationAdminView?> AdminAsync(NarrationTarget target, int id, CancellationToken ct = default);
    Task<Result> SavePresenterAsync(NarrationTarget target, int id, PresenterInput? input, CancellationToken ct = default);
    Task<Result> SetVideoLinkAsync(NarrationTarget target, int id, string? videoUrl, string? posterUrl, CancellationToken ct = default);
    Task<Result> UploadVideoAsync(NarrationTarget target, int id, Stream content, string fileName, string contentType, long length,
        CancellationToken ct = default);
    Task<Result> RemoveVideoAsync(NarrationTarget target, int id, CancellationToken ct = default);
}

internal sealed class NarrationService(
    IApplicationDbContext db,
    IFileStorage storage,
    IAuditLogger audit,
    TimeProvider clock,
    ILogger<NarrationService> logger) : INarrationService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Source(string Title, string? Body, List<(string Text, string? Translation)> Examples, List<(string Word, string Meaning)> Words,
        string? LanguageCode, string? SpeechLocale = null, TextDirection Direction = TextDirection.Ltr);

    public async Task<Result<NarrationDto>> ForLearnerLectureAsync(Guid userId, int lectureId, int? learnerCourseId, CancellationToken ct = default)
    {
        var item = await db.LearnerRoadmapItems.AsNoTracking()
            .Where(i => i.LectureId == lectureId && i.LearnerCourse.UserId == userId &&
                        (learnerCourseId == null || i.LearnerCourseId == learnerCourseId) &&
                        (i.LearnerCourse.Status == LearnerCourseStatus.Active || i.LearnerCourse.Status == LearnerCourseStatus.Paused ||
                         i.LearnerCourse.Status == LearnerCourseStatus.Completed))
            .OrderByDescending(i => i.LearnerCourseId).Select(i => new { i.State }).FirstOrDefaultAsync(ct);
        if (item is null) return Error.NotFound("Lecture") with { Message = "This lecture isn't in your roadmap." };
        if (item.State == RoadmapItemState.Locked) return Error.Forbidden("lecture_locked", "Finish the lectures before this one to unlock it.");
        if (!await db.Lectures.AnyAsync(l => l.Id == lectureId && l.Status == ContentStatus.Published, ct))
            return Error.NotFound("Lecture") with { Message = "This lecture is not available right now." };

        var narration = await EnsureAsync(NarrationTarget.Lecture, lectureId, ct);
        return narration is null ? Error.NotFound("Lecture") : narration;
    }

    public async Task<Result<NarrationDto>> ForPostAsync(int postId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var visible = await db.Posts.AnyAsync(p => p.Id == postId && !p.IsDeleted && p.Status == ContentStatus.Published &&
                                                   (p.PublishAt == null || p.PublishAt <= now), ct);
        if (!visible) return Error.NotFound("Post");
        var narration = await EnsureAsync(NarrationTarget.Post, postId, ct);
        return narration is null ? Error.NotFound("Post") : narration;
    }

    public async Task<NarrationDto?> EnsureAsync(NarrationTarget target, int id, CancellationToken ct = default) =>
        (await EnsureCoreAsync(target, id, ct)).Dto;

    private async Task<(NarrationDto? Dto, NarrationChange Change)> EnsureCoreAsync(NarrationTarget target, int id, CancellationToken ct)
    {
        var source = await SourceAsync(target, id, ct);
        if (source is null) return (null, NarrationChange.Unchanged);
        var row = await db.ContentNarrations.FirstOrDefaultAsync(n => n.Target == target && n.EntityId == id, ct);
        var created = row is null;
        var (built, changed) = Refresh(row ??= new ContentNarration { Target = target, EntityId = id }, source, id);
        var dto = built with { LanguageCode = source.LanguageCode, SpeechLocale = source.SpeechLocale ?? source.LanguageCode, Direction = source.Direction };
        if (!changed) return (dto, NarrationChange.Unchanged);

        if (row.Id == 0) db.ContentNarrations.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Two learners opened a new lesson at the same moment: the other request stored it; this one still has its scenes.
            logger.LogDebug(ex, "Narration for {Target} {Id} was stored by another request", target, id);
        }
        return (dto, created ? NarrationChange.Created : NarrationChange.Updated);
    }

    /// <summary>Rebuilds the scenes when the text changed. Returns the narration and whether the row changed.</summary>
    private (NarrationDto Dto, bool Changed) Refresh(ContentNarration row, Source source, int seed)
    {
        var hash = NarrationBuilder.HashOf(source.Title, source.Body, source.Examples, source.Words);
        if (row.Id != 0 && row.Hash == hash) return (ToDto(row, source.Title), false);

        var built = NarrationBuilder.Build(source.Title, source.Body, source.Examples, source.Words, Presenter(row), row.VideoUrl, row.VideoPosterUrl, seed);
        row.Hash = built.Hash;
        row.ScenesJson = JsonSerializer.Serialize(built.Scenes, Json);
        row.Words = built.Words;
        row.Seconds = built.Seconds;
        var now = clock.GetUtcNow();
        row.BuiltAt = now;
        if (row.Id != 0) row.UpdatedAt = now;
        return (built, true);
    }

    internal static NarrationDto ToDto(ContentNarration row, string title)
    {
        var scenes = JsonSerializer.Deserialize<List<NarrationSceneDto>>(row.ScenesJson, Json) ?? [];
        return new NarrationDto(NarrationBuilder.Version, row.Hash, title, scenes, Presenter(row) ?? NarrationBuilder.DefaultPresenter(row.EntityId),
            row.VideoUrl, row.VideoPosterUrl, row.Words, row.Seconds);
    }

    private static PresenterDto? Presenter(ContentNarration row)
    {
        if (string.IsNullOrEmpty(row.PresenterJson)) return null;
        try
        {
            return JsonSerializer.Deserialize<PresenterDto>(row.PresenterJson, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<Source?> SourceAsync(NarrationTarget target, int id, CancellationToken ct)
    {
        if (target == NarrationTarget.Post)
        {
            var post = await db.Posts.AsNoTracking().Where(p => p.Id == id && !p.IsDeleted)
                .Select(p => new { p.Title, p.Body, p.Language.IsoCode, p.Language.SttLocale, p.Language.Direction }).FirstOrDefaultAsync(ct);
            return post is null ? null : new Source(post.Title, post.Body, [], [], post.IsoCode, post.SttLocale, post.Direction);
        }

        var lecture = await db.Lectures.AsNoTracking().Where(l => l.Id == id)
            .Select(l => new { l.Title, l.BodyHtml, l.Module.Course.Language.IsoCode, l.Module.Course.Language.SttLocale, l.Module.Course.Language.Direction })
            .FirstOrDefaultAsync(ct);
        if (lecture is null) return null;
        var examples = await db.LectureExamples.AsNoTracking().Where(e => e.LectureId == id).OrderBy(e => e.SortOrder)
            .Select(e => new { e.TargetText, e.Translation }).ToListAsync(ct);
        var words = await db.LectureVocabulary.AsNoTracking().Where(v => v.LectureId == id).OrderBy(v => v.SortOrder)
            .Select(v => new { v.Word, v.Meaning }).ToListAsync(ct);
        return new Source(lecture.Title, lecture.BodyHtml,
            examples.Select(e => (e.TargetText, e.Translation)).ToList(), words.Select(w => (w.Word, w.Meaning)).ToList(), lecture.IsoCode,
            lecture.SttLocale, lecture.Direction);
    }

    public async Task<NarrationChange> ApplySeedAsync(NarrationTarget target, int id, PresenterSeed? seed, CancellationToken ct = default)
    {
        var existed = await db.ContentNarrations.AnyAsync(n => n.Target == target && n.EntityId == id, ct);
        var seedChanged = false;
        if (seed is not null)
        {
            var row = await RowAsync(target, id, ct);
            var before = (row.PresenterJson, row.VideoUrl, row.VideoPosterUrl);
            if (seed.Gender is { } gender || !string.IsNullOrWhiteSpace(seed.Name))
            {
                var current = Presenter(row) ?? NarrationBuilder.DefaultPresenter(id);
                var g = seed.Gender ?? current.Appearance.Gender;
                var input = PresenterInput.From(current with { Appearance = TutorLooks.Default(g) with { Background = current.Appearance.Background } });
                input.Name = string.IsNullOrWhiteSpace(seed.Name) ? (g == current.Appearance.Gender ? current.Name : DefaultName(g)) : seed.Name.Trim();
                input.PartnerGender = g == TutorGender.Male ? TutorGender.Female : TutorGender.Male;
                input.PartnerName = DefaultName(input.PartnerGender);
                row.PresenterJson = JsonSerializer.Serialize(input.ToDto(), Json);
            }
            if (!string.IsNullOrWhiteSpace(seed.VideoUrl) && NarrationRules.IsVideoLink(seed.VideoUrl)) row.VideoUrl = seed.VideoUrl.Trim();
            if (!string.IsNullOrWhiteSpace(seed.PosterUrl) && Uri.TryCreate(seed.PosterUrl, UriKind.Absolute, out _)) row.VideoPosterUrl = seed.PosterUrl.Trim();
            seedChanged = before != (row.PresenterJson, row.VideoUrl, row.VideoPosterUrl);
            if (seedChanged || !existed)
            {
                row.UpdatedAt = existed ? clock.GetUtcNow() : null;
                await db.SaveChangesAsync(ct);
            }
        }
        var (_, change) = await EnsureCoreAsync(target, id, ct);
        return !existed ? NarrationChange.Created : seedChanged || change != NarrationChange.Unchanged ? NarrationChange.Updated : NarrationChange.Unchanged;
    }

    private static string DefaultName(TutorGender g) => g switch { TutorGender.Male => "Leo", TutorGender.Neutral => "Sam", _ => "Mia" };

    public async Task<int> BuildMissingAsync(int max = 500, CancellationToken ct = default)
    {
        var lectures = await db.Lectures.AsNoTracking()
            .Where(l => l.Status == ContentStatus.Published && l.BodyHtml != null && l.BodyHtml != "" &&
                        !db.ContentNarrations.Any(n => n.Target == NarrationTarget.Lecture && n.EntityId == l.Id))
            .OrderBy(l => l.Id).Select(l => l.Id).Take(max).ToListAsync(ct);
        var posts = await db.Posts.AsNoTracking()
            .Where(p => p.Status == ContentStatus.Published && !p.IsDeleted && p.Body != null && p.Body != "" &&
                        !db.ContentNarrations.Any(n => n.Target == NarrationTarget.Post && n.EntityId == p.Id))
            .OrderBy(p => p.Id).Select(p => p.Id).Take(max).ToListAsync(ct);

        foreach (var id in lectures) await EnsureAsync(NarrationTarget.Lecture, id, ct);
        foreach (var id in posts) await EnsureAsync(NarrationTarget.Post, id, ct);
        return lectures.Count + posts.Count;
    }

    // ------------------------------------------------------------------ admin

    public async Task<NarrationAdminView?> AdminAsync(NarrationTarget target, int id, CancellationToken ct = default)
    {
        var source = await SourceAsync(target, id, ct);
        var narration = await EnsureAsync(target, id, ct);
        if (source is null || narration is null) return null;
        var row = await db.ContentNarrations.AsNoTracking().FirstOrDefaultAsync(n => n.Target == target && n.EntityId == id, ct);
        return new NarrationAdminView(target, id, source.Title, source.LanguageCode, narration, row?.PresenterJson is not null,
            row?.BuiltAt ?? clock.GetUtcNow());
    }

    public async Task<Result> SavePresenterAsync(NarrationTarget target, int id, PresenterInput? input, CancellationToken ct = default)
    {
        if (await SourceAsync(target, id, ct) is null) return Error.NotFound(target.ToString());
        if (input is not null)
        {
            var errors = NarrationRules.Validate(input);
            if (errors.Count > 0) return Error.Validation(errors);
        }

        var row = await RowAsync(target, id, ct);
        row.PresenterJson = input is null ? null : JsonSerializer.Serialize(input.ToDto(), Json);
        row.Hash = "";
        await db.SaveChangesAsync(ct);
        await EnsureAsync(target, id, ct);
        await audit.LogAsync("UpdatePresenter", target.ToString(), id.ToString(), null, new { input?.Name, Gender = input?.Gender.ToString() }, ct);
        return Result.Success();
    }

    public async Task<Result> SetVideoLinkAsync(NarrationTarget target, int id, string? videoUrl, string? posterUrl, CancellationToken ct = default)
    {
        if (await SourceAsync(target, id, ct) is null) return Error.NotFound(target.ToString());
        if (string.IsNullOrWhiteSpace(videoUrl) || !NarrationRules.IsVideoLink(videoUrl))
            return Error.Validation("VideoUrl", "Give an https link to an MP4/WebM file or a YouTube video.");
        if (!string.IsNullOrWhiteSpace(posterUrl) && !Uri.TryCreate(posterUrl, UriKind.Absolute, out _))
            return Error.Validation("PosterUrl", "The poster must be a full image link.");

        var row = await RowAsync(target, id, ct);
        await DeleteOwnVideoAsync(row, ct);
        row.VideoUrl = videoUrl.Trim();
        row.VideoPosterUrl = string.IsNullOrWhiteSpace(posterUrl) ? null : posterUrl.Trim();
        row.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.LogAsync("SetPresenterVideo", target.ToString(), id.ToString(), null, new { row.VideoUrl }, ct);
        return Result.Success();
    }

    public async Task<Result> UploadVideoAsync(NarrationTarget target, int id, Stream content, string fileName, string contentType, long length,
        CancellationToken ct = default)
    {
        if (await SourceAsync(target, id, ct) is null) return Error.NotFound(target.ToString());
        if (length <= 0) return Error.Validation("Video", "Choose a video file.");
        if (length > NarrationRules.MaxVideoBytes) return Error.Validation("Video", $"Videos can be at most {NarrationRules.MaxVideoBytes / 1024 / 1024} MB. Use a link for longer ones.");
        var extension = NarrationRules.VideoExtension(fileName, contentType);
        if (extension is null) return Error.Validation("Video", "Use an MP4 (H.264) or WebM video.");

        var row = await RowAsync(target, id, ct);
        // Streamed straight to storage: the server never holds the whole video in memory.
        var url = await storage.SaveAsync(content, "lesson-videos", extension, extension == ".webm" ? "video/webm" : "video/mp4", ct);
        await DeleteOwnVideoAsync(row, ct);
        row.VideoUrl = url;
        row.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.LogAsync("UploadPresenterVideo", target.ToString(), id.ToString(), null, new { fileName, length }, ct);
        return Result.Success();
    }

    public async Task<Result> RemoveVideoAsync(NarrationTarget target, int id, CancellationToken ct = default)
    {
        var row = await db.ContentNarrations.FirstOrDefaultAsync(n => n.Target == target && n.EntityId == id, ct);
        if (row?.VideoUrl is null) return Result.Success();
        await DeleteOwnVideoAsync(row, ct);
        row.VideoUrl = null;
        row.VideoPosterUrl = null;
        row.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.LogAsync("RemovePresenterVideo", target.ToString(), id.ToString(), ct: ct);
        return Result.Success();
    }

    /// <summary>Only files we stored are deleted; links to other sites are just forgotten.</summary>
    private Task DeleteOwnVideoAsync(ContentNarration row, CancellationToken ct) =>
        row.VideoUrl is { } url && url.Contains("/lessonvideos/", StringComparison.OrdinalIgnoreCase) ? storage.DeleteAsync(url, ct) : Task.CompletedTask;

    private async Task<ContentNarration> RowAsync(NarrationTarget target, int id, CancellationToken ct)
    {
        var row = await db.ContentNarrations.FirstOrDefaultAsync(n => n.Target == target && n.EntityId == id, ct);
        if (row is not null) return row;
        row = new ContentNarration { Target = target, EntityId = id, BuiltAt = clock.GetUtcNow() };
        db.ContentNarrations.Add(row);
        return row;
    }
}

public static class NarrationRules
{
    /// <summary>Largest presenter video the admin panel takes (longer ones: link from a CDN or YouTube).</summary>
    public const long MaxVideoBytes = 100L * 1024 * 1024;

    public static bool IsVideoLink(string? url) => VideoLinks.IsVideoLink(url);

    public static string? YouTubeId(string? url) => VideoLinks.YouTubeId(url);

    public static string? VideoExtension(string fileName, string? contentType)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".mp4" or ".m4v" => ".mp4",
            ".webm" => ".webm",
            _ => contentType switch { "video/mp4" => ".mp4", "video/webm" => ".webm", _ => null }
        };
    }

    public static Dictionary<string, string[]> Validate(PresenterInput input)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 30) errors["Name"] = ["Give the presenter a name (up to 30 characters)."];
        if (string.IsNullOrWhiteSpace(input.PartnerName) || input.PartnerName.Trim().Length > 30)
            errors["PartnerName"] = ["Give the second speaker a name (up to 30 characters)."];
        if (!Enum.IsDefined(input.Gender)) errors["Gender"] = ["Choose a gender."];
        if (!Enum.IsDefined(input.PartnerGender)) errors["PartnerGender"] = ["Choose a gender."];
        foreach (var (field, value, list) in TutorLooks.Parts(input.ToDto().Appearance))
            if (TutorLooks.Find(list, value) is null) errors[field] = ["Choose one of the options."];
        return errors;
    }
}
