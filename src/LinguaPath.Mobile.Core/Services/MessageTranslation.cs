using System.Text.Json;
using LinguaPath.Mobile.Core.Api;
using LinguaPath.Shared.Contracts.Translation;

namespace LinguaPath.Mobile.Core.Services;

/// <summary>Clipboard and plain-text sharing (to WhatsApp, SMS, email…). Implemented by the MAUI app.</summary>
public interface ITextTools
{
    Task<string?> GetClipboardTextAsync();
    Task SetClipboardTextAsync(string text);
    bool ClipboardHasText { get; }

    /// <summary>The system share sheet with plain text, so the user can pick WhatsApp, Messages, Mail…</summary>
    Task ShareTextAsync(string text, string title);
}

/// <summary>
/// Text handed to the app from outside: "Share → LinguaPath" or "Translate (LinguaPath)" in another app's text menu.
/// The Message translator screen picks it up.
/// </summary>
public sealed class IncomingText
{
    private string? _pending;

    public bool HasPending => !string.IsNullOrWhiteSpace(_pending);

    /// <summary>True when the text is the user's own draft (translate it into the partner's language), not a received message.</summary>
    public bool PendingIsReply { get; private set; }

    public event EventHandler? Arrived;

    public void Set(string? text, bool isReply = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _pending = text.Trim();
        PendingIsReply = isReply;
        Arrived?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Returns and clears the pending text.</summary>
    public string? Take()
    {
        var text = _pending;
        _pending = null;
        return text;
    }
}

/// <summary>Message translator choices kept on the device (shared by the app screen and the Android text-menu popup).</summary>
/// <param name="MyLanguage">The language messages are translated into for me. Null: my native language.</param>
/// <param name="ReplyLanguage">The language my replies are translated into. Null: the language of the last message I received.</param>
/// <param name="LastReceivedLanguage">Detected language of the last received message.</param>
public sealed record MessageTranslatorSettings(string? MyLanguage, string? ReplyLanguage, string? LastReceivedLanguage)
{
    public const string StoreKey = "message-translator.json";

    public static MessageTranslatorSettings Empty { get; } = new(null, null, null);

    public static async Task<MessageTranslatorSettings> LoadAsync(IOfflineStore store)
    {
        try
        {
            var json = await store.LoadAsync(StoreKey);
            return string.IsNullOrWhiteSpace(json) ? Empty : JsonSerializer.Deserialize<MessageTranslatorSettings>(json, JsonDefaults.Options) ?? Empty;
        }
        catch (Exception)
        {
            return Empty;
        }
    }

    public async Task SaveAsync(IOfflineStore store)
    {
        try
        {
            await store.SaveAsync(StoreKey, JsonSerializer.Serialize(this, JsonDefaults.Options));
        }
        catch (Exception)
        {
            // A preference; nothing to lose.
        }
    }

    /// <summary>Where a reply goes: the chosen reply language, else the language the other person last wrote in.</summary>
    public string? EffectiveReplyLanguage => ReplyLanguage ?? LastReceivedLanguage;
}

public sealed record MessageTranslation(string Text, string From, string To, bool IsSample, int RemainingToday);

/// <summary>
/// Translating messages from other apps. A received message goes into my language (its language is detected and
/// remembered); my reply goes into the language the other person wrote in.
/// </summary>
public sealed class MessageTranslatorService(IPracticeApi api, IAccountApi account, IOfflineStore store, ViewModels.PracticeLanguage state)
{
    public Task<MessageTranslatorSettings> SettingsAsync() => MessageTranslatorSettings.LoadAsync(store);

    public async Task<string> MyLanguageAsync(MessageTranslatorSettings? settings = null)
    {
        settings ??= await SettingsAsync();
        if (settings.MyLanguage is { } chosen) return chosen;
        await ViewModels.NativeLanguageResolver.EnsureAsync(state, account, api);
        return state.NativeCode;
    }

    /// <summary>Received message → my language. Remembers the language it was written in, for the reply.</summary>
    public async Task<MessageTranslation> TranslateReceivedAsync(string text, CancellationToken ct = default)
    {
        var settings = await SettingsAsync();
        var mine = await MyLanguageAsync(settings);
        var dto = (await api.TranslateAsync(new TranslateRequest(Clip(text), null, mine), ct)).Data!;
        if (!string.IsNullOrWhiteSpace(dto.From) && dto.From != "?" && !SameLanguage(dto.From, mine))
            await (settings with { LastReceivedLanguage = dto.From }).SaveAsync(store);
        return new MessageTranslation(dto.TranslatedText, dto.From, dto.To, dto.IsSample, dto.RemainingToday);
    }

    /// <summary>
    /// My reply → the other person's language. Null when there is no language to translate into yet
    /// (no message received and no reply language chosen).
    /// </summary>
    public async Task<MessageTranslation?> TranslateReplyAsync(string text, string? to = null, CancellationToken ct = default)
    {
        var settings = await SettingsAsync();
        var target = to ?? settings.EffectiveReplyLanguage;
        if (string.IsNullOrWhiteSpace(target)) return null;
        var dto = (await api.TranslateAsync(new TranslateRequest(Clip(text), null, target), ct)).Data!;
        return new MessageTranslation(dto.TranslatedText, dto.From, dto.To, dto.IsSample, dto.RemainingToday);
    }

    /// <summary>Translates a reply back into my language, so I can check it says what I meant.</summary>
    public async Task<string> BackTranslateAsync(string translated, string from, CancellationToken ct = default)
    {
        var mine = await MyLanguageAsync();
        return (await api.TranslateAsync(new TranslateRequest(Clip(translated), from, mine), ct)).Data!.TranslatedText;
    }

    /// <summary>The API translates at most 500 characters at a time.</summary>
    internal static string Clip(string text)
    {
        text = text.Trim();
        return text.Length <= 500 ? text : text[..500];
    }

    public static bool SameLanguage(string? x, string? y) => ViewModels.ConversationTranslatorViewModel.Same(x, y);
}
