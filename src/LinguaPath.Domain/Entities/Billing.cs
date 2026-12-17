using LinguaPath.Shared.Contracts.Billing;
using LinguaPath.Shared.Contracts.Tutor;

namespace LinguaPath.Domain.Entities;

/// <summary>A price plan: which features it unlocks, its daily limits, prices and store product ids. Managed in the admin panel.</summary>
public class SubscriptionPlan
{
    public int Id { get; set; }
    /// <summary>Stable key, e.g. "free", "plus", "premium".</summary>
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal MonthlyPrice { get; set; }
    public decimal YearlyPrice { get; set; }
    public string Currency { get; set; } = "USD";
    /// <summary>Comma-separated feature keys (<see cref="PlanFeatures"/>).</summary>
    public string Features { get; set; } = string.Empty;
    public int? TutorMessagesPerDay { get; set; }
    public int? TranslationsPerDay { get; set; }
    public int? AiCallsPerDay { get; set; }
    /// <summary>Google Play / App Store subscription product ids (the same ids are used in both stores).</summary>
    public string? MonthlyProductId { get; set; }
    public string? YearlyProductId { get; set; }
    /// <summary>The plan everyone has without paying. Exactly one plan should be free.</summary>
    public bool IsFree { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Higher ranks win when a learner has more than one plan (e.g. a trial and a purchase).</summary>
    public int Rank { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }

    public IReadOnlyList<string> FeatureList =>
        Features.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
}

/// <summary>A learner's trial, purchase or admin grant of a plan for a period.</summary>
public class UserSubscription
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public int PlanId { get; set; }
    public SubscriptionPlan Plan { get; set; } = null!;
    public SubscriptionStatus Status { get; set; }
    public PaymentProvider Provider { get; set; }
    public BillingPeriod? Period { get; set; }
    public string? ProductId { get; set; }
    /// <summary>Google Play purchase token, or the App Store original transaction id.</summary>
    public string? PurchaseToken { get; set; }
    public string? OrderId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? TrialEndsAt { get; set; }
    /// <summary>End of the paid (or granted) time; null for a grant without end.</summary>
    public DateTimeOffset? CurrentPeriodEnd { get; set; }
    public bool AutoRenew { get; set; }
    public DateTimeOffset? CanceledAt { get; set; }
    public DateTimeOffset? LastVerifiedAt { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

/// <summary>Billing history: trials, purchases, renewals, cancellations, refunds and admin changes.</summary>
public class BillingEvent
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public long? SubscriptionId { get; set; }
    /// <summary>trial_started, purchased, renewed, canceled, expired, refunded, granted, extended, revoked…</summary>
    public string Kind { get; set; } = string.Empty;
    public PaymentProvider Provider { get; set; }
    public string? PlanCode { get; set; }
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    public string? ActorEmail { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>The learner's AI tutor: name, look, personality and how strictly it corrects.</summary>
public class TutorProfile
{
    public Guid UserId { get; set; }
    public string Name { get; set; } = "Mia";
    public TutorGender Gender { get; set; } = TutorGender.Female;
    public string SkinTone { get; set; } = "light";
    public string FaceShape { get; set; } = "oval";
    public string EyeColor { get; set; } = "brown";
    public string HairStyle { get; set; } = "long";
    public string HairColor { get; set; } = "brown";
    public string Outfit { get; set; } = "sweater";
    public string OutfitColor { get; set; } = "teal";
    public string Accessory { get; set; } = "none";
    public string Background { get; set; } = "sky";
    public TutorPersonality Personality { get; set; } = TutorPersonality.Friendly;
    public TutorCorrection Correction { get; set; } = TutorCorrection.Balanced;
    public double SpeechRate { get; set; } = 1.0;
    public bool AutoSpeak { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; }
}
