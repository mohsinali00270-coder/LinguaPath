using LinguaPath.Shared.Contracts.Translation;

namespace LinguaPath.Application.Features.Practice;

/// <summary>
/// One reading of a conversation turn: the audio heard as <see cref="Language"/> (or the text taken as it).
/// </summary>
/// <param name="Speaker">"a" or "b".</param>
/// <param name="Language">The language this reading assumes.</param>
/// <param name="Transcript">What speech recognition heard in that language (the typed text for a text turn).</param>
/// <param name="RecognitionConfidence">0-1 from speech recognition; 0 for typed text or when unknown.</param>
/// <param name="TextMatch">0-1: how strongly language detection says the transcript is written in <see cref="Language"/>.</param>
public sealed record SpeakerCandidate(string Speaker, string Language, string Transcript, double RecognitionConfidence, double TextMatch);

public sealed record SpeakerChoice(SpeakerCandidate Winner, double Confidence, IReadOnlyList<SpeakerCandidate> Ranked);

/// <summary>
/// Rules for the two-way conversation translator: who spoke, in which language, and into which language it goes.
/// Speech recognition needs a language up front, so an unknown speaker is heard once per language they might be using;
/// each transcript is then checked with language detection. Speech in the wrong language gives a weak, garbled transcript
/// that detection does not recognise, so the reading with the best combined score is the language actually spoken.
/// </summary>
public static class ConversationRules
{
    /// <summary>Most partner languages tried at once when the partner's language is still unknown (cost and time).</summary>
    public const int MaxCandidateLanguages = 4;

    // Weights for the combined score. Detection on the transcript is the stronger signal: recognition confidence is
    // often high even for a wrong-language transcript, while detection on gibberish is low.
    private const double RecognitionWeight = 0.4;
    private const double DetectionWeight = 0.6;

    /// <summary>A small nudge to the person who did not speak last; only decides near ties.</summary>
    private const double TurnTakingBonus = 0.05;

    /// <summary>"A", " b ", "auto", null → "a", "b", "auto". Anything else is null (invalid).</summary>
    public static string? NormaliseSpeaker(string? speaker)
    {
        var s = (speaker ?? "").Trim().ToLowerInvariant();
        return s switch
        {
            "" or ConversationSpeakers.Auto => ConversationSpeakers.Auto,
            ConversationSpeakers.A or "me" => ConversationSpeakers.A,
            ConversationSpeakers.B or "partner" => ConversationSpeakers.B,
            _ => null
        };
    }

    public static string Other(string speaker) => speaker == ConversationSpeakers.A ? ConversationSpeakers.B : ConversationSpeakers.A;

    /// <summary>
    /// Partner languages to try when the partner's language isn't known: the ones the app suggested, without the learner's own
    /// language, without duplicates, at most <see cref="MaxCandidateLanguages"/>.
    /// </summary>
    public static IReadOnlyList<string> CandidateLanguages(string languageA, IEnumerable<string?>? candidates)
    {
        var own = PracticeRules.LanguageCode(languageA);
        return (candidates ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!.Trim())
            .Where(c => !PracticeRules.LanguageCode(c).Equals(own, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(c => PracticeRules.LanguageCode(c), StringComparer.OrdinalIgnoreCase)
            .Take(MaxCandidateLanguages)
            .ToList();
    }

    /// <summary>Score of one reading, 0 for an empty transcript.</summary>
    public static double Score(SpeakerCandidate c) =>
        string.IsNullOrWhiteSpace(c.Transcript) ? 0
            : Math.Clamp(c.RecognitionConfidence, 0, 1) * RecognitionWeight + Math.Clamp(c.TextMatch, 0, 1) * DetectionWeight;

    /// <summary>
    /// The most likely reading. Null when nothing was heard. Confidence is the winner's lead over the runner-up, mapped to 0-1:
    /// one candidate alone is as sure as its own score.
    /// </summary>
    public static SpeakerChoice? Choose(IReadOnlyList<SpeakerCandidate> candidates, string? lastSpeaker)
    {
        var last = NormaliseSpeaker(lastSpeaker);
        var ranked = candidates
            .Where(c => !string.IsNullOrWhiteSpace(c.Transcript))
            .Select(c => (Candidate: c, Score: Score(c) + (last is ConversationSpeakers.A or ConversationSpeakers.B && c.Speaker != last ? TurnTakingBonus : 0)))
            .OrderByDescending(x => x.Score)
            // Equal scores: the longer transcript (more words recognised) is the better reading.
            .ThenByDescending(x => x.Candidate.Transcript.Length)
            .ToList();
        if (ranked.Count == 0) return null;

        var best = ranked[0];
        double confidence;
        if (ranked.Count == 1) confidence = Math.Clamp(Score(best.Candidate), 0, 1);
        else
        {
            var lead = best.Score - ranked[1].Score;
            // A lead of 0.3 or more is treated as certain.
            confidence = Math.Clamp(0.5 + lead / 0.6, 0.5, 1);
        }
        return new SpeakerChoice(best.Candidate, Math.Round(confidence, 2), ranked.Select(x => x.Candidate).ToList());
    }

    /// <summary>
    /// Typed turn: who wrote it, judged from language detection on the text alone. A language that is neither A nor B still
    /// goes to the partner when the partner's language is unknown.
    /// </summary>
    public static SpeakerChoice? ChooseForText(string text, LanguageDetection detection, string languageA, string? languageB, string? lastSpeaker)
    {
        var candidates = new List<SpeakerCandidate>
        {
            new(ConversationSpeakers.A, languageA, text, 0, detection.ScoreFor(languageA))
        };
        if (!string.IsNullOrWhiteSpace(languageB))
            candidates.Add(new SpeakerCandidate(ConversationSpeakers.B, languageB, text, 0, detection.ScoreFor(languageB)));
        else if (detection.Best is { } best && !SameLanguage(best.Language, languageA))
            candidates.Add(new SpeakerCandidate(ConversationSpeakers.B, best.Language, text, 0, best.Score));
        return Choose(candidates, lastSpeaker);
    }

    public static bool SameLanguage(string? x, string? y) =>
        !string.IsNullOrWhiteSpace(x) && !string.IsNullOrWhiteSpace(y)
        && PracticeRules.LanguageCode(x).Equals(PracticeRules.LanguageCode(y), StringComparison.OrdinalIgnoreCase);
}
