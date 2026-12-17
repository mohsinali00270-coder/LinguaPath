using LinguaPath.Shared.Contracts.Tutor;

namespace LinguaPath.Shared.Contracts.Narration;

/// <summary>What a narration belongs to.</summary>
public enum NarrationTarget
{
    Lecture = 1,
    Post = 2
}

/// <summary>How a scene is shown on the board next to the presenter.</summary>
public enum SceneKind
{
    Title = 1,
    Heading = 2,
    Paragraph = 3,
    Example = 4,
    Dialogue = 5,
    Word = 6,
    Tip = 7,
    Table = 8
}

/// <summary>
/// One step of a lesson "video": a sentence or two that the presenter says, with a picture (an emoji, so nothing is downloaded)
/// and the presenter's expression. <paramref name="Speaker"/>: 0 = the presenter, 1/2 = the two people of a dialogue.
/// </summary>
public record NarrationSceneDto(
    SceneKind Kind,
    string Text,
    string? Translation,
    int Speaker,
    string? SpeakerName,
    TutorMood Mood,
    string Icon);

/// <summary>Who presents the lesson. <paramref name="Partner"/> is the second person in dialogues.</summary>
public record PresenterDto(string Name, TutorAppearanceDto Appearance, string PartnerName, TutorAppearanceDto Partner);

/// <summary>
/// A lesson turned into scenes when it is seeded or saved. The app plays it with its drawn presenter and the phone's own voice,
/// so a lesson "video" costs a few kilobytes. <paramref name="VideoUrl"/> is an optional real presenter video uploaded by the team.
/// </summary>
public record NarrationDto(
    int Version,
    string Hash,
    string Title,
    IReadOnlyList<NarrationSceneDto> Scenes,
    PresenterDto Presenter,
    string? VideoUrl,
    string? VideoPosterUrl,
    int Words,
    int Seconds,
    /// <summary>The lesson's language, and the locale the phone reads it in (e.g. "es-ES").</summary>
    string? LanguageCode = null,
    string? SpeechLocale = null,
    TextDirection Direction = TextDirection.Ltr);
