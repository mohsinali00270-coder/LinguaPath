using LinguaPath.Mobile.Core.Api;
using LinguaPath.Shared.Contracts.Billing;
using LinguaPath.Shared.Contracts.Tutor;

namespace LinguaPath.Mobile.Core.Services;

// ===================================================================== store purchases (Google Play / App Store)

/// <summary>A subscription product as the store sells it, with the price in the learner's currency.</summary>
public sealed record StoreProduct(string ProductId, string Price, string? IntroOffer);

/// <summary>A purchase the store made, to send to the server for checking.</summary>
/// <param name="Token">Google Play: the purchase token. App Store: the original transaction id.</param>
public sealed record StoreReceipt(PaymentProvider Provider, string ProductId, string Token, string? TransactionId = null);

/// <summary>The device's app store. The MAUI app implements it with Plugin.InAppBilling.</summary>
public interface IStorePurchases
{
    /// <summary>False on platforms without a store (Windows, simulators without a store account).</summary>
    bool IsSupported { get; }
    PaymentProvider Provider { get; }

    Task<IReadOnlyList<StoreProduct>> ProductsAsync(IEnumerable<string> productIds, CancellationToken ct = default);

    /// <summary>Shows the store's purchase sheet. Null when the learner cancelled.</summary>
    Task<StoreReceipt?> PurchaseAsync(string productId, CancellationToken ct = default);

    /// <summary>Subscriptions this store account owns, for "Restore purchases".</summary>
    Task<IReadOnlyList<StoreReceipt>> OwnedAsync(CancellationToken ct = default);

    /// <summary>Tells the store the purchase was delivered (Google Play refunds unacknowledged purchases after 3 days).</summary>
    Task FinishAsync(StoreReceipt receipt, CancellationToken ct = default);

    /// <summary>The store's page where the learner changes or cancels subscriptions.</summary>
    string ManageSubscriptionsUrl { get; }
}

/// <summary>A store problem the learner should see (store unavailable, payment refused…), not a bug.</summary>
public sealed class StorePurchaseException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Used where there is no store; the plans screen says purchases aren't available.</summary>
public sealed class NoStorePurchases : IStorePurchases
{
    public bool IsSupported => false;
    public PaymentProvider Provider => PaymentProvider.None;
    public Task<IReadOnlyList<StoreProduct>> ProductsAsync(IEnumerable<string> productIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<StoreProduct>>([]);
    public Task<StoreReceipt?> PurchaseAsync(string productId, CancellationToken ct = default) => Task.FromResult<StoreReceipt?>(null);
    public Task<IReadOnlyList<StoreReceipt>> OwnedAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StoreReceipt>>([]);
    public Task FinishAsync(StoreReceipt receipt, CancellationToken ct = default) => Task.CompletedTask;
    public string ManageSubscriptionsUrl => "";
}

// ===================================================================== what the learner's plan allows

/// <summary>The learner's plan and features, cached for a few minutes so screens can show locks without a round trip each time.</summary>
public sealed class EntitlementsCache(IBillingApi api, IAuthSession session)
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);
    private DateTimeOffset _loadedAt;
    private Guid? _userId;

    public EntitlementsDto? Current { get; private set; }

    /// <summary>Raised when the plan changes (purchase, restore, trial), so open screens can unlock.</summary>
    public event EventHandler? Changed;

    public async Task<EntitlementsDto?> GetAsync(bool refresh = false, CancellationToken ct = default)
    {
        // Another account signed in: forget the previous learner's plan.
        if (session.User?.Id != _userId) Clear();
        if (!refresh && Current is not null && DateTimeOffset.UtcNow - _loadedAt < MaxAge) return Current;
        try
        {
            Set((await api.MeAsync(ct)).Data);
        }
        catch (Exception) when (Current is not null)
        {
            // Offline: keep the last known plan.
        }
        return Current;
    }

    public bool Has(string feature) => Current?.Has(feature) ?? true;

    public void Set(EntitlementsDto? value)
    {
        if (value is null) return;
        var changed = Current is null || Current.PlanCode != value.PlanCode || Current.Status != value.Status;
        Current = value;
        _loadedAt = DateTimeOffset.UtcNow;
        _userId = session.User?.Id;
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        Current = null;
        _loadedAt = default;
    }
}

// ===================================================================== how the avatar is drawn

/// <summary>Everything the avatar drawing needs, worked out from the tutor's look (colours as hex). Kept free of MAUI so it can be tested.</summary>
public sealed record TutorLook(
    TutorGender Gender,
    string Skin,
    string SkinShade,
    string FaceShape,
    string Eyes,
    string HairStyle,
    string Hair,
    string Outfit,
    string OutfitColor,
    string OutfitShade,
    string Accessory,
    string Background,
    bool DarkBackground)
{
    public static TutorLook From(TutorAppearanceDto a)
    {
        static string Color(IReadOnlyList<TutorOptionDto> list, string id, string fallback) => TutorLooks.Find(list, id)?.Color ?? fallback;
        static string Id(IReadOnlyList<TutorOptionDto> list, string id) => TutorLooks.Find(list, id)?.Id ?? list[0].Id;
        var skin = Color(TutorLooks.SkinTones, a.SkinTone, "#F1C7A6");
        var outfit = Color(TutorLooks.OutfitColors, a.OutfitColor, "#1C8C86");
        var background = Color(TutorLooks.Backgrounds, a.Background, "#DCEBFF");
        return new TutorLook(a.Gender, skin, Shade(skin, 0.82), Id(TutorLooks.FaceShapes, a.FaceShape), Color(TutorLooks.EyeColors, a.EyeColor, "#5B3A1E"),
            Id(TutorLooks.HairStyles, a.HairStyle), Color(TutorLooks.HairColors, a.HairColor, "#3B2416"), Id(TutorLooks.Outfits, a.Outfit), outfit,
            Shade(outfit, 0.75), Id(TutorLooks.Accessories, a.Accessory), background, Brightness(background) < 0.5);
    }

    /// <summary>Darker version of a colour, e.g. for shadows and collars.</summary>
    public static string Shade(string hex, double factor)
    {
        var (r, g, b) = Rgb(hex);
        static int C(double v) => (int)Math.Clamp(Math.Round(v), 0, 255);
        return $"#{C(r * factor):X2}{C(g * factor):X2}{C(b * factor):X2}";
    }

    public static double Brightness(string hex)
    {
        var (r, g, b) = Rgb(hex);
        return (0.299 * r + 0.587 * g + 0.114 * b) / 255;
    }

    private static (int R, int G, int B) Rgb(string hex)
    {
        var h = hex.TrimStart('#');
        if (h.Length != 6) return (128, 128, 128);
        return (Convert.ToInt32(h[..2], 16), Convert.ToInt32(h[2..4], 16), Convert.ToInt32(h[4..], 16));
    }

    /// <summary>Voice pitch for read-aloud: lower for a male tutor, higher for a female one.</summary>
    public static float PitchFor(TutorGender gender) => gender switch
    {
        TutorGender.Male => 0.8f,
        TutorGender.Female => 1.15f,
        _ => 1f
    };
}

/// <summary>What the avatar is doing right now: drives the mouth, eyes and brows.</summary>
public sealed record TutorFaceState(TutorMood Mood, bool Speaking, double MouthOpen, bool Blinking, bool Listening);
