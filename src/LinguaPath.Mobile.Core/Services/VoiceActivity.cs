using System.Buffers.Binary;

namespace LinguaPath.Mobile.Core.Services;

/// <summary>How hands-free listening decides that someone has finished talking.</summary>
/// <param name="MaxDuration">A turn never runs longer than this (the API accepts up to 60 seconds).</param>
/// <param name="SilenceAfterSpeech">Quiet this long after speech ends the turn.</param>
/// <param name="NoSpeechTimeout">With no speech at all for this long, the listen ends empty (and hands-free listens again).</param>
/// <param name="MinSpeech">Sound shorter than this (a cough, a click) doesn't count as speech.</param>
public sealed record ListenOptions(TimeSpan MaxDuration, TimeSpan SilenceAfterSpeech, TimeSpan NoSpeechTimeout, TimeSpan MinSpeech)
{
    public static ListenOptions Conversation { get; } =
        new(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(1200), TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(250));
}

/// <summary>
/// Hands-free microphone for the conversation translator: listens until someone speaks and then pauses,
/// so two people can talk without touching the phone.
/// </summary>
public interface IVoiceActivityRecorder
{
    /// <summary>False when the device can't stream microphone audio; tap-to-talk still works.</summary>
    bool IsSupported { get; }

    /// <summary>Microphone level 0-1 while listening, for a level meter. Raised on a background thread.</summary>
    event EventHandler<double>? LevelChanged;

    /// <summary>Asks for microphone permission if needed. False when it was refused.</summary>
    Task<bool> RequestPermissionAsync();

    /// <summary>
    /// Records one utterance: waits for speech, then stops after a pause. Null when nobody spoke before the timeout,
    /// or when cancelled.
    /// </summary>
    Task<RecordedAudio?> ListenAsync(ListenOptions options, CancellationToken ct = default);

    /// <summary>Ends the current listen now, keeping what was heard.</summary>
    void FinishNow();
}

public enum UtteranceState
{
    /// <summary>No speech yet.</summary>
    Waiting,
    /// <summary>Someone is talking (or paused briefly).</summary>
    Speaking,
    /// <summary>Speech followed by a pause, or the longest turn was reached: the utterance is complete.</summary>
    Complete,
    /// <summary>Nobody spoke before the timeout.</summary>
    NoSpeech
}

/// <summary>
/// Energy-based voice activity detection on 16-bit PCM. The background noise level is learned while nobody is talking,
/// so a noisy café needs louder speech than a quiet room. Feed it chunks as they arrive from the microphone.
/// </summary>
public sealed class UtteranceDetector(ListenOptions options, int sampleRate, int channels = 1)
{
    /// <summary>Quietest level that can be speech, as RMS of full scale (about -40 dBFS).</summary>
    private const double MinThreshold = 0.01;
    /// <summary>Speech must be this many times louder than the background.</summary>
    private const double NoiseFactor = 3.0;

    /// <summary>The first moments of each listen only measure the room.</summary>
    private static readonly TimeSpan Calibration = TimeSpan.FromMilliseconds(300);
    /// <summary>Calibration never sets the background above this, so speech at the very start can't deafen the detector.</summary>
    private const double MaxCalibratedNoise = 0.03;

    private readonly int _bytesPerSecond = sampleRate * channels * 2;
    private double _noise = MinThreshold / NoiseFactor;
    private double _calibrationSum;
    private int _calibrationChunks;
    private TimeSpan _elapsed, _voiced, _silence;

    public UtteranceState State { get; private set; } = UtteranceState.Waiting;

    /// <summary>Level of the last chunk, 0-1 (scaled so normal speech reaches about 0.5-1).</summary>
    public double Level { get; private set; }

    public TimeSpan Elapsed => _elapsed;

    /// <summary>Processes a chunk of little-endian 16-bit PCM and returns the new state.</summary>
    public UtteranceState Process(ReadOnlySpan<byte> pcm)
    {
        if (State is UtteranceState.Complete or UtteranceState.NoSpeech || pcm.Length < 2) return State;

        var samples = pcm.Length / 2;
        double sum = 0;
        for (var i = 0; i + 1 < pcm.Length; i += 2)
        {
            var s = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i, 2)) / 32768.0;
            sum += s * s;
        }
        var rms = Math.Sqrt(sum / samples);
        Level = Math.Clamp(rms * 8, 0, 1);

        var duration = TimeSpan.FromSeconds((double)pcm.Length / _bytesPerSecond);
        _elapsed += duration;

        if (_elapsed <= Calibration)
        {
            _calibrationSum += rms;
            _calibrationChunks++;
            _noise = Math.Min(MaxCalibratedNoise, _calibrationSum / _calibrationChunks);
            return State;
        }

        var threshold = Math.Max(MinThreshold, _noise * NoiseFactor);
        var loud = rms >= threshold;

        if (State == UtteranceState.Waiting)
        {
            if (loud)
            {
                _voiced += duration;
                if (_voiced >= options.MinSpeech)
                {
                    State = UtteranceState.Speaking;
                    _silence = TimeSpan.Zero;
                }
            }
            else
            {
                // A short burst that didn't last isn't speech. Learn the room's noise from the quiet:
                // quickly when it gets quieter, slowly when it gets louder.
                _voiced = TimeSpan.Zero;
                _noise = rms < _noise ? (_noise + rms) / 2 : _noise * 0.95 + rms * 0.05;
            }
            if (State == UtteranceState.Waiting && _elapsed >= options.NoSpeechTimeout) State = UtteranceState.NoSpeech;
        }
        else
        {
            _silence = loud ? TimeSpan.Zero : _silence + duration;
            if (_silence >= options.SilenceAfterSpeech) State = UtteranceState.Complete;
        }

        if (_elapsed >= options.MaxDuration && State is UtteranceState.Waiting or UtteranceState.Speaking)
            State = State == UtteranceState.Speaking ? UtteranceState.Complete : UtteranceState.NoSpeech;
        return State;
    }

    /// <summary>Ends now: complete if speech was heard, otherwise no speech.</summary>
    public UtteranceState Finish()
    {
        if (State is UtteranceState.Waiting or UtteranceState.Speaking)
            State = State == UtteranceState.Speaking || _voiced > TimeSpan.Zero ? UtteranceState.Complete : UtteranceState.NoSpeech;
        return State;
    }
}

/// <summary>Builds a WAV file around raw 16-bit PCM (what the API's speech endpoints accept).</summary>
public static class WavFile
{
    public static byte[] FromPcm16(ReadOnlySpan<byte> pcm, int sampleRate, int channels = 1)
    {
        var data = pcm.Length - pcm.Length % 2;
        var wav = new byte[44 + data];
        var span = wav.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + data);
        "WAVE"u8.CopyTo(span[8..]);
        "fmt "u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], sampleRate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], data);
        pcm[..data].CopyTo(span[44..]);
        return wav;
    }
}
