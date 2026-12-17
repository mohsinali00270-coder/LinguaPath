using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LinguaPath.Mobile.Core.Api;
using LinguaPath.Mobile.Core.Localization;
using LinguaPath.Mobile.Core.Services;

namespace LinguaPath.Mobile.Core.ViewModels;

/// <summary>
/// Message translator: for chats in other apps (WhatsApp, SMS, email…). Paste or share a message you received to read it
/// in your language; write your reply in your language and get it in theirs, check what it says, then copy or share it back.
/// On Android the same thing works without leaving the other app: select text → "Translate (LinguaPath)".
/// </summary>
public sealed partial class MessageTranslatorViewModel(
    IPracticeApi api,
    IAccountApi account,
    PracticeLanguage state,
    MessageTranslatorService translator,
    IncomingText incoming,
    ITextTools text,
    ISpeechService speech,
    IOfflineStore store,
    IDialogService dialogs) : BaseViewModel
{
    public ObservableCollection<TranslateLanguageChoice> MyLanguages { get; } = [];
    public ObservableCollection<TranslateLanguageChoice> ReplyLanguages { get; } = [];

    [ObservableProperty] private TranslateLanguageChoice? myLanguage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReplyHint))]
    private TranslateLanguageChoice? replyLanguage;

    [ObservableProperty] private string? receivedText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReceivedTranslation))]
    private string? receivedTranslation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReplyHint))]
    private string? receivedLanguage;

    [ObservableProperty] private string? receivedNote;
    [ObservableProperty] private string? replyText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReplyTranslation))]
    private string? replyTranslation;

    [ObservableProperty] private string? replyTranslationLanguage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReplyCheck))]
    private string? replyCheck;

    [ObservableProperty] private string? remainingText;
    [ObservableProperty] private bool canPaste;

    private bool _loading;

    public bool HasReceivedTranslation => !string.IsNullOrWhiteSpace(ReceivedTranslation);
    public bool HasReplyTranslation => !string.IsNullOrWhiteSpace(ReplyTranslation);
    public bool HasReplyCheck => !string.IsNullOrWhiteSpace(ReplyCheck);

    /// <summary>"Your reply will be translated into Spanish."</summary>
    public string ReplyHint
    {
        get
        {
            var target = ReplyTarget;
            return target is null ? Localizer.T("Msg_ReplyNoLanguage") : Localizer.T("Msg_ReplyInto", NameOf(target));
        }
    }

    private string? ReplyTarget => ReplyLanguage is { IsDetect: false } r ? r.Code : ReceivedLanguage;

    // ------------------------------------------------------------------ lifecycle

    public override async Task OnAppearingAsync()
    {
        incoming.Arrived -= OnIncoming;
        incoming.Arrived += OnIncoming;
        CanPaste = text.ClipboardHasText;

        if (MyLanguages.Count == 0)
        {
            await RunAsync(async () =>
            {
                await NativeLanguageResolver.EnsureAsync(state, account, api);
                var languages = (await api.GetTranslationLanguagesAsync()).Data ?? [];
                ReplyLanguages.Add(new TranslateLanguageChoice(TranslateLanguageChoice.Detect, Localizer.T("Msg_TheirLanguage"), null));
                foreach (var l in languages)
                {
                    MyLanguages.Add(new TranslateLanguageChoice(l.Code, l.Name, l.SpeechLocale));
                    ReplyLanguages.Add(new TranslateLanguageChoice(l.Code, l.Name, l.SpeechLocale));
                }
                var settings = await translator.SettingsAsync();
                _loading = true;
                try
                {
                    MyLanguage = Find(MyLanguages, settings.MyLanguage) ?? Find(MyLanguages, state.NativeCode) ?? MyLanguages.FirstOrDefault();
                    ReplyLanguage = Find(ReplyLanguages, settings.ReplyLanguage) ?? ReplyLanguages[0];
                    ReceivedLanguage = settings.LastReceivedLanguage;
                }
                finally
                {
                    _loading = false;
                }
            });
        }
        await TakeIncomingAsync();
    }

    public override Task OnDisappearingAsync()
    {
        incoming.Arrived -= OnIncoming;
        speech.Stop();
        return Task.CompletedTask;
    }

    private void OnIncoming(object? sender, EventArgs e) => _ = TakeIncomingAsync();

    /// <summary>Text shared into the app: a received message (translate it for me) or my own draft (translate it for them).</summary>
    private async Task TakeIncomingAsync()
    {
        if (!incoming.HasPending || MyLanguages.Count == 0) return;
        var isReply = incoming.PendingIsReply;
        var shared = incoming.Take();
        if (isReply)
        {
            ReplyText = shared;
            await TranslateReply();
        }
        else
        {
            ReceivedText = shared;
            await TranslateReceived();
        }
    }

    partial void OnMyLanguageChanged(TranslateLanguageChoice? value) => _ = SaveAsync();
    partial void OnReplyLanguageChanged(TranslateLanguageChoice? value) => _ = SaveAsync();

    private async Task SaveAsync()
    {
        if (_loading || MyLanguages.Count == 0) return;
        var settings = await translator.SettingsAsync();
        await (settings with
        {
            MyLanguage = MyLanguage?.Code,
            ReplyLanguage = ReplyLanguage is { IsDetect: false } r ? r.Code : null
        }).SaveAsync(store);
    }

    // ------------------------------------------------------------------ received message

    [RelayCommand]
    private async Task PasteReceived()
    {
        var clip = await text.GetClipboardTextAsync();
        if (string.IsNullOrWhiteSpace(clip))
        {
            await dialogs.ToastAsync(Localizer.T("Msg_ClipboardEmpty"));
            return;
        }
        ReceivedText = clip.Trim();
        await TranslateReceived();
    }

    [RelayCommand]
    private async Task TranslateReceived()
    {
        if (string.IsNullOrWhiteSpace(ReceivedText))
        {
            Errors.Set("Received", Localizer.T("Msg_PasteAMessage"));
            return;
        }
        await RunAsync(async () =>
        {
            var result = await translator.TranslateReceivedAsync(ReceivedText);
            ReceivedTranslation = result.Text;
            if (!ConversationTranslatorViewModel.Same(result.From, result.To)) ReceivedLanguage = result.From;
            ReceivedNote = Localizer.T("Msg_WrittenIn", NameOf(result.From)) + (result.IsSample ? " · " + Localizer.T("Conv_Sample") : "");
            Remaining(result.RemainingToday);
        });
    }

    [RelayCommand]
    private Task ListenReceived() =>
        string.IsNullOrWhiteSpace(ReceivedText) ? Task.CompletedTask : speech.SpeakAsync(ReceivedText, LocaleFor(ReceivedLanguage));

    [RelayCommand]
    private Task CopyReceived() => CopyAsync(ReceivedTranslation);

    // ------------------------------------------------------------------ reply

    [RelayCommand]
    private async Task TranslateReply()
    {
        if (string.IsNullOrWhiteSpace(ReplyText))
        {
            Errors.Set("Reply", Localizer.T("Msg_WriteAReply"));
            return;
        }
        if (ReplyTarget is not { } target)
        {
            await dialogs.AlertAsync(Localizer.T("Msg_Title"), Localizer.T("Msg_ReplyNoLanguage"));
            return;
        }
        await RunAsync(async () =>
        {
            var result = (await translator.TranslateReplyAsync(ReplyText, target))!;
            ReplyTranslation = result.Text;
            ReplyTranslationLanguage = result.To;
            ReplyCheck = null;
            Remaining(result.RemainingToday);
        });
    }

    /// <summary>Back-translation: what the translated reply says, in my language.</summary>
    [RelayCommand]
    private async Task CheckReply()
    {
        if (string.IsNullOrWhiteSpace(ReplyTranslation) || ReplyTranslationLanguage is null) return;
        await RunAsync(async () => ReplyCheck = await translator.BackTranslateAsync(ReplyTranslation, ReplyTranslationLanguage));
    }

    [RelayCommand]
    private Task CopyReply() => CopyAsync(ReplyTranslation);

    /// <summary>Share sheet: send the translated reply straight to WhatsApp, Messages, Mail…</summary>
    [RelayCommand]
    private Task ShareReply() =>
        string.IsNullOrWhiteSpace(ReplyTranslation) ? Task.CompletedTask : text.ShareTextAsync(ReplyTranslation, Localizer.T("Msg_SendReply"));

    [RelayCommand]
    private Task ListenReply() =>
        string.IsNullOrWhiteSpace(ReplyTranslation) ? Task.CompletedTask : speech.SpeakAsync(ReplyTranslation, LocaleFor(ReplyTranslationLanguage));

    [RelayCommand]
    private void Clear()
    {
        ReceivedText = ReceivedTranslation = ReceivedNote = null;
        ReplyText = ReplyTranslation = ReplyCheck = null;
        Errors.Clear();
        ErrorMessage = null;
    }

    // ------------------------------------------------------------------ helpers

    private async Task CopyAsync(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        await text.SetClipboardTextAsync(value);
        await dialogs.ToastAsync(Localizer.T("Msg_Copied"));
    }

    private void Remaining(int left) => RemainingText = left >= 0 ? Localizer.T("Msg_Remaining", left) : null;

    private string NameOf(string? code) => Find(MyLanguages, code)?.Name ?? code ?? "?";

    private string? LocaleFor(string? code) => Find(MyLanguages, code)?.SpeechLocale ?? code;

    private static TranslateLanguageChoice? Find(IEnumerable<TranslateLanguageChoice> list, string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : list.FirstOrDefault(l => !l.IsDetect && ConversationTranslatorViewModel.Same(l.Code, code));
}
