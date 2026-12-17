using System.Text;
using System.Text.Json;
using LinguaPath.Api.Infrastructure;
using LinguaPath.Application.Features.Billing;
using LinguaPath.Application.Features.Tutor;
using LinguaPath.Domain.Constants;
using LinguaPath.Shared.Common;
using LinguaPath.Shared.Contracts.Billing;
using LinguaPath.Shared.Contracts.Tutor;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LinguaPath.Api.Controllers;

/// <summary>The AI tutor: a talking avatar the learner designs, which chats and corrects grammar and phrasing.</summary>
[Route("api/v1/tutor")]
[Authorize(Policy = Policies.LearnerOnly)]
public sealed class TutorController(ITutorService tutor) : ApiControllerBase
{
    /// <summary>The learner's tutor (name, look, personality, correction level); a default one until they save their own.</summary>
    [HttpGet("profile")]
    [ProducesResponseType<MyApiResponse<TutorProfileDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Profile(CancellationToken ct) => OkData(await tutor.ProfileAsync(CurrentUserId, ct));

    /// <summary>Saves the tutor. Premium looks need a plan with "tutor_premium_looks" (403 plan_required otherwise).</summary>
    [HttpPut("profile")]
    [ProducesResponseType<MyApiResponse<TutorProfileDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SaveProfile(SaveTutorProfileRequest request, CancellationToken ct) =>
        FromResult(await tutor.SaveProfileAsync(CurrentUserId, request, ct));

    /// <summary>Every look option, which are premium, and whether the learner's plan unlocks premium looks and voice.</summary>
    [HttpGet("options")]
    [ProducesResponseType<MyApiResponse<TutorOptionsDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Options(CancellationToken ct) => OkData(await tutor.OptionsAsync(CurrentUserId, ct));

    /// <summary>A typed message: the tutor's reply, corrections, better phrases, a tip and the face's mood.</summary>
    [HttpPost("chat")]
    [ProducesResponseType<MyApiResponse<TutorReplyDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Chat(TutorChatRequest request, CancellationToken ct) =>
        FromResult(await tutor.ChatAsync(CurrentUserId, request, ct));

    /// <summary>
    /// A spoken message. Multipart: audio (WAV, up to 60 s), mode, languageId, topic, history (JSON array of {role, text}).
    /// Recognised in the learning language; the reply includes what was heard.
    /// </summary>
    [HttpPost("speak")]
    [RequestSizeLimit(11 * 1024 * 1024)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<MyApiResponse<TutorReplyDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Speak([FromForm] TutorMode mode, [FromForm] int? languageId, [FromForm] string? topic,
        [FromForm] string? history, IFormFile audio, CancellationToken ct)
    {
        var bytes = await AudioUpload.ReadAsync(audio, ct);
        if (bytes is null) return ProblemResults.ToResult(HttpContext, AudioUpload.Invalid);
        List<TutorTurnDto>? turns = null;
        if (!string.IsNullOrWhiteSpace(history) && history.Length <= 20_000)
        {
            try
            {
                turns = JsonSerializer.Deserialize<List<TutorTurnDto>>(history, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            catch (JsonException)
            {
                // A broken history just means the tutor starts afresh.
            }
        }
        return FromResult(await tutor.SpeakAsync(CurrentUserId, new TutorChatRequest(languageId, mode, topic, turns, ""), bytes, ct));
    }
}

/// <summary>Plans, the free trial and store subscriptions.</summary>
[Route("api/v1/billing")]
[Authorize(Policy = Policies.LearnerOnly)]
public sealed class BillingController(IBillingService billing, IEntitlementService entitlements) : ApiControllerBase
{
    /// <summary>Plans on sale, with prices, features, limits, store product ids and which one the learner has.</summary>
    [HttpGet("plans")]
    [ProducesResponseType<MyApiResponse<IReadOnlyList<PlanDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Plans(CancellationToken ct) => OkData(await billing.PlansAsync(CurrentUserId, ct));

    /// <summary>The learner's plan, trial, renewal date, features and limits.</summary>
    [HttpGet("me")]
    [ProducesResponseType<MyApiResponse<EntitlementsDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Me(CancellationToken ct) => OkData(await entitlements.GetAsync(CurrentUserId, ct));

    /// <summary>Starts the free trial (once per account) when it didn't start automatically.</summary>
    [HttpPost("trial")]
    [ProducesResponseType<MyApiResponse<EntitlementsDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> StartTrial(CancellationToken ct) => FromResult(await billing.StartTrialAsync(CurrentUserId, ct));

    /// <summary>After a store purchase: the server checks it with Google Play / the App Store and unlocks the plan.</summary>
    [HttpPost("purchases/verify")]
    [ProducesResponseType<MyApiResponse<EntitlementsDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Verify(VerifyPurchaseRequest request, CancellationToken ct) =>
        FromResult(await billing.VerifyPurchaseAsync(CurrentUserId, request, ct));

    /// <summary>"Restore purchases": every subscription the device's store account has.</summary>
    [HttpPost("purchases/restore")]
    [ProducesResponseType<MyApiResponse<EntitlementsDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Restore(RestorePurchasesRequest request, CancellationToken ct) =>
        FromResult(await billing.RestoreAsync(CurrentUserId, request, ct));

    /// <summary>Billing history: trial, purchases, renewals, cancellations.</summary>
    [HttpGet("history")]
    [ProducesResponseType<MyApiResponse<IReadOnlyList<BillingEventDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History(CancellationToken ct) => OkData(await billing.HistoryAsync(CurrentUserId, ct));
}

/// <summary>
/// Store server notifications (renewals, cancellations, refunds). The body is only used to find which purchase changed;
/// its state is always read again from the store's API, so a forged notification can't change anything.
/// </summary>
[Route("api/v1/billing/notifications")]
[AllowAnonymous]
public sealed class BillingNotificationsController(IBillingService billing, ILogger<BillingNotificationsController> logger) : ControllerBase
{
    /// <summary>Google Play real-time developer notifications, delivered by a Pub/Sub push subscription.</summary>
    [HttpPost("google")]
    [RequestSizeLimit(64 * 1024)]
    public async Task<IActionResult> Google([FromBody] JsonElement body, CancellationToken ct)
    {
        try
        {
            var data = body.GetProperty("message").GetProperty("data").GetString();
            using var doc = JsonDocument.Parse(Convert.FromBase64String(data ?? ""));
            if (doc.RootElement.TryGetProperty("subscriptionNotification", out var n) &&
                n.TryGetProperty("purchaseToken", out var token) && token.GetString() is { Length: > 0 and <= 1000 } t)
                await billing.RefreshFromStoreAsync(PaymentProvider.GooglePlay, t, ct);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            logger.LogWarning("Unreadable Google Play notification ignored");
        }
        // Always 200 so Pub/Sub doesn't retry forever; a missed update is caught at the next app check.
        return Ok();
    }

    /// <summary>App Store Server Notifications V2.</summary>
    [HttpPost("apple")]
    [RequestSizeLimit(256 * 1024)]
    public async Task<IActionResult> Apple([FromBody] JsonElement body, CancellationToken ct)
    {
        try
        {
            var payload = Payload(body.GetProperty("signedPayload").GetString()!);
            var tx = Payload(payload.GetProperty("data").GetProperty("signedTransactionInfo").GetString()!);
            if (tx.GetProperty("originalTransactionId").GetString() is { Length: > 0 and <= 100 } id)
                await billing.RefreshFromStoreAsync(PaymentProvider.AppStore, id, ct);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            logger.LogWarning("Unreadable App Store notification ignored");
        }
        return Ok();
    }

    private static JsonElement Payload(string jws)
    {
        var part = jws.Split('.')[1].Replace('-', '+').Replace('_', '/');
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(part.PadRight(part.Length + (4 - part.Length % 4) % 4, '=')));
        return JsonDocument.Parse(json).RootElement.Clone();
    }
}
