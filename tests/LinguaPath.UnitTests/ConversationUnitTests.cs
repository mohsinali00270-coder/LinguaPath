using LinguaPath.Application.Features.Practice;
using LinguaPath.Infrastructure.LanguageServices;
using LinguaPath.Shared.Contracts.Translation;

namespace LinguaPath.UnitTests;

/// <summary>Conversation translator: deciding who spoke, and language detection.</summary>
public class ConversationRulesTests
{
    [Theory]
    [InlineData(null, "auto")]
    [InlineData("", "auto")]
    [InlineData(" AUTO ", "auto")]
    [InlineData("A", "a")]
    [InlineData("me", "a")]
    [InlineData("b", "b")]
    [InlineData("partner", "b")]
    [InlineData("c", null)]
    public void Normalises_speakers(string? input, string? expected) => Assert.Equal(expected, ConversationRules.NormaliseSpeaker(input));

    [Fact]
    public void The_reading_that_detection_confirms_wins_even_against_higher_recognition_confidence()
    {
        // Spanish speech heard as English gives a confident-looking but garbled transcript that detection doesn't call English.
        var candidates = new[]
        {
            new SpeakerCandidate("a", "en", "Ola comb oh stash", 0.8, 0.1),
            new SpeakerCandidate("b", "es", "Hola, ¿cómo estás?", 0.6, 0.95)
        };
        var choice = ConversationRules.Choose(candidates, null)!;
        Assert.Equal("b", choice.Winner.Speaker);
        Assert.Equal("es", choice.Winner.Language);
        Assert.True(choice.Confidence > 0.7);
        Assert.Equal(2, choice.Ranked.Count);
    }

    [Fact]
    public void Turn_taking_breaks_a_tie_and_empty_transcripts_never_win()
    {
        var tie = new[]
        {
            new SpeakerCandidate("a", "en", "okay", 0.5, 0.5),
            new SpeakerCandidate("b", "de", "okay", 0.5, 0.5)
        };
        Assert.Equal("b", ConversationRules.Choose(tie, lastSpeaker: "a")!.Winner.Speaker);
        Assert.Equal("a", ConversationRules.Choose(tie, lastSpeaker: "b")!.Winner.Speaker);
        Assert.Equal(0.5, ConversationRules.Choose(tie, lastSpeaker: null)!.Confidence);

        var silent = new[] { new SpeakerCandidate("a", "en", "", 0.9, 0.9), new SpeakerCandidate("b", "fr", "oui", 0.1, 0.1) };
        Assert.Equal("b", ConversationRules.Choose(silent, null)!.Winner.Speaker);
        Assert.Null(ConversationRules.Choose([new SpeakerCandidate("a", "en", " ", 1, 1)], null));
    }

    [Fact]
    public void Candidate_languages_drop_the_learners_own_duplicates_and_cap_the_list()
    {
        var list = ConversationRules.CandidateLanguages("en-US", ["en", "es", "es-MX", "fr", null, "de", "it", "pt"]);
        Assert.Equal(["es", "fr", "de", "it"], list);
        Assert.Equal(ConversationRules.MaxCandidateLanguages, list.Count);
        Assert.Empty(ConversationRules.CandidateLanguages("en", null));
    }

    [Fact]
    public void Typed_turns_are_assigned_by_detected_language()
    {
        var spanish = new LanguageDetection([new LanguageGuess("es", 0.9), new LanguageGuess("pt", 0.3)], false);
        Assert.Equal("b", ConversationRules.ChooseForText("hola", spanish, "en", "es", null)!.Winner.Speaker);
        Assert.Equal("a", ConversationRules.ChooseForText("hola", spanish, "es", "en", null)!.Winner.Speaker);

        // Partner's language unknown: the detected one becomes theirs.
        var choice = ConversationRules.ChooseForText("hola", spanish, "en", null, null)!;
        Assert.Equal("b", choice.Winner.Speaker);
        Assert.Equal("es", choice.Winner.Language);
    }

    [Fact]
    public void Score_for_matches_regional_codes()
    {
        var detection = new LanguageDetection([new LanguageGuess("zh-Hans", 0.8), new LanguageGuess("es", 0.4)], false);
        Assert.Equal(0.4, detection.ScoreFor("es-MX"));
        Assert.Equal(0.8, detection.ScoreFor("zh-Hans-CN"));
        Assert.Equal(0, detection.ScoreFor("fr"));
        Assert.True(ConversationRules.SameLanguage("en-GB", "EN"));
        Assert.False(ConversationRules.SameLanguage("en", null));
    }
}

public class LanguageDetectionTests
{
    [Theory]
    [InlineData("hello, how are you?", "en")]
    [InlineData("hola, ¿cómo estás?", "es")]
    [InlineData("bonjour, comment ça va ?", "fr")]
    [InlineData("hallo, wie geht es dir?", "de")]
    [InlineData("مرحبا", "ar")]
    [InlineData("Привет", "ru")]
    public void Offline_detection_scores_the_right_language_first(string text, string expected)
    {
        var detection = OfflineTranslator.DetectScored(text);
        Assert.True(detection.IsSample);
        Assert.Equal(expected, detection.Best!.Language);
        Assert.InRange(detection.Best.Score, 0.5, 1);
    }

    [Fact]
    public void Offline_detection_without_evidence_is_a_weak_english_guess()
    {
        var detection = OfflineTranslator.DetectScored("xyzzy");
        Assert.Equal("en", detection.Best!.Language);
        Assert.True(detection.Best.Score < 0.5);
    }

    [Fact]
    public void Azure_detect_answers_are_parsed_with_alternatives_best_first()
    {
        const string body = """[{"language":"de","score":0.62,"isTranslationSupported":true,"alternatives":[{"language":"nl","score":0.84},{"language":"de","score":0.1}]}]""";
        var detection = AzureTranslator.ParseDetection(body);
        Assert.False(detection.IsSample);
        Assert.Equal(["nl", "de"], detection.Guesses.Select(g => g.Language));
        Assert.Equal(0.62, detection.ScoreFor("de"));
        Assert.Empty(AzureTranslator.ParseDetection("[]").Guesses);
    }

    [Fact]
    public void Conversation_speaker_constants_match_the_rules()
    {
        Assert.Equal(ConversationSpeakers.B, ConversationRules.Other(ConversationSpeakers.A));
        Assert.Equal(ConversationSpeakers.A, ConversationRules.Other(ConversationSpeakers.B));
    }
}
