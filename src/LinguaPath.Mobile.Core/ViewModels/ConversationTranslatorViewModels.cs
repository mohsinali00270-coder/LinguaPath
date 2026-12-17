using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LinguaPath.Mobile.Core.Api;
using LinguaPath.Mobile.Core.Localization;
using LinguaPath.Mobile.Core.Services;
using LinguaPath.Shared.Contracts.Translation;
using Refit;

namespace LinguaPath.Mobile.Core.ViewModels;

// ===================================================================== conversation (two-way voice) translator

/// <summary>One translated turn on screen: the learner's turns sit on the right, the partner's on the left.</summary>
public sealed record ConversationTurnRow(ConversationTurnDto Dto, string SpeakerName, string SpokenName, string TargetName)
{
    public bool IsMine => Dto.Speaker == ConversationSpeakers.A;
    public bool IsPartner => !IsMine;
    public string Original => Dto.Transcript;
    public string Translation => Dto.Translation.TranslatedText;
    public string Header => $"{SpeakerName} · {SpokenName} → {TargetName}";

    /// <summary>"Auto-detected · 82%" when the app worked out who spoke; empty when they chose.</summary>
    public string DetectionNote =>
        (Dto.AutoDetected ? Localizer.T("Conv_AutoDetected", Math.Round(Dto.Confidence * 100)) : "")
        + (Dto.Translation.IsSample ? (Dto.AutoDetected ? " · " : "") + Localizer.T("Conv_Sample") : "");

    public bool HasDetectionNote => DetectionNote.Length > 0;

    /// <summary>A low-confidence guess gets a hint to fix it with one tap.</summary>
    public bool IsUnsure => Dto.AutoDetected && Dto.Confidence < 0.65;

    /// <summary>Another reading exists (the other person, or another language): the turn can be corrected.</summary>
    public bool CanSwitchSpeaker => Dto.Alternatives.Any(a => !string.IsNullOrWhiteSpace(a.Transcript)) || Dto.AutoDetected;
}

/// <summary>What is saved on the device between visits.</summary>
public sealed record SavedConversation(string? MyLanguage, string? PartnerLanguage, bool AutoSpeak, bool SlowSpeech, List<ConversationTurnDto> Turns);

/// <summary>
/// Conversation translator: the learner and someone who speaks another language talk through the phone. Each turn is heard,
/// the app works out who spoke from the language used, translates into the other person's language and reads it aloud.
/// Modes: tap-to-talk per person, one "auto" microphone, hands-free (listens continuously and stops at pauses) and
/// face-to-face (the partner's half of the screen is upside down so they can read it across a table).
/// </summary>
public sealed partial class ConversationTranslatorViewModel(
    IPracticeApi api,
    IAccountApi account,
    PracticeLanguage state,
    ISpeechService speech,
    IAudioService audio,
    IVoiceActivityRecorder listener,
    IDialogService dialogs,
    IMediaService media,
    IOfflineStore store,
    IUiDispatcher ui) : BaseViewModel
{
    public const string StoreKey = "conversation-translator.json";
    public const int MaxSavedTurns = 200;

    private CancellationTokenSource? _handsFree;
    private bool _restoring;

    public ObservableCollection<TranslateLanguageChoice> MyLanguages { get; } = [];
    public ObservableCollection<TranslateLanguageChoice> PartnerLanguages { get; } = [];
    public ObservableCollection<ConversationTurnRow> Turns { get; } = [];
    public ObservableCollection<string> QuickPhrases { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MyName), nameof(PartnerName), nameof(CanConverse))]
    private TranslateLanguageChoice? myLanguage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PartnerName), nameof(IsPartnerDetect), nameof(CanConverse))]
    private TranslateLanguageChoice? partnerLanguage;

    /// <summary>"a", "b" or "auto" while tap-to-talk is recording; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecording), nameof(IsRecordingMe), nameof(IsRecordingPartner), nameof(IsRecordingAuto),
        nameof(MeMicText), nameof(PartnerMicText), nameof(AutoMicText), nameof(PartnerMicTextForPartner))]
    private string? recordingSpeaker;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HandsFreeText))]
    private bool isHandsFree;

    [ObservableProperty] private bool isListening;
    [ObservableProperty] private double level;
    [ObservableProperty] private bool autoSpeak = true;
    [ObservableProperty] private bool slowSpeech;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTranscriptMode), nameof(FaceToFaceText))]
    private bool isFaceToFace;

    [ObservableProperty] private bool showPhrases;
    [ObservableProperty] private string? draft;
    [ObservableProperty] private string? statusText;

    /// <summary>"a" or "b": who spoke last, so the server can prefer the other person in a close call.</summary>
    [ObservableProperty] private string? lastSpeaker;

    /// <summary>Face-to-face: the latest line for the partner to read (in their language) and for the learner (in theirs).</summary>
    [ObservableProperty] private string? partnerReads;
    [ObservableProperty] private string? iRead;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTurns))]
    private int turnCount;

    public bool HasTurns => TurnCount > 0;
    public bool IsTranscriptMode => !IsFaceToFace;
    public bool IsRecording => RecordingSpeaker is not null;
    public bool IsRecordingMe => RecordingSpeaker == ConversationSpeakers.A;
    public bool IsRecordingPartner => RecordingSpeaker == ConversationSpeakers.B;
    public bool IsRecordingAuto => RecordingSpeaker == ConversationSpeakers.Auto;
    public bool IsPartnerDetect => PartnerLanguage?.IsDetect != false;
    public bool CanConverse => MyLanguage is not null && PartnerLanguage is not null;
    public string MyName => MyLanguage?.Name ?? "";
    public string PartnerName => PartnerLanguage is null or { IsDetect: true } ? Localizer.T("Conv_PartnerUnknown") : PartnerLanguage.Name;
    public string MeMicText => IsRecordingMe ? Localizer.T("Conv_StopAndTranslate") : Localizer.T("Conv_ISpeak", MyName);
    public string PartnerMicText => IsRecordingPartner ? Localizer.T("Conv_StopAndTranslate") : Localizer.T("Conv_PartnerSpeaks", PartnerName);

    /// <summary>The partner's own button in face-to-face mode, written in their language when we know a short phrase for it.</summary>
    public string PartnerMicTextForPartner => IsRecordingPartner ? "■" : "🎤 " + PartnerName;

    public string AutoMicText => IsRecordingAuto ? Localizer.T("Conv_StopAndTranslate") : Localizer.T("Conv_AutoMic");
    public string HandsFreeText => IsHandsFree ? Localizer.T("Conv_HandsFreeOn") : Localizer.T("Conv_HandsFreeOff");
    public string FaceToFaceText => IsFaceToFace ? Localizer.T("Conv_ShowTranscript") : Localizer.T("Conv_FaceToFace");
    public bool HandsFreeSupported => listener.IsSupported;

    // ------------------------------------------------------------------ lifecycle

    public override async Task OnAppearingAsync()
    {
        if (MyLanguages.Count > 0) return;
        await RunAsync(async () =>
        {
            await NativeLanguageResolver.EnsureAsync(state, account, api);
            var languages = (await api.GetTranslationLanguagesAsync()).Data ?? [];
            PartnerLanguages.Add(new TranslateLanguageChoice(TranslateLanguageChoice.Detect, Localizer.T("Conv_DetectPartner"), null));
            foreach (var l in languages)
            {
                MyLanguages.Add(new TranslateLanguageChoice(l.Code, l.Name, l.SpeechLocale));
                PartnerLanguages.Add(new TranslateLanguageChoice(l.Code, l.Name, l.SpeechLocale));
            }
            foreach (var key in PhraseKeys) QuickPhrases.Add(Localizer.T(key));

            var saved = await LoadAsync();
            _restoring = true;
            try
            {
                // Defaults: me = my native language; partner = the language I'm learning (I'm probably abroad), else detect.
                MyLanguage = Find(MyLanguages, saved?.MyLanguage) ?? Find(MyLanguages, state.NativeCode) ?? MyLanguages.FirstOrDefault();
                PartnerLanguage = Find(PartnerLanguages, saved?.PartnerLanguage)
                                  ?? (state.IsoCode is { } learning && !Same(learning, MyLanguage?.Code) ? Find(PartnerLanguages, learning) : null)
                                  ?? PartnerLanguages[0];
                if (saved is not null)
                {
                    AutoSpeak = saved.AutoSpeak;
                    SlowSpeech = saved.SlowSpeech;
                    foreach (var t in saved.Turns) Turns.Add(Row(t));
                    TurnCount = Turns.Count;
                    if (Turns.Count > 0) ShowLatest(Turns[^1].Dto);
                }
            }
            finally
            {
                _restoring = false;
            }
            StatusText = Localizer.T("Conv_Ready");
        });
    }

    public override async Task OnDisappearingAsync()
    {
        StopHandsFree();
        speech.Stop();
        if (audio.IsRecording) await audio.StopRecordingAsync();
        RecordingSpeaker = null;
    }

    partial void OnMyLanguageChanged(TranslateLanguageChoice? value)
    {
        // The two people can't share a language: move the partner off it.
        if (value is not null && PartnerLanguage is { IsDetect: false } p && Same(p.Code, value.Code)) PartnerLanguage = PartnerLanguages[0];
        _ = SaveAsync();
    }

    partial void OnPartnerLanguageChanged(TranslateLanguageChoice? value)
    {
        if (value is { IsDetect: false } && MyLanguage is { } me && Same(me.Code, value.Code))
        {
            ErrorMessage = Localizer.T("Conv_SameLanguage");
            PartnerLanguage = PartnerLanguages[0];
            return;
        }
        _ = SaveAsync();
    }

    partial void OnAutoSpeakChanged(bool value) => _ = SaveAsync();
    partial void OnSlowSpeechChanged(bool value) => _ = SaveAsync();

    // ------------------------------------------------------------------ tap to talk

    [RelayCommand]
    private Task TalkMe() => ToggleRecordingAsync(ConversationSpeakers.A);

    [RelayCommand]
    private Task TalkPartner() => ToggleRecordingAsync(ConversationSpeakers.B);

    [RelayCommand]
    private Task TalkAuto() => ToggleRecordingAsync(ConversationSpeakers.Auto);

    private async Task ToggleRecordingAsync(string speaker)
    {
        if (RecordingSpeaker is { } current)
        {
            // Tapping any microphone while recording stops it; the turn goes to whoever started it.
            RecordingSpeaker = null;
            var recording = await audio.StopRecordingAsync();
            if (recording is null || recording.Duration < TimeSpan.FromMilliseconds(400))
            {
                StatusText = Localizer.T("Conv_TooShort");
                return;
            }
            await TranslateRecordingAsync(recording, current);
            return;
        }

        // The partner may speak before their language is chosen: it is then detected from what they say.
        if (!await ReadyAsync()) return;
        StopHandsFree();
        speech.Stop();
        if (!await audio.StartRecordingAsync())
        {
            await dialogs.AlertAsync(Localizer.T("Conv_Microphone"), Localizer.T("Conv_AllowMicrophone"));
            return;
        }
        RecordingSpeaker = speaker;
        StatusText = speaker switch
        {
            ConversationSpeakers.A => Localizer.T("Conv_ListeningTo", MyName),
            ConversationSpeakers.B => Localizer.T("Conv_ListeningTo", PartnerName),
            _ => Localizer.T("Conv_ListeningAnyone")
        };
    }

    // ------------------------------------------------------------------ hands-free

    // The listening loop runs inside this command; concurrent execution keeps the button enabled so the same tap can stop it.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleHandsFree()
    {
        if (IsHandsFree)
        {
            StopHandsFree();
            return;
        }
        if (!listener.IsSupported)
        {
            await dialogs.AlertAsync(Localizer.T("Conv_HandsFree"), Localizer.T("Conv_HandsFreeUnsupported"));
            return;
        }
        if (!await ReadyAsync()) return;
        if (!await listener.RequestPermissionAsync())
        {
            await dialogs.AlertAsync(Localizer.T("Conv_Microphone"), Localizer.T("Conv_AllowMicrophone"));
            return;
        }
        if (RecordingSpeaker is not null)
        {
            await audio.StopRecordingAsync();
            RecordingSpeaker = null;
        }

        speech.Stop();
        _handsFree = new CancellationTokenSource();
        var ct = _handsFree.Token;
        IsHandsFree = true;
        listener.LevelChanged += OnLevel;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                IsListening = true;
                StatusText = Localizer.T("Conv_ListeningAnyone");
                var recording = await listener.ListenAsync(ListenOptions.Conversation, ct);
                IsListening = false;
                Level = 0;
                if (ct.IsCancellationRequested) break;
                if (recording is null)
                {
                    // Nobody spoke for a while: keep listening.
                    await Task.Delay(150, ct);
                    continue;
                }
                await TranslateRecordingAsync(recording, ConversationSpeakers.Auto);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception ex)
        {
            UnexpectedError?.Invoke(ex, nameof(ConversationTranslatorViewModel));
            ErrorMessage = Localizer.T("Conv_HandsFreeFailed");
        }
        finally
        {
            listener.LevelChanged -= OnLevel;
            IsListening = false;
            IsHandsFree = false;
            Level = 0;
            StatusText = Localizer.T("Conv_Ready");
        }
    }

    /// <summary>"Done talking": ends the current hands-free listen now instead of waiting for the pause.</summary>
    [RelayCommand]
    private void FinishListening()
    {
        if (IsListening) listener.FinishNow();
    }

    private void StopHandsFree()
    {
        if (_handsFree is null) return;
        _handsFree.Cancel();
        _handsFree.Dispose();
        _handsFree = null;
    }

    private void OnLevel(object? sender, double value) => ui.Post(() => Level = value);

    // ------------------------------------------------------------------ typed turns and quick phrases

    [RelayCommand]
    private async Task SendText()
    {
        var text = Draft?.Trim();
        if (string.IsNullOrEmpty(text) || !await ReadyAsync()) return;
        if (await TranslateTextAsync(text, ConversationSpeakers.Auto)) Draft = null;
    }

    /// <summary>A ready-made phrase in the learner's language, said to the partner.</summary>
    [RelayCommand]
    private async Task UsePhrase(string phrase)
    {
        if (!await ReadyAsync()) return;
        if (IsPartnerDetect)
        {
            await dialogs.AlertAsync(Localizer.T("Conv_QuickPhrases"), Localizer.T("Conv_ChoosePartnerFirst"));
            return;
        }
        // The phrases are written in the app's language; translate them into mine first when that differs.
        var text = phrase;
        if (!Same(Localizer.Language, MyLanguage!.Code))
        {
            var mine = await TryAsync(() => api.TranslateAsync(new TranslateRequest(phrase, Localizer.Language, MyLanguage.Code)));
            if (mine?.Data is { } t) text = t.TranslatedText;
        }
        await TranslateTextAsync(text, ConversationSpeakers.A);
    }

    [RelayCommand]
    private void TogglePhrases() => ShowPhrases = !ShowPhrases;

    // ------------------------------------------------------------------ turns

    [RelayCommand]
    private Task Replay(ConversationTurnRow row) =>
        speech.SpeakAsync(row.Translation, LocaleFor(row.Dto.TargetLanguage), SlowSpeech ? 0.7f : 1f);

    [RelayCommand]
    private Task ReplayOriginal(ConversationTurnRow row) =>
        speech.SpeakAsync(row.Original, LocaleFor(row.Dto.SpokenLanguage), SlowSpeech ? 0.7f : 1f);

    /// <summary>
    /// "Wrong person": the app guessed the speaker wrong. Re-translate as the other person, using what speech recognition
    /// heard in their language when it has it.
    /// </summary>
    [RelayCommand]
    private async Task SwitchSpeaker(ConversationTurnRow row)
    {
        var other = row.Dto.Speaker == ConversationSpeakers.A ? ConversationSpeakers.B : ConversationSpeakers.A;
        var otherLanguage = other == ConversationSpeakers.A ? MyLanguage?.Code : PartnerLanguage is { IsDetect: false } p ? p.Code : null;
        var alternative = row.Dto.Alternatives.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.Transcript)
                                                                   && (otherLanguage is null || Same(a.Language, otherLanguage)));
        var text = alternative?.Transcript ?? row.Original;
        var partnerCode = other == ConversationSpeakers.B ? otherLanguage ?? alternative?.Language : PartnerCode;
        if (other == ConversationSpeakers.B && string.IsNullOrEmpty(partnerCode))
        {
            await dialogs.AlertAsync(Localizer.T("Conv_PartnerLanguage"), Localizer.T("Conv_ChoosePartnerFirst"));
            return;
        }

        await RunAsync(async () =>
        {
            var dto = (await api.ConverseTextAsync(new ConversationTextRequest(text, MyLanguage!.Code, partnerCode, other))).Data!;
            var index = Turns.IndexOf(row);
            if (index < 0) return;
            Turns[index] = Row(dto);
            if (index == Turns.Count - 1)
            {
                LastSpeaker = dto.Speaker;
                ShowLatest(dto);
            }
            LearnPartnerLanguage(dto);
            await SaveAsync();
            if (AutoSpeak) await SpeakTurnAsync(dto);
        });
    }

    [RelayCommand]
    private async Task DeleteTurn(ConversationTurnRow row)
    {
        Turns.Remove(row);
        TurnCount = Turns.Count;
        await SaveAsync();
    }

    [RelayCommand]
    private async Task Clear()
    {
        if (Turns.Count == 0) return;
        if (!await dialogs.ConfirmAsync(Localizer.T("Conv_NewConversation"), Localizer.T("Conv_ClearConfirm"), Localizer.T("Clear"), Localizer.T("Cancel"))) return;
        Turns.Clear();
        TurnCount = 0;
        LastSpeaker = null;
        PartnerReads = IRead = null;
        await SaveAsync();
    }

    [RelayCommand]
    private Task Share()
    {
        if (Turns.Count == 0) return dialogs.ToastAsync(Localizer.T("Conv_NothingToShare"));
        var text = TranscriptText(Turns, DateTimeOffset.Now);
        return media.ShareTextFileAsync($"conversation-{DateTime.Now:yyyyMMdd-HHmm}.txt", text, Localizer.T("Conv_ShareTitle"));
    }

    [RelayCommand]
    private void Swap()
    {
        if (MyLanguage is null || PartnerLanguage is not { IsDetect: false } partner) return;
        var me = MyLanguage;
        MyLanguage = Find(MyLanguages, partner.Code) ?? MyLanguage;
        PartnerLanguage = Find(PartnerLanguages, me.Code) ?? PartnerLanguage;
    }

    [RelayCommand]
    private void ToggleFaceToFace() => IsFaceToFace = !IsFaceToFace;

    // ------------------------------------------------------------------ core

    private async Task TranslateRecordingAsync(RecordedAudio recording, string speaker)
    {
        StatusText = Localizer.T("Conv_Translating");
        await RunAsync(async () =>
        {
            await using var stream = await recording.OpenReadAsync();
            var dto = (await api.ConverseSpeechAsync(MyLanguage!.Code, PartnerCode ?? "", speaker, LastSpeaker ?? "",
                string.Join(',', Candidates()), new StreamPart(stream, recording.FileName, recording.ContentType))).Data!;
            await AddTurnAsync(dto);
        });
        if (!HasError) StatusText = IsHandsFree ? Localizer.T("Conv_ListeningAnyone") : Localizer.T("Conv_Ready");
        else StatusText = null;
    }

    private async Task<bool> TranslateTextAsync(string text, string speaker)
    {
        var ok = false;
        StatusText = Localizer.T("Conv_Translating");
        await RunAsync(async () =>
        {
            var dto = (await api.ConverseTextAsync(new ConversationTextRequest(text, MyLanguage!.Code, PartnerCode, speaker, LastSpeaker))).Data!;
            await AddTurnAsync(dto);
            ok = true;
        });
        StatusText = ok ? Localizer.T("Conv_Ready") : null;
        return ok;
    }

    private async Task AddTurnAsync(ConversationTurnDto dto)
    {
        LearnPartnerLanguage(dto);
        Turns.Add(Row(dto));
        while (Turns.Count > MaxSavedTurns) Turns.RemoveAt(0);
        TurnCount = Turns.Count;
        LastSpeaker = dto.Speaker;
        ShowLatest(dto);
        await SaveAsync();
        if (AutoSpeak) await SpeakTurnAsync(dto);
    }

    /// <summary>The partner's language was unknown and they just spoke: from now on it is known.</summary>
    private void LearnPartnerLanguage(ConversationTurnDto dto)
    {
        if (dto.Speaker != ConversationSpeakers.B || !IsPartnerDetect) return;
        if (Find(PartnerLanguages, dto.SpokenLanguage) is not { } found) return;
        PartnerLanguage = found;
        _ = dialogs.ToastAsync(Localizer.T("Conv_PartnerDetected", found.Name));
    }

    private void ShowLatest(ConversationTurnDto dto)
    {
        if (dto.Speaker == ConversationSpeakers.A)
        {
            PartnerReads = dto.Translation.TranslatedText;
            IRead = dto.Transcript;
        }
        else
        {
            IRead = dto.Translation.TranslatedText;
            PartnerReads = dto.Transcript;
        }
    }

    private async Task SpeakTurnAsync(ConversationTurnDto dto)
    {
        try
        {
            // Awaited, so hands-free mode doesn't hear the phone's own voice as the next turn.
            await speech.SpeakAsync(dto.Translation.TranslatedText, LocaleFor(dto.TargetLanguage), SlowSpeech ? 0.7f : 1f);
        }
        catch (Exception)
        {
            // No voice for this language on the device, or speech was stopped: the text is on screen anyway.
        }
    }

    private async Task<bool> ReadyAsync()
    {
        if (CanConverse) return true;
        await dialogs.AlertAsync(Localizer.T("Conv_Title"), Localizer.T("Conv_ChooseLanguages"));
        return false;
    }

    private string? PartnerCode => PartnerLanguage is { IsDetect: false } p ? p.Code : null;

    /// <summary>
    /// Languages the partner might speak while theirs is unknown: the one I'm learning first (I'm probably in a country
    /// that speaks it), then the others. The server tries at most four.
    /// </summary>
    internal IEnumerable<string> Candidates()
    {
        if (PartnerCode is not null) return [];
        var mine = MyLanguage?.Code;
        var learning = state.IsoCode;
        return PartnerLanguages.Where(l => !l.IsDetect && !Same(l.Code, mine))
            .OrderBy(l => Same(l.Code, learning) ? 0 : 1)
            .Select(l => l.Code)
            .Take(4);
    }

    private string LocaleFor(string code) =>
        Find(MyLanguages, code)?.SpeechLocale ?? Find(PartnerLanguages, code)?.SpeechLocale ?? code;

    private ConversationTurnRow Row(ConversationTurnDto dto) =>
        new(dto, dto.Speaker == ConversationSpeakers.A ? Localizer.T("Conv_Me") : Localizer.T("Conv_Partner"),
            NameOf(dto.SpokenLanguage), NameOf(dto.TargetLanguage));

    private string NameOf(string code) => Find(MyLanguages, code)?.Name ?? code;

    private static TranslateLanguageChoice? Find(IEnumerable<TranslateLanguageChoice> list, string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : list.FirstOrDefault(l => !l.IsDetect && Same(l.Code, code));

    /// <summary>"es" and "es-MX" are the same language here.</summary>
    internal static bool Same(string? x, string? y)
    {
        if (string.IsNullOrWhiteSpace(x) || string.IsNullOrWhiteSpace(y)) return false;
        static string Base(string c) => c.StartsWith("zh-", StringComparison.OrdinalIgnoreCase) && c.Length >= 7 ? c[..7] : c.Split('-', '_')[0];
        return Base(x.Trim()).Equals(Base(y.Trim()), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<T?> TryAsync<T>(Func<Task<T>> call) where T : class
    {
        try
        {
            return await call();
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ saving and sharing

    private async Task<SavedConversation?> LoadAsync()
    {
        try
        {
            var json = await store.LoadAsync(StoreKey);
            return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<SavedConversation>(json, JsonDefaults.Options);
        }
        catch (Exception)
        {
            // A damaged file just starts a new conversation.
            return null;
        }
    }

    private async Task SaveAsync()
    {
        if (_restoring || MyLanguages.Count == 0) return;
        try
        {
            var saved = new SavedConversation(MyLanguage?.Code, PartnerCode, AutoSpeak, SlowSpeech, Turns.Select(t => t.Dto).ToList());
            await store.SaveAsync(StoreKey, JsonSerializer.Serialize(saved, JsonDefaults.Options));
        }
        catch (Exception)
        {
            // Saving is a convenience; the conversation on screen is unaffected.
        }
    }

    /// <summary>Plain-text transcript for sharing: each turn's original and translation.</summary>
    public static string TranscriptText(IEnumerable<ConversationTurnRow> turns, DateTimeOffset when)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Localizer.T("Conv_TranscriptHeader", when.ToString("f", CultureInfo.CurrentCulture)));
        sb.AppendLine();
        foreach (var t in turns)
        {
            sb.AppendLine(t.Header);
            sb.AppendLine("  " + t.Original);
            sb.AppendLine("  → " + t.Translation);
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    /// <summary>Everyday phrases for talking to someone in another language (translated from the app's language).</summary>
    private static readonly string[] PhraseKeys =
    [
        "Phrase_Hello", "Phrase_PleaseSpeakSlowly", "Phrase_IDontUnderstand", "Phrase_CanYouRepeat", "Phrase_ThankYou",
        "Phrase_WhereIs", "Phrase_HowMuch", "Phrase_INeedHelp", "Phrase_SpeakIntoPhone", "Phrase_Goodbye"
    ];
}
