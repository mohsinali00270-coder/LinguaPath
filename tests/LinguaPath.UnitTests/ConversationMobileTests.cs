using System.Buffers.Binary;
using LinguaPath.Mobile.Core.Services;
using LinguaPath.Mobile.Core.ViewModels;
using LinguaPath.Shared.Contracts.Translation;

namespace LinguaPath.UnitTests;

/// <summary>Conversation translator on the phone: hands-free voice detection, WAV files, transcripts.</summary>
public class UtteranceDetectorTests
{
    private const int Rate = 16000;
    private static readonly ListenOptions Options =
        new(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(800), TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(200));

    /// <summary>100 ms of 16-bit mono PCM: a 300 Hz tone at the given amplitude (0 = silence).</summary>
    private static byte[] Chunk(double amplitude, int ms = 100)
    {
        var samples = Rate * ms / 1000;
        var bytes = new byte[samples * 2];
        for (var i = 0; i < samples; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)(Math.Sin(2 * Math.PI * 300 * i / Rate) * amplitude * short.MaxValue));
        return bytes;
    }

    private static UtteranceState Feed(UtteranceDetector d, double amplitude, int chunks)
    {
        var state = d.State;
        for (var i = 0; i < chunks; i++) state = d.Process(Chunk(amplitude));
        return state;
    }

    [Fact]
    public void Speech_then_a_pause_completes_the_utterance()
    {
        var d = new UtteranceDetector(Options, Rate);
        Assert.Equal(UtteranceState.Waiting, Feed(d, 0.001, 5));
        Assert.Equal(UtteranceState.Speaking, Feed(d, 0.3, 10));
        Assert.True(d.Level > 0.5);
        // A short breath doesn't end the turn...
        Assert.Equal(UtteranceState.Speaking, Feed(d, 0.001, 4));
        Assert.Equal(UtteranceState.Speaking, Feed(d, 0.3, 3));
        // ...a real pause does.
        Assert.Equal(UtteranceState.Complete, Feed(d, 0.001, 8));
        // Once complete it stays complete.
        Assert.Equal(UtteranceState.Complete, Feed(d, 0.3, 2));
    }

    [Fact]
    public void A_click_is_not_speech_and_silence_times_out()
    {
        var d = new UtteranceDetector(Options, Rate);
        Assert.Equal(UtteranceState.Waiting, Feed(d, 0.5, 1));   // 100 ms: shorter than MinSpeech
        Assert.Equal(UtteranceState.NoSpeech, Feed(d, 0.001, 30));
    }

    [Fact]
    public void Background_noise_raises_the_bar_for_speech()
    {
        var d = new UtteranceDetector(Options, Rate);
        // Steady café noise for a second, just above the quiet-room threshold...
        Feed(d, 0.03, 10);
        Assert.Equal(UtteranceState.Waiting, d.State);
        // ...so the same level is not speech, but clearly louder talking is.
        Assert.Equal(UtteranceState.Waiting, Feed(d, 0.03, 3));
        Assert.Equal(UtteranceState.Speaking, Feed(d, 0.4, 3));
    }

    [Fact]
    public void Finish_now_keeps_speech_and_the_longest_turn_is_capped()
    {
        var d = new UtteranceDetector(Options, Rate);
        Feed(d, 0.001, 3);
        Feed(d, 0.3, 3);
        Assert.Equal(UtteranceState.Complete, d.Finish());

        var quiet = new UtteranceDetector(Options, Rate);
        Feed(quiet, 0.001, 2);
        Assert.Equal(UtteranceState.NoSpeech, quiet.Finish());

        var talker = new UtteranceDetector(Options with { MaxDuration = TimeSpan.FromSeconds(1) }, Rate);
        Assert.Equal(UtteranceState.Complete, Feed(talker, 0.3, 10));
    }

    [Fact]
    public void Wav_header_describes_the_pcm()
    {
        var pcm = Chunk(0.2);
        var wav = WavFile.FromPcm16(pcm, Rate);
        Assert.Equal(44 + pcm.Length, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22)));
        Assert.Equal(Rate, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34)));
        Assert.Equal(pcm.Length, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)));
        // An odd trailing byte is dropped.
        Assert.Equal(44 + 2, WavFile.FromPcm16(new byte[3], Rate).Length);
    }
}

public class ConversationTranslatorViewModelTests
{
    private static ConversationTurnDto Turn(string speaker, string text, string translated, string from, string to, bool auto = false, double confidence = 1) =>
        new(speaker, text, from, to, auto, confidence, [],
            new TranslationDto(1, text, translated, from, to, false, false, 10, false, DateTimeOffset.UtcNow));

    [Theory]
    [InlineData("es", "es-MX", true)]
    [InlineData("EN", "en_GB", true)]
    [InlineData("zh-Hans", "zh-Hans-CN", true)]
    [InlineData("zh-Hans", "zh-Hant", false)]
    [InlineData("en", "es", false)]
    [InlineData("en", null, false)]
    public void Same_language_ignores_region(string a, string? b, bool expected) =>
        Assert.Equal(expected, ConversationTranslatorViewModel.Same(a, b));

    [Fact]
    public void Turn_rows_put_my_turns_on_my_side_and_flag_unsure_guesses()
    {
        var mine = new ConversationTurnRow(Turn("a", "Hello", "Hola", "en", "es"), "Me", "English", "Spanish");
        Assert.True(mine.IsMine);
        Assert.False(mine.IsUnsure);
        Assert.False(mine.HasDetectionNote);
        Assert.Equal("Me · English → Spanish", mine.Header);

        var guess = new ConversationTurnRow(Turn("b", "Hola", "Hello", "es", "en", auto: true, confidence: 0.55), "Them", "Spanish", "English");
        Assert.True(guess.IsPartner);
        Assert.True(guess.IsUnsure);
        Assert.True(guess.HasDetectionNote);
        Assert.True(guess.CanSwitchSpeaker);
    }

    [Fact]
    public void Transcript_lists_each_turn_with_its_translation()
    {
        var rows = new[]
        {
            new ConversationTurnRow(Turn("a", "Where is the station?", "¿Dónde está la estación?", "en", "es"), "Me", "English", "Spanish"),
            new ConversationTurnRow(Turn("b", "Todo recto.", "Straight ahead.", "es", "en"), "Them", "Spanish", "English")
        };
        var text = ConversationTranslatorViewModel.TranscriptText(rows, new DateTimeOffset(2026, 12, 16, 10, 30, 0, TimeSpan.Zero));
        Assert.Contains("Me · English → Spanish", text);
        Assert.Contains("  Where is the station?", text);
        Assert.Contains("  → ¿Dónde está la estación?", text);
        Assert.Contains("  → Straight ahead.", text);
        Assert.True(text.IndexOf("station?", StringComparison.Ordinal) < text.IndexOf("Todo recto", StringComparison.Ordinal));
    }

    [Fact]
    public void Saved_conversations_round_trip_through_json()
    {
        var saved = new SavedConversation("en", "es", true, false, [Turn("a", "Hi", "Hola", "en", "es")]);
        var json = System.Text.Json.JsonSerializer.Serialize(saved, LinguaPath.Mobile.Core.Api.JsonDefaults.Options);
        var back = System.Text.Json.JsonSerializer.Deserialize<SavedConversation>(json, LinguaPath.Mobile.Core.Api.JsonDefaults.Options)!;
        Assert.Equal("es", back.PartnerLanguage);
        Assert.Equal("Hola", Assert.Single(back.Turns).Translation.TranslatedText);
    }
}
