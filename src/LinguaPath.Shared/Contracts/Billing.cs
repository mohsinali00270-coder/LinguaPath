namespace LinguaPath.Shared.Contracts.Billing;

// ------------------------------------------------------------------ plans, free trial and subscriptions

public enum SubscriptionStatus
{
    None = 0,
    /// <summary>Free trial running.</summary>
    Trialing = 1,
    Active = 2,
    /// <summary>A renewal payment failed; the store is retrying and access continues for a few days.</summary>
    GracePeriod = 3,
    /// <summary>Won't renew, but paid time remains.</summary>
    Canceled = 4,
    Expired = 5,
    /// <summary>Payment pending (e.g. cash payment in some countries): not active yet.</summary>
    Pending = 6
}

public enum BillingPeriod { Monthly = 1, Yearly = 2 }

public enum PaymentProvider { None = 0, Trial = 1, GooglePlay = 2, AppStore = 3, Admin = 4, Sandbox = 5 }

/// <summary>Feature keys a plan can include. Admins pick them per plan.</summary>
public static class PlanFeatures
{
    public const string Tutor = "tutor";
    public const string TutorVoice = "tutor_voice";
    public const string TutorPremiumLooks = "tutor_premium_looks";
    public const string ConversationTranslator = "conversation_translator";
    public const string MessageTranslator = "message_translator";
    public const string AiWritingCheck = "ai_writing_check";
    public const string FreeTalk = "free_talk";
    public const string OfflineLectures = "offline_lectures";

    public static readonly IReadOnlyList<(string Key, string Name, string Description)> All =
    [
        (Tutor, "AI tutor", "Chat with your own AI tutor: corrections, better phrases, grammar tips."),
        (TutorVoice, "Talk to the tutor", "Speak to the tutor and hear its replies."),
        (TutorPremiumLooks, "Premium tutor looks", "Extra outfits, hairstyles, colours and backgrounds for the tutor."),
        (ConversationTranslator, "Conversation translator", "Two-way voice translation, hands-free and face to face."),
        (MessageTranslator, "Message translator", "Translate WhatsApp, SMS and email messages and your replies."),
        (AiWritingCheck, "AI writing check", "Instant feedback on your writing practice."),
        (FreeTalk, "Free talk", "Text conversation practice with corrections."),
        (OfflineLectures, "Offline lectures", "Download lectures to study without internet.")
    ];

    public static bool IsKnown(string key) => All.Any(f => f.Key == key);
}

/// <summary>Daily limits on a plan; null means the plan sets no limit (the app-wide fair-use limit still applies).</summary>
public record PlanLimitsDto(int? TutorMessagesPerDay, int? TranslationsPerDay, int? AiCallsPerDay);

public record PlanDto(
    string Code,
    string Name,
    string? Description,
    decimal MonthlyPrice,
    decimal YearlyPrice,
    string Currency,
    int TrialDays,
    IReadOnlyList<string> Features,
    PlanLimitsDto Limits,
    string? MonthlyProductId,
    string? YearlyProductId,
    bool IsFree,
    bool IsCurrent);

/// <summary>What the learner can use right now, and why.</summary>
/// <param name="TrialAvailable">The learner has never had a free trial and one is offered.</param>
/// <param name="BillingEnabled">False: billing is switched off and everything is unlocked.</param>
public record EntitlementsDto(
    string PlanCode,
    string PlanName,
    SubscriptionStatus Status,
    PaymentProvider Provider,
    BillingPeriod? Period,
    DateTimeOffset? TrialEndsAt,
    DateTimeOffset? RenewsOrEndsAt,
    bool AutoRenew,
    bool TrialAvailable,
    int TrialDays,
    IReadOnlyList<string> Features,
    PlanLimitsDto Limits,
    bool BillingEnabled)
{
    public bool Has(string feature) => !BillingEnabled || Features.Contains(feature);
    public bool IsTrial => Status == SubscriptionStatus.Trialing;
}

/// <summary>A store purchase for the server to check with Google Play or the App Store.</summary>
/// <param name="PurchaseToken">Google Play: the purchase token. App Store: the transaction id.</param>
public record VerifyPurchaseRequest(PaymentProvider Provider, string ProductId, string PurchaseToken);

public record RestorePurchasesRequest(List<VerifyPurchaseRequest> Purchases);

public record StartTrialRequest(string? PlanCode);

public record BillingEventDto(DateTimeOffset At, string Kind, string? PlanCode, decimal? Amount, string? Currency, PaymentProvider Provider, string? Notes);
