namespace LinguaPath.Application.Features.Practice;

// Azure Translator and Azure Speech sit behind these interfaces (SRS 5.1), with offline stand-ins for development and tests,
// the same way AI providers do. Keys live in configuration (user-secrets / Key Vault), never in the database.

public sealed record TranslatorResult(string Text, string From, bool Detected, string Provider, bool IsSample);

public interface ITranslator
{
    /// <param name="from">Null or empty: detect the source language (FR-L100).</param>
    Task<TranslatorResult> TranslateAsync(string text, string? from, string to, CancellationToken ct = default);

    /// <summary>Which language a text is written in: the best guesses first, scores 0-1.</summary>
    Task<LanguageDetection> DetectAsync(string text, CancellationToken ct = default);
}

public sealed record LanguageGuess(string Language, double Score);

public sealed record LanguageDetection(IReadOnlyList<LanguageGuess> Guesses, bool IsSample)
{
    public LanguageGuess? Best => Guesses.Count == 0 ? null : Guesses[0];

    /// <summary>The score given to a language ("es-MX" matches "es"), 0 when it wasn't guessed.</summary>
    public double ScoreFor(string language)
    {
        var code = PracticeRules.LanguageCode(language);
        return Guesses.Where(g => PracticeRules.LanguageCode(g.Language).Equals(code, StringComparison.OrdinalIgnoreCase))
            .Select(g => g.Score).DefaultIfEmpty(0).Max();
    }
}

public sealed record WordAssessment(string Word, double Accuracy, string ErrorType);

/// <summary>Pronunciation assessment, all scores 0-100 (FR-L92).</summary>
public sealed record PronunciationResult(
    string Transcript, double Accuracy, double Fluency, double Completeness, double Overall, double Confidence,
    IReadOnlyList<WordAssessment> Words, bool IsSample);

public sealed record SpeechTranscript(string Text, double Confidence, bool IsSample);

/// <summary>Speech to text and pronunciation scoring. Audio is 16 kHz mono 16-bit PCM WAV (see <see cref="WavAudio"/>).</summary>
public interface ISpeechAssessor
{
    Task<PronunciationResult> AssessAsync(byte[] wav16kMono, string locale, string referenceText, CancellationToken ct = default);
    Task<SpeechTranscript> RecognizeAsync(byte[] wav16kMono, string locale, CancellationToken ct = default);
}

/// <summary>Raised when a language service is down or not configured; mapped to a 409 with a clear message.</summary>
public sealed class LanguageServiceException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}
