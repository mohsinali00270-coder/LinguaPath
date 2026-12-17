using System.Reflection;
using LinguaPath.Mobile.Core.Api;
using LinguaPath.Mobile.Core.Services;
using LinguaPath.Mobile.Core.ViewModels;
using LinguaPath.Shared.Common;
using LinguaPath.Shared.Contracts.Translation;

namespace LinguaPath.UnitTests;

/// <summary>Message translator (WhatsApp, SMS, email… via share, clipboard and the Android text menu).</summary>
public class MessageTranslatorTests
{
    private sealed class MemoryStore : IOfflineStore
    {
        private readonly Dictionary<string, string> _files = [];
        public Task SaveAsync(string key, string content) { _files[key] = content; return Task.CompletedTask; }
        public Task<string?> LoadAsync(string key) => Task.FromResult(_files.GetValueOrDefault(key));
        public bool Exists(string key) => _files.ContainsKey(key);
        public void Remove(string key) => _files.Remove(key);
    }

    /// <summary>
    /// Stand-in for the Refit client: only TranslateAsync is used. Detects Spanish by "hola"/"gracias", otherwise English,
    /// and "translates" by tagging the text with the target language.
    /// </summary>
    public class FakePracticeApi : DispatchProxy
    {
        public List<TranslateRequest> Requests { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(IPracticeApi.TranslateAsync)) throw new NotSupportedException(method?.Name);
            var request = (TranslateRequest)args![0]!;
            Requests.Add(request);
            var from = request.From ?? (request.Text.Contains("hola", StringComparison.OrdinalIgnoreCase)
                                        || request.Text.Contains("gracias", StringComparison.OrdinalIgnoreCase) ? "es" : "en");
            var dto = new TranslationDto(1, request.Text, $"[{request.To}] {request.Text}", from, request.To, request.From is null, false, 42, false,
                DateTimeOffset.UtcNow);
            return Task.FromResult(MyApiResponse<TranslationDto>.Ok(dto));
        }
    }

    private static (MessageTranslatorService Service, FakePracticeApi Api, MemoryStore Store) Create(string myLanguage = "en")
    {
        var api = DispatchProxy.Create<IPracticeApi, FakePracticeApi>();
        var store = new MemoryStore();
        new MessageTranslatorSettings(myLanguage, null, null).SaveAsync(store).GetAwaiter().GetResult();
        var account = DispatchProxy.Create<IAccountApi, FakePracticeApi>();
        return (new MessageTranslatorService(api, account, store, new PracticeLanguage()), (FakePracticeApi)(object)api, store);
    }

    [Fact]
    public async Task A_received_message_is_translated_for_me_and_my_reply_goes_into_its_language()
    {
        var (service, api, store) = Create();

        // Nothing received yet and no reply language chosen: nowhere to translate a reply to.
        Assert.Null(await service.TranslateReplyAsync("See you at five"));

        var received = await service.TranslateReceivedAsync("Hola, ¿nos vemos mañana?");
        Assert.Equal("es", received.From);
        Assert.Equal("en", received.To);
        Assert.Null(api.Requests[^1].From);  // detected, not assumed
        Assert.Equal("es", (await MessageTranslatorSettings.LoadAsync(store)).LastReceivedLanguage);

        var reply = (await service.TranslateReplyAsync("Yes, see you at five"))!;
        Assert.Equal("es", reply.To);
        Assert.Equal("[es] Yes, see you at five", reply.Text);
        Assert.Equal(42, reply.RemainingToday);

        // Back-translation goes from their language into mine.
        Assert.Equal("[en] [es] Yes, see you at five", await service.BackTranslateAsync(reply.Text, "es"));
        Assert.Equal("es", api.Requests[^1].From);
    }

    [Fact]
    public async Task A_message_in_my_own_language_does_not_change_the_reply_language()
    {
        var (service, _, store) = Create();
        await service.TranslateReceivedAsync("gracias");
        await service.TranslateReceivedAsync("thanks, see you");
        Assert.Equal("es", (await MessageTranslatorSettings.LoadAsync(store)).LastReceivedLanguage);
    }

    [Fact]
    public async Task A_chosen_reply_language_wins_over_the_detected_one()
    {
        var (service, _, store) = Create();
        await service.TranslateReceivedAsync("hola");
        await ((await MessageTranslatorSettings.LoadAsync(store)) with { ReplyLanguage = "fr" }).SaveAsync(store);
        Assert.Equal("fr", (await service.TranslateReplyAsync("hello"))!.To);
        // An explicit target beats both.
        Assert.Equal("de", (await service.TranslateReplyAsync("hello", "de"))!.To);
    }

    [Fact]
    public async Task Long_messages_are_clipped_to_the_api_limit()
    {
        var (service, api, _) = Create();
        await service.TranslateReceivedAsync(new string('a', 900));
        Assert.Equal(500, api.Requests[^1].Text.Length);
    }

    [Fact]
    public void Shared_text_waits_until_taken_and_blank_text_is_ignored()
    {
        var inbox = new IncomingText();
        var raised = 0;
        inbox.Arrived += (_, _) => raised++;

        inbox.Set("   ");
        Assert.False(inbox.HasPending);
        Assert.Equal(0, raised);

        inbox.Set("  Hola amigo ", isReply: true);
        Assert.True(inbox.HasPending);
        Assert.True(inbox.PendingIsReply);
        Assert.Equal(1, raised);
        Assert.Equal("Hola amigo", inbox.Take());
        Assert.False(inbox.HasPending);
        Assert.Null(inbox.Take());
    }

    [Fact]
    public async Task Damaged_settings_start_empty()
    {
        var store = new MemoryStore();
        await store.SaveAsync(MessageTranslatorSettings.StoreKey, "{not json");
        Assert.Equal(MessageTranslatorSettings.Empty, await MessageTranslatorSettings.LoadAsync(store));
        Assert.Equal("it", new MessageTranslatorSettings(null, "it", "es").EffectiveReplyLanguage);
        Assert.Equal("es", new MessageTranslatorSettings(null, null, "es").EffectiveReplyLanguage);
    }
}
