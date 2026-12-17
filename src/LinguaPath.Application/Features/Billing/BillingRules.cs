using LinguaPath.Domain.Entities;
using LinguaPath.Shared.Contracts.Billing;

namespace LinguaPath.Application.Features.Billing;

/// <summary>The plan in force for a learner, and the subscription that gives it (null for the free plan).</summary>
public sealed record EffectivePlan(SubscriptionPlan Plan, UserSubscription? Subscription, SubscriptionStatus Status);

/// <summary>Which daily limit a feature counts against.</summary>
public enum LimitKind { TutorMessages, Translations, AiCalls }

/// <summary>
/// Billing rules, free of the database so they can be tested on their own.
/// Global settings (e.g. Translation.DailyLimitPerUser) are the fair-use cap for everyone; a plan's limit can only lower it.
/// </summary>
public static class BillingRules
{
    /// <summary>The status a subscription has at <paramref name="now"/>, from its dates.</summary>
    public static SubscriptionStatus StatusAt(UserSubscription s, DateTimeOffset now, int graceDays)
    {
        if (s.Status is SubscriptionStatus.Expired or SubscriptionStatus.Pending or SubscriptionStatus.None) return s.Status;
        if (s.Provider == PaymentProvider.Trial)
            return s.TrialEndsAt is { } trialEnd && trialEnd > now ? SubscriptionStatus.Trialing : SubscriptionStatus.Expired;
        if (s.CurrentPeriodEnd is not { } end) return s.Status; // open-ended admin grant
        if (end > now) return s.Status;
        // Paid time is over. A store renewal that failed keeps access for a few days while the store retries.
        var storeRenewal = s.Provider is PaymentProvider.GooglePlay or PaymentProvider.AppStore or PaymentProvider.Sandbox && s.AutoRenew;
        return storeRenewal && end.AddDays(Math.Max(0, graceDays)) > now ? SubscriptionStatus.GracePeriod : SubscriptionStatus.Expired;
    }

    public static bool InForce(SubscriptionStatus status) =>
        status is SubscriptionStatus.Trialing or SubscriptionStatus.Active or SubscriptionStatus.GracePeriod or SubscriptionStatus.Canceled;

    /// <summary>The best plan among the subscriptions in force (highest rank, then latest end); the free plan otherwise.</summary>
    public static EffectivePlan Resolve(IEnumerable<UserSubscription> subscriptions, SubscriptionPlan freePlan, DateTimeOffset now, int graceDays)
    {
        var best = subscriptions
            .Select(s => (Subscription: s, Status: StatusAt(s, now, graceDays)))
            // A plan withdrawn from sale still applies to people who already have it.
            .Where(x => InForce(x.Status) && x.Subscription.Plan is not null)
            .OrderByDescending(x => x.Subscription.Plan.Rank)
            .ThenByDescending(x => x.Subscription.CurrentPeriodEnd ?? x.Subscription.TrialEndsAt ?? DateTimeOffset.MaxValue)
            .FirstOrDefault();
        return best.Subscription is null
            ? new EffectivePlan(freePlan, null, SubscriptionStatus.None)
            : new EffectivePlan(best.Subscription.Plan, best.Subscription, best.Status);
    }

    /// <summary>The daily limit that applies: the global cap, lowered by the plan's own limit when it has one.</summary>
    public static int EffectiveLimit(int globalCap, int? planLimit) => planLimit is { } p ? Math.Max(0, Math.Min(globalCap, p)) : globalCap;

    public static int? PlanLimit(SubscriptionPlan plan, LimitKind kind) => kind switch
    {
        LimitKind.TutorMessages => plan.TutorMessagesPerDay,
        LimitKind.Translations => plan.TranslationsPerDay,
        _ => plan.AiCallsPerDay
    };

    public static DateTimeOffset AddPeriod(DateTimeOffset start, BillingPeriod period) =>
        period == BillingPeriod.Yearly ? start.AddYears(1) : start.AddMonths(1);

    /// <summary>Which billing period a store product id buys on a plan; null when the product isn't on the plan.</summary>
    public static BillingPeriod? PeriodFor(SubscriptionPlan plan, string productId) =>
        string.Equals(plan.MonthlyProductId, productId, StringComparison.Ordinal) ? BillingPeriod.Monthly
        : string.Equals(plan.YearlyProductId, productId, StringComparison.Ordinal) ? BillingPeriod.Yearly
        : null;

    /// <summary>Turns what the store says into our status.</summary>
    public static SubscriptionStatus FromStore(StorePurchase p, DateTimeOffset now) => p.State switch
    {
        StorePurchaseState.Pending => SubscriptionStatus.Pending,
        StorePurchaseState.Revoked or StorePurchaseState.Expired or StorePurchaseState.OnHold or StorePurchaseState.Paused => SubscriptionStatus.Expired,
        StorePurchaseState.GracePeriod => SubscriptionStatus.GracePeriod,
        _ when p.ExpiresAt <= now => SubscriptionStatus.Expired,
        StorePurchaseState.Canceled => SubscriptionStatus.Canceled,
        _ => SubscriptionStatus.Active
    };

    /// <summary>Plan features, all of them when billing is off.</summary>
    public static IReadOnlyList<string> Features(SubscriptionPlan plan, bool billingEnabled) =>
        billingEnabled ? plan.FeatureList.Where(PlanFeatures.IsKnown).ToList() : PlanFeatures.All.Select(f => f.Key).ToList();

    /// <summary>Cleans a comma-separated feature list: known keys only, no duplicates, stable order.</summary>
    public static string NormaliseFeatures(IEnumerable<string>? keys) =>
        string.Join(',', PlanFeatures.All.Select(f => f.Key).Where(k => (keys ?? []).Contains(k, StringComparer.OrdinalIgnoreCase)));
}

// ===================================================================== store verification (Google Play, App Store)

public enum StorePurchaseState { Active, GracePeriod, OnHold, Paused, Canceled, Expired, Pending, Revoked }

/// <summary>A subscription as the store reports it.</summary>
/// <param name="Reference">What identifies the subscription from now on (Google: the purchase token; Apple: the original transaction id).</param>
public sealed record StorePurchase(
    string ProductId,
    string Reference,
    string? OrderId,
    StorePurchaseState State,
    DateTimeOffset StartedAt,
    DateTimeOffset ExpiresAt,
    bool AutoRenew,
    bool IsIntroOffer,
    decimal? Price,
    string? Currency);

/// <summary>Checks a purchase with the store's server API, so a purchase can't be faked by the app.</summary>
public interface IStoreVerifier
{
    PaymentProvider Provider { get; }
    bool IsConfigured { get; }

    /// <summary>Null when the store doesn't know the purchase. Throws <see cref="StoreUnavailableException"/> when the store can't be reached.</summary>
    Task<StorePurchase?> VerifyAsync(string productId, string token, CancellationToken ct = default);
}

public sealed class StoreUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Feature checks for other services.</summary>
public static class Entitlements
{
    public const string PlanRequiredCode = "plan_required";

    /// <summary>A "not on your plan" error when the learner's plan lacks <paramref name="feature"/>; null when they may use it.</summary>
    public static async Task<Common.Error?> LockedAsync(IEntitlementService entitlements, Guid userId, string feature, CancellationToken ct)
    {
        if (await entitlements.HasAsync(userId, feature, ct)) return null;
        var name = PlanFeatures.All.FirstOrDefault(f => f.Key == feature).Name ?? feature;
        return Common.Error.Forbidden(PlanRequiredCode, $"{name} is part of a paid plan. Start your free trial or upgrade to use it.");
    }
}
