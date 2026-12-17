using LinguaPath.Shared.Contracts.Narration;

namespace LinguaPath.Domain.Entities;

/// <summary>
/// A lecture or story turned into presenter scenes when it is seeded or saved (a few KB of JSON), plus who presents it and an optional
/// real presenter video. The app plays the scenes with its drawn presenter and the phone's voice.
/// </summary>
public class ContentNarration
{
    public int Id { get; set; }
    public NarrationTarget Target { get; set; }
    public int EntityId { get; set; }

    /// <summary>Hash of the text the scenes were made from; a different hash means the scenes are rebuilt.</summary>
    public string Hash { get; set; } = string.Empty;
    public string ScenesJson { get; set; } = "[]";
    public int Words { get; set; }
    public int Seconds { get; set; }

    /// <summary>JSON <see cref="PresenterDto"/> chosen by the team; null = the default pair.</summary>
    public string? PresenterJson { get; set; }

    /// <summary>Optional real presenter video (uploaded file or a link) and its poster image.</summary>
    public string? VideoUrl { get; set; }
    public string? VideoPosterUrl { get; set; }

    public DateTimeOffset BuiltAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}
