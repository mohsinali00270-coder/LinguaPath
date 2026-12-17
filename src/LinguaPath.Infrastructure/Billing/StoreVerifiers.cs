using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LinguaPath.Application.Features.Billing;
using LinguaPath.Shared.Contracts.Billing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LinguaPath.Infrastructure.Billing;

/// <summary>Store accounts for checking purchases (section "Billing" in appsettings or user secrets).</summary>
public sealed class BillingOptions
{
    public const string Section = "Billing";

    /// <summary>Accept test purchases with tokens starting "sandbox:" (development and tests only; never in production).</summary>
    public bool AllowSandbox { get; set; }

    /// <summary>Android package name, e.g. com.linguapath.app.</summary>
    public string? GooglePlayPackageName { get; set; }
    /// <summary>Service-account JSON (or a path to it) with access to the Google Play Developer API ("View financial data").</summary>
    public string? GooglePlayServiceAccount { get; set; }

    /// <summary>iOS bundle id.</summary>
    public string? AppStoreBundleId { get; set; }
    /// <summary>App Store Connect → Users and Access → Integrations → In-App Purchase key: issuer id, key id and the .p8 key (text or path).</summary>
    public string? AppStoreIssuerId { get; set; }
    public string? AppStoreKeyId { get; set; }
    public string? AppStorePrivateKey { get; set; }
    /// <summary>Use Apple's sandbox environment (TestFlight / sandbox testers).</summary>
    public bool AppStoreUseSandbox { get; set; }
}

internal static class Jwt
{
    public static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    /// <summary>The payload of a JWS (header.payload.signature).</summary>
    public static JsonDocument Payload(string jws)
    {
        var parts = jws.Split('.');
        if (parts.Length != 3) throw new FormatException("Not a JWS.");
        return JsonDocument.Parse(FromB64(parts[1]));
    }

    public static async Task<string> ReadSecretAsync(string value, CancellationToken ct)
    {
        var raw = value.Trim();
        return raw.StartsWith('{') || raw.StartsWith("-----", StringComparison.Ordinal) ? raw : await File.ReadAllTextAsync(raw, ct);
    }

    public static DateTimeOffset FromMillis(JsonElement e) =>
        DateTimeOffset.FromUnixTimeMilliseconds(e.ValueKind == JsonValueKind.String ? long.Parse(e.GetString()!, CultureInfo.InvariantCulture) : e.GetInt64());
}

// ===================================================================== sandbox (development and tests)

/// <summary>
/// Test purchases without a store. Token "sandbox:anything" is an active subscription, "sandbox-canceled:…" one that won't renew,
/// "sandbox-expired:…" an expired one and "sandbox-pending:…" a pending payment. Off unless Billing:AllowSandbox is true.
/// </summary>
internal sealed class SandboxStoreVerifier(IOptions<BillingOptions> options, TimeProvider clock) : IStoreVerifier
{
    public PaymentProvider Provider => PaymentProvider.Sandbox;
    public bool IsConfigured => options.Value.AllowSandbox;

    public Task<StorePurchase?> VerifyAsync(string productId, string token, CancellationToken ct = default)
    {
        var colon = token.IndexOf(':');
        if (colon <= 0) return Task.FromResult<StorePurchase?>(null);
        var state = token[..colon] switch
        {
            "sandbox" => StorePurchaseState.Active,
            "sandbox-canceled" => StorePurchaseState.Canceled,
            "sandbox-expired" => StorePurchaseState.Expired,
            "sandbox-pending" => StorePurchaseState.Pending,
            _ => (StorePurchaseState?)null
        };
        if (state is null) return Task.FromResult<StorePurchase?>(null);
        var now = clock.GetUtcNow();
        var yearly = productId.Contains("year", StringComparison.OrdinalIgnoreCase);
        var expires = state == StorePurchaseState.Expired ? now.AddMinutes(-1) : yearly ? now.AddYears(1) : now.AddMonths(1);
        return Task.FromResult<StorePurchase?>(new StorePurchase(productId, token, $"SANDBOX.{Math.Abs(token.GetHashCode()):X}", state.Value,
            now, expires, state == StorePurchaseState.Active, false, null, null));
    }
}

// ===================================================================== Google Play

/// <summary>Google Play Developer API: purchases.subscriptionsv2.get, then acknowledges new purchases (unacknowledged ones are refunded after 3 days).</summary>
internal sealed class GooglePlayStoreVerifier(IOptions<BillingOptions> options, IHttpClientFactory http, ILogger<GooglePlayStoreVerifier> logger)
    : IStoreVerifier
{
    private static readonly SemaphoreSlim TokenGate = new(1, 1);
    private static (string Token, DateTimeOffset Expires)? _accessToken;

    public PaymentProvider Provider => PaymentProvider.GooglePlay;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.GooglePlayPackageName) && !string.IsNullOrWhiteSpace(options.Value.GooglePlayServiceAccount);

    public async Task<StorePurchase?> VerifyAsync(string productId, string token, CancellationToken ct = default)
    {
        var package = Uri.EscapeDataString(options.Value.GooglePlayPackageName!);
        var client = http.CreateClient("billing");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://androidpublisher.googleapis.com/androidpublisher/v3/applications/{package}/purchases/subscriptionsv2/tokens/{Uri.EscapeDataString(token)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.BadRequest) return null;
            if (!response.IsSuccessStatusCode)
                throw new StoreUnavailableException($"Google Play answered {(int)response.StatusCode}. Please try again in a few minutes.");
            var purchase = Parse(await response.Content.ReadAsStringAsync(ct), productId, token);
            if (purchase is not null && purchase.State is StorePurchaseState.Active or StorePurchaseState.GracePeriod or StorePurchaseState.Canceled
                && NeedsAcknowledge) await AcknowledgeAsync(client, package, productId, token, ct);
            return purchase;
        }
        catch (HttpRequestException ex)
        {
            throw new StoreUnavailableException("Google Play can't be reached right now. Please try again in a few minutes.", ex);
        }
    }

    private bool NeedsAcknowledge { get; set; }

    /// <summary>Reads a SubscriptionPurchaseV2 resource; null when it doesn't contain <paramref name="productId"/>.</summary>
    internal StorePurchase? Parse(string json, string productId, string token)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        JsonElement? item = null;
        if (root.TryGetProperty("lineItems", out var items))
            foreach (var li in items.EnumerateArray())
                if (li.TryGetProperty("productId", out var p) && p.GetString() == productId) item = li;
        if (item is not { } line) return null;

        var state = (root.TryGetProperty("subscriptionState", out var s) ? s.GetString() : null) switch
        {
            "SUBSCRIPTION_STATE_ACTIVE" => StorePurchaseState.Active,
            "SUBSCRIPTION_STATE_CANCELED" => StorePurchaseState.Canceled,
            "SUBSCRIPTION_STATE_IN_GRACE_PERIOD" => StorePurchaseState.GracePeriod,
            "SUBSCRIPTION_STATE_ON_HOLD" => StorePurchaseState.OnHold,
            "SUBSCRIPTION_STATE_PAUSED" => StorePurchaseState.Paused,
            "SUBSCRIPTION_STATE_PENDING" => StorePurchaseState.Pending,
            "SUBSCRIPTION_STATE_PENDING_PURCHASE_CANCELED" => StorePurchaseState.Expired,
            _ => StorePurchaseState.Expired
        };
        var expires = line.TryGetProperty("expiryTime", out var e) && DateTimeOffset.TryParse(e.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var exp) ? exp : DateTimeOffset.MinValue;
        var started = root.TryGetProperty("startTime", out var st) && DateTimeOffset.TryParse(st.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var start) ? start : DateTimeOffset.UtcNow;
        var autoRenew = line.TryGetProperty("autoRenewingPlan", out var plan) && plan.TryGetProperty("autoRenewEnabled", out var ar) && ar.GetBoolean();
        var intro = line.TryGetProperty("offerDetails", out var offer) && offer.TryGetProperty("offerId", out var oid) && !string.IsNullOrEmpty(oid.GetString());
        NeedsAcknowledge = root.TryGetProperty("acknowledgementState", out var ack) && ack.GetString() == "ACKNOWLEDGEMENT_STATE_PENDING";
        var order = root.TryGetProperty("latestOrderId", out var o) ? o.GetString() : null;
        return new StorePurchase(productId, token, order, state, started, expires, autoRenew, intro, null, null);
    }

    private async Task AcknowledgeAsync(HttpClient client, string package, string productId, string token, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://androidpublisher.googleapis.com/androidpublisher/v3/applications/{package}/purchases/subscriptions/{Uri.EscapeDataString(productId)}/tokens/{Uri.EscapeDataString(token)}:acknowledge");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) logger.LogWarning("Google Play acknowledge answered {Status}", (int)response.StatusCode);
        }
        catch (HttpRequestException ex)
        {
            // The app acknowledges too; the next check tries again.
            logger.LogWarning(ex, "Google Play acknowledge failed");
        }
    }

    private async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        if (_accessToken is { } cached && cached.Expires > DateTimeOffset.UtcNow) return cached.Token;
        await TokenGate.WaitAsync(ct);
        try
        {
            if (_accessToken is { } again && again.Expires > DateTimeOffset.UtcNow) return again.Token;
            using var doc = JsonDocument.Parse(await Jwt.ReadSecretAsync(options.Value.GooglePlayServiceAccount!, ct));
            var email = doc.RootElement.GetProperty("client_email").GetString()!;
            var key = doc.RootElement.GetProperty("private_key").GetString()!;
            var tokenUri = doc.RootElement.TryGetProperty("token_uri", out var t) ? t.GetString()! : "https://oauth2.googleapis.com/token";
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var header = Jwt.B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
            var claims = Jwt.B64(JsonSerializer.SerializeToUtf8Bytes(new
            {
                iss = email, scope = "https://www.googleapis.com/auth/androidpublisher", aud = tokenUri, iat = now, exp = now + 3600
            }));
            using var rsa = RSA.Create();
            rsa.ImportFromPem(key);
            var signature = Jwt.B64(rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            using var response = await http.CreateClient("billing").PostAsync(tokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = $"{header}.{claims}.{signature}"
            }), ct);
            if (!response.IsSuccessStatusCode) throw new StoreUnavailableException("Google Play sign-in failed. Check Billing:GooglePlayServiceAccount.");
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var token = answer.RootElement.GetProperty("access_token").GetString()!;
            _accessToken = (token, DateTimeOffset.UtcNow.AddMinutes(50));
            return token;
        }
        finally
        {
            TokenGate.Release();
        }
    }
}

// ===================================================================== App Store

/// <summary>
/// App Store Server API: Get All Subscription Statuses for a transaction id. Replies come straight from Apple over TLS and are signed;
/// the signed transaction is decoded for its fields.
/// </summary>
internal sealed class AppStoreVerifier(IOptions<BillingOptions> options, IHttpClientFactory http) : IStoreVerifier
{
    public PaymentProvider Provider => PaymentProvider.AppStore;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.AppStoreBundleId) && !string.IsNullOrWhiteSpace(options.Value.AppStoreIssuerId)
                                && !string.IsNullOrWhiteSpace(options.Value.AppStoreKeyId) && !string.IsNullOrWhiteSpace(options.Value.AppStorePrivateKey);

    public async Task<StorePurchase?> VerifyAsync(string productId, string token, CancellationToken ct = default)
    {
        if (!token.All(char.IsAsciiDigit)) return null; // a transaction id
        var host = options.Value.AppStoreUseSandbox ? "api.storekit-sandbox.itunes.apple.com" : "api.storekit.itunes.apple.com";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/inApps/v1/subscriptions/{token}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await SignedTokenAsync(ct));
            using var response = await http.CreateClient("billing").SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest) return null;
            if (!response.IsSuccessStatusCode)
                throw new StoreUnavailableException($"The App Store answered {(int)response.StatusCode}. Please try again in a few minutes.");
            return Parse(await response.Content.ReadAsStringAsync(ct), productId, options.Value.AppStoreBundleId!);
        }
        catch (HttpRequestException ex)
        {
            throw new StoreUnavailableException("The App Store can't be reached right now. Please try again in a few minutes.", ex);
        }
    }

    /// <summary>Reads a StatusResponse; picks the latest transaction for <paramref name="productId"/>.</summary>
    internal static StorePurchase? Parse(string json, string productId, string bundleId)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("bundleId", out var b) && b.GetString() != bundleId) return null;
        StorePurchase? best = null;
        if (!doc.RootElement.TryGetProperty("data", out var groups)) return null;
        foreach (var group in groups.EnumerateArray())
        foreach (var last in group.GetProperty("lastTransactions").EnumerateArray())
        {
            using var tx = Jwt.Payload(last.GetProperty("signedTransactionInfo").GetString()!);
            var t = tx.RootElement;
            if (t.GetProperty("productId").GetString() != productId) continue;
            var autoRenew = false;
            if (last.TryGetProperty("signedRenewalInfo", out var ri) && ri.GetString() is { Length: > 0 } renewal)
            {
                using var r = Jwt.Payload(renewal);
                autoRenew = r.RootElement.TryGetProperty("autoRenewStatus", out var a) && a.GetInt32() == 1;
            }
            var status = last.GetProperty("status").GetInt32();
            var state = status switch
            {
                1 => autoRenew ? StorePurchaseState.Active : StorePurchaseState.Canceled,
                3 => StorePurchaseState.OnHold, // billing retry, no access
                4 => StorePurchaseState.GracePeriod,
                5 => StorePurchaseState.Revoked,
                _ => StorePurchaseState.Expired
            };
            var expires = t.TryGetProperty("expiresDate", out var e) ? Jwt.FromMillis(e) : DateTimeOffset.MinValue;
            var purchase = new StorePurchase(productId, t.GetProperty("originalTransactionId").GetString()!,
                t.TryGetProperty("transactionId", out var id) ? id.GetString() : null, state,
                t.TryGetProperty("originalPurchaseDate", out var op) ? Jwt.FromMillis(op) : DateTimeOffset.UtcNow, expires, autoRenew,
                t.TryGetProperty("offerType", out var ot) && ot.GetInt32() == 1,
                t.TryGetProperty("price", out var p) ? p.GetInt64() / 1000m : null,
                t.TryGetProperty("currency", out var c) ? c.GetString() : null);
            if (best is null || purchase.ExpiresAt > best.ExpiresAt) best = purchase;
        }
        return best;
    }

    /// <summary>ES256 token for the App Store Server API (valid 20 minutes).</summary>
    private async Task<string> SignedTokenAsync(CancellationToken ct)
    {
        var o = options.Value;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = Jwt.B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "ES256", kid = o.AppStoreKeyId, typ = "JWT" }));
        var claims = Jwt.B64(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = o.AppStoreIssuerId, iat = now, exp = now + 1200, aud = "appstoreconnect-v1", bid = o.AppStoreBundleId
        }));
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(await Jwt.ReadSecretAsync(o.AppStorePrivateKey!, ct));
        // .NET signs in IEEE P1363 (r||s) form, which is what JWS ES256 needs.
        var signature = Jwt.B64(ecdsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256));
        return $"{header}.{claims}.{signature}";
    }
}
