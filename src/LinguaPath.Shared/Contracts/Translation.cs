namespace LinguaPath.Shared.Contracts.Translation;

// ------------------------------------------------------------------ online translation (FR-L100 .. FR-L104)

public record TranslateRequest(string Text, string? From, string To);

public record TranslationDto(
    int Id,
    string SourceText,
    string TranslatedText,
    /// <summary>Source language code; the detected one when "From" was empty (FR-L100).</summary>
    string From,
    string To,
    bool Detected,
    bool Cached,
    int RemainingToday,
    bool IsSample,
    DateTimeOffset CreatedAt);

public record SpeechTranslationDto(string Transcript, TranslationDto Translation);

public record TranslationLanguageDto(string Code, string Name, string? SpeechLocale);

// ------------------------------------------------------------------ language detection

public record DetectLanguageRequest(string Text);

/// <summary>One possible language with a 0-1 score; <see cref="Transcript"/> is set when it came from speech.</summary>
public record LanguageGuessDto(string Language, double Score, string? Transcript = null);

public record DetectedLanguageDto(string Language, double Score, IReadOnlyList<LanguageGuessDto> Alternatives, bool IsSample);

// ------------------------------------------------------------------ conversation (two-way voice) translator

/// <summary>
/// Who is talking in a conversation: <see cref="A"/> is the learner (the phone's owner), <see cref="B"/> the person they talk to.
/// <see cref="Auto"/> lets the server work out who spoke from the language they spoke in.
/// </summary>
public static class ConversationSpeakers
{
    public const string A = "a";
    public const string B = "b";
    public const string Auto = "auto";
}

/// <summary>
/// A typed conversation turn. <paramref name="LanguageB"/> may be empty: the partner's language is then detected from what they write.
/// <paramref name="LastSpeaker"/> helps break ties: people usually take turns.
/// </summary>
public record ConversationTextRequest(string Text, string LanguageA, string? LanguageB, string? Speaker = null, string? LastSpeaker = null);

/// <summary>
/// One translated turn of a conversation.
/// </summary>
/// <param name="Speaker">"a" or "b": who the server decided was speaking.</param>
/// <param name="SpokenLanguage">The language they spoke (a code such as "es").</param>
/// <param name="TargetLanguage">The language it was translated into (the other person's).</param>
/// <param name="AutoDetected">True when the speaker or their language was worked out rather than chosen.</param>
/// <param name="Confidence">0-1: how sure the detection is; 1 when the speaker was chosen.</param>
/// <param name="Alternatives">The other languages that were considered, best first.</param>
public record ConversationTurnDto(
    string Speaker,
    string Transcript,
    string SpokenLanguage,
    string TargetLanguage,
    bool AutoDetected,
    double Confidence,
    IReadOnlyList<LanguageGuessDto> Alternatives,
    TranslationDto Translation);
