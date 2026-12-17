using LinguaPath.Application.Common;
using LinguaPath.Application.Common.Interfaces;
using LinguaPath.Domain.Constants;
using LinguaPath.Domain.Entities;
using LinguaPath.Shared.Contracts.Billing;
using Microsoft.EntityFrameworkCore;

namespace LinguaPath.Application.Features.Billing;

// ===================================================================== entitlements: what a learner may use

public interface IEntitlementService
{
    /// <summary>The learner's plan, features and limits. Starts the free trial on first use when that is switched on.</summary>
    Task<EntitlementsDto> GetAsync(Guid userId, CancellationToken ct = default);

    Task<bool> HasAsync(Guid userId, string feature, CancellationToken ct = default);

    /// <summary>The daily limit for the learner: <paramref name="globalCap"/> lowered by the plan's limit.</summary>
    Task<int> DailyLimitAsync(Guid userId, LimitKind kind, int globalCap, CancellationToken ct = default);
}

internal sealed class EntitlementService(IApplicationDbContext db, ISettingsService settings, TimeProvider clock) : IEntitlementService
{
    // One lookup per request is enough: services ask several times while handling one call.
    private readonly Dictionary<Guid, (EntitlementsDto Dto, SubscriptionPlan Plan)> _cache = [];

    public async Task<EntitlementsDto> GetAsync(Guid userId, CancellationToken ct = default) => (await LoadAsync(userId, ct)).Dto;

    public async Task<bool> HasAsync(Guid userId, string feature, CancellationToken ct = default) => (await GetAsync(userId, ct)).Has(feature);

    public async Task<int> DailyLimitAsync(Guid userId, LimitKind kind, int globalCap, CancellationToken ct = default)
    {
        var (dto, plan) = await LoadAsync(userId, ct);
        return dto.BillingEnabled ? BillingRules.EffectiveLimit(globalCap, BillingRules.PlanLimit(plan, kind)) : globalCap;
    }

    internal void Forget(Guid userId) => _cache.Remove(userId);

    private async Task<(EntitlementsDto Dto, SubscriptionPlan Plan)> LoadAsync(Guid userId, CancellationToken ct)
    {
        if (_cache.TryGetValue(userId, out var cached)) return cached;

        var enabled = await settings.GetBoolAsync(SettingKeys.BillingEnabled, true, ct);
        var trialDays = await settings.GetIntAsync(SettingKeys.BillingTrialDays, 14, ct);
        var graceDays = await settings.GetIntAsync(SettingKeys.BillingGraceDays, 3, ct);
        // Tracked: a new trial points at one of these plans, and EF must not take it for a new plan to insert.
        var plans = await db.SubscriptionPlans.ToListAsync(ct);
        var free = plans.Where(p => p.IsFree).OrderBy(p => p.Rank).FirstOrDefault() ?? FallbackFree;

        if (!enabled)
        {
            var all = new EntitlementsDto("all", "Everything (billing off)", SubscriptionStatus.Active, PaymentProvider.None, null, null, null, false,
                false, 0, BillingRules.Features(free, false), new PlanLimitsDto(null, null, null), false);
            return _cache[userId] = (all, new SubscriptionPlan { Code = "all" });
        }

        var subscriptions = await db.UserSubscriptions.Include(s => s.Plan).Where(s => s.UserId == userId).ToListAsync(ct);
        var trialUsed = subscriptions.Any(s => s.Provider == PaymentProvider.Trial);
        var trialPlan = await TrialPlanAsync(plans, ct);

        // A new learner gets the free trial automatically (setting Billing.AutoStartTrial).
        if (!trialUsed && trialPlan is not null && trialDays > 0 && await settings.GetBoolAsync(SettingKeys.BillingAutoStartTrial, true, ct)
            && !subscriptions.Any(s => s.Provider is PaymentProvider.GooglePlay or PaymentProvider.AppStore))
        {
            subscriptions.Add(BillingService.NewTrial(db, userId, trialPlan, trialDays, clock.GetUtcNow()));
            await db.SaveChangesAsync(ct);
            trialUsed = true;
        }

        var now = clock.GetUtcNow();
        var effective = BillingRules.Resolve(subscriptions, free, now, graceDays);
        var s = effective.Subscription;
        var dto = new EntitlementsDto(
            effective.Plan.Code, effective.Plan.Name, effective.Status, s?.Provider ?? PaymentProvider.None, s?.Period,
            s?.Provider == PaymentProvider.Trial ? s.TrialEndsAt : null,
            s?.Provider == PaymentProvider.Trial ? s.TrialEndsAt : s?.CurrentPeriodEnd,
            s?.AutoRenew ?? false,
            !trialUsed && trialPlan is not null && trialDays > 0, trialDays,
            BillingRules.Features(effective.Plan, true),
            new PlanLimitsDto(effective.Plan.TutorMessagesPerDay, effective.Plan.TranslationsPerDay, effective.Plan.AiCallsPerDay),
            true);
        return _cache[userId] = (dto, effective.Plan);
    }

    private async Task<SubscriptionPlan?> TrialPlanAsync(List<SubscriptionPlan> plans, CancellationToken ct)
    {
        var code = await settings.GetAsync(SettingKeys.BillingTrialPlan, ct);
        return plans.FirstOrDefault(p => p.IsActive && !p.IsFree && string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>When no free plan is set up: tutor and message translator with small limits.</summary>
    private static readonly SubscriptionPlan FallbackFree = new()
    {
        Code = "free", Name = "Free", IsFree = true, Features = $"{PlanFeatures.Tutor},{PlanFeatures.MessageTranslator},{PlanFeatures.FreeTalk}",
        TutorMessagesPerDay = 10, TranslationsPerDay = 20, AiCallsPerDay = 5
    };
}

// ===================================================================== learner billing: plans, trial, purchases

public interface IBillingService
{
    Task<IReadOnlyList<PlanDto>> PlansAsync(Guid userId, CancellationToken ct = default);
    Task<Result<EntitlementsDto>> StartTrialAsync(Guid userId, CancellationToken ct = default);
    /// <summary>Checks a store purchase with the store and gives the learner its plan.</summary>
    Task<Result<EntitlementsDto>> VerifyPurchaseAsync(Guid userId, VerifyPurchaseRequest request, CancellationToken ct = default);
    /// <summary>"Restore purchases": checks every purchase the device knows about; unknown ones are skipped.</summary>
    Task<Result<EntitlementsDto>> RestoreAsync(Guid userId, RestorePurchasesRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<BillingEventDto>> HistoryAsync(Guid userId, CancellationToken ct = default);
    /// <summary>Store notification (renewal, cancellation, refund): looks the purchase up again with the store.</summary>
    Task<bool> RefreshFromStoreAsync(PaymentProvider provider, string token, CancellationToken ct = default);
}

internal sealed class BillingService(
    IApplicationDbContext db,
    IEntitlementService entitlements,
    ISettingsService settings,
    IEnumerable<IStoreVerifier> verifiers,
    TimeProvider clock) : IBillingService
{
    public async Task<IReadOnlyList<PlanDto>> PlansAsync(Guid userId, CancellationToken ct = default)
    {
        var mine = await entitlements.GetAsync(userId, ct);
        var trialCode = await settings.GetAsync(SettingKeys.BillingTrialPlan, ct);
        var trialDays = await settings.GetIntAsync(SettingKeys.BillingTrialDays, 14, ct);
        var plans = await db.SubscriptionPlans.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.Rank).ToListAsync(ct);
        return plans.Select(p => ToDto(p, string.Equals(p.Code, trialCode, StringComparison.OrdinalIgnoreCase) ? trialDays : 0,
            string.Equals(p.Code, mine.PlanCode, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    public async Task<Result<EntitlementsDto>> StartTrialAsync(Guid userId, CancellationToken ct = default)
    {
        if (!await settings.GetBoolAsync(SettingKeys.BillingEnabled, true, ct)) return Error.Conflict("billing_off", "Everything is already unlocked.");
        if (await db.UserSubscriptions.AnyAsync(s => s.UserId == userId && s.Provider == PaymentProvider.Trial, ct))
            return Error.Conflict("trial_used", "You've already had your free trial.");
        var days = await settings.GetIntAsync(SettingKeys.BillingTrialDays, 14, ct);
        var code = await settings.GetAsync(SettingKeys.BillingTrialPlan, ct);
        var plan = await db.SubscriptionPlans.FirstOrDefaultAsync(p => p.Code == code && p.IsActive && !p.IsFree, ct);
        if (plan is null || days <= 0) return Error.Conflict("no_trial", "There's no free trial at the moment.");
        NewTrial(db, userId, plan, days, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        (entitlements as EntitlementService)?.Forget(userId);
        return await entitlements.GetAsync(userId, ct);
    }

    internal static UserSubscription NewTrial(IApplicationDbContext db, Guid userId, SubscriptionPlan plan, int days, DateTimeOffset now)
    {
        var trial = new UserSubscription
        {
            UserId = userId, PlanId = plan.Id, Plan = plan, Status = SubscriptionStatus.Trialing, Provider = PaymentProvider.Trial,
            StartedAt = now, TrialEndsAt = now.AddDays(days), CurrentPeriodEnd = now.AddDays(days), CreatedAt = now
        };
        db.UserSubscriptions.Add(trial);
        db.BillingEvents.Add(new BillingEvent
        {
            UserId = userId, Kind = "trial_started", Provider = PaymentProvider.Trial, PlanCode = plan.Code, Notes = $"{days} days", CreatedAt = now
        });
        return trial;
    }

    public async Task<Result<EntitlementsDto>> VerifyPurchaseAsync(Guid userId, VerifyPurchaseRequest request, CancellationToken ct = default)
    {
        var applied = await ApplyAsync(userId, request, ct);
        if (!applied.IsSuccess) return applied.Error!;
        (entitlements as EntitlementService)?.Forget(userId);
        return await entitlements.GetAsync(userId, ct);
    }

    public async Task<Result<EntitlementsDto>> RestoreAsync(Guid userId, RestorePurchasesRequest request, CancellationToken ct = default)
    {
        foreach (var purchase in (request.Purchases ?? []).Take(20))
        {
            var applied = await ApplyAsync(userId, purchase, ct);
            // A store outage is worth reporting; an old or unknown purchase is simply skipped.
            if (!applied.IsSuccess && applied.Error!.Code == "store_unavailable") return applied.Error;
        }
        (entitlements as EntitlementService)?.Forget(userId);
        return await entitlements.GetAsync(userId, ct);
    }

    public async Task<IReadOnlyList<BillingEventDto>> HistoryAsync(Guid userId, CancellationToken ct = default) =>
        await db.BillingEvents.AsNoTracking().Where(e => e.UserId == userId).OrderByDescending(e => e.Id).Take(100)
            .Select(e => new BillingEventDto(e.CreatedAt, e.Kind, e.PlanCode, e.Amount, e.Currency, e.Provider, e.Notes)).ToListAsync(ct);

    public async Task<bool> RefreshFromStoreAsync(PaymentProvider provider, string token, CancellationToken ct = default)
    {
        var subscription = await db.UserSubscriptions.Include(s => s.Plan)
            .FirstOrDefaultAsync(s => s.Provider == provider && s.PurchaseToken == token, ct);
        if (subscription is null || subscription.ProductId is null) return false;
        var result = await ApplyAsync(subscription.UserId, new VerifyPurchaseRequest(provider, subscription.ProductId, token), ct);
        return result.IsSuccess;
    }

    /// <summary>Verifies with the store and creates or updates the learner's subscription.</summary>
    private async Task<Result> ApplyAsync(Guid userId, VerifyPurchaseRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ProductId) || string.IsNullOrWhiteSpace(request.PurchaseToken) || request.PurchaseToken.Length > 1000)
            return Error.Validation("PurchaseToken", "The purchase details are missing.");
        var verifier = verifiers.FirstOrDefault(v => v.Provider == request.Provider && v.IsConfigured);
        if (verifier is null) return Error.Conflict("store_not_configured", "Purchases from this store can't be checked yet. Please try again later.");

        var plan = await db.SubscriptionPlans.FirstOrDefaultAsync(p => p.MonthlyProductId == request.ProductId || p.YearlyProductId == request.ProductId, ct);
        if (plan is null) return Error.Validation("ProductId", "This product isn't one of our plans.");

        StorePurchase? purchase;
        try
        {
            purchase = await verifier.VerifyAsync(request.ProductId, request.PurchaseToken.Trim(), ct);
        }
        catch (StoreUnavailableException ex)
        {
            return Error.Conflict("store_unavailable", ex.Message);
        }
        if (purchase is null || !string.Equals(purchase.ProductId, request.ProductId, StringComparison.Ordinal))
            return Error.Validation("PurchaseToken", "We couldn't confirm this purchase with the store.");

        var now = clock.GetUtcNow();
        // The same purchase can be checked again (renewals, restores); the subscription is found by its store reference.
        var reference = purchase.Reference;
        var subscription = await db.UserSubscriptions.FirstOrDefaultAsync(s => s.Provider == request.Provider
            && (s.PurchaseToken == reference || s.PurchaseToken == request.PurchaseToken), ct);
        if (subscription is not null && subscription.UserId != userId)
            return Error.Conflict("purchase_in_use", "This purchase belongs to another LinguaPath account. Sign in with that account to use it.");

        var status = BillingRules.FromStore(purchase, now);
        var period = BillingRules.PeriodFor(plan, purchase.ProductId);
        string kind;
        if (subscription is null)
        {
            subscription = new UserSubscription
            {
                UserId = userId, Provider = request.Provider, PurchaseToken = reference, StartedAt = purchase.StartedAt, CreatedAt = now
            };
            db.UserSubscriptions.Add(subscription);
            kind = status == SubscriptionStatus.Pending ? "pending" : "purchased";
        }
        else
        {
            kind = status switch
            {
                SubscriptionStatus.Expired when subscription.Status != SubscriptionStatus.Expired => purchase.State == StorePurchaseState.Revoked ? "refunded" : "expired",
                SubscriptionStatus.Canceled when subscription.Status != SubscriptionStatus.Canceled => "canceled",
                _ when subscription.CurrentPeriodEnd is { } end && purchase.ExpiresAt > end.AddMinutes(1) => "renewed",
                _ => ""
            };
            subscription.UpdatedAt = now;
        }

        subscription.PlanId = plan.Id;
        subscription.Plan = plan;
        subscription.ProductId = purchase.ProductId;
        subscription.Period = period;
        subscription.OrderId = purchase.OrderId;
        subscription.Status = status;
        subscription.CurrentPeriodEnd = purchase.ExpiresAt;
        subscription.AutoRenew = purchase.AutoRenew;
        subscription.LastVerifiedAt = now;
        if (status == SubscriptionStatus.Canceled) subscription.CanceledAt ??= now;

        if (kind.Length > 0)
            db.BillingEvents.Add(new BillingEvent
            {
                UserId = userId, Kind = kind, Provider = request.Provider, PlanCode = plan.Code,
                Amount = kind is "purchased" or "renewed" ? purchase.Price : null, Currency = purchase.Currency, Reference = purchase.OrderId,
                Notes = period?.ToString(), CreatedAt = now
            });
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    internal static PlanDto ToDto(SubscriptionPlan p, int trialDays, bool isCurrent) =>
        new(p.Code, p.Name, p.Description, p.MonthlyPrice, p.YearlyPrice, p.Currency, trialDays, p.FeatureList.Where(PlanFeatures.IsKnown).ToList(),
            new PlanLimitsDto(p.TutorMessagesPerDay, p.TranslationsPerDay, p.AiCallsPerDay), p.MonthlyProductId, p.YearlyProductId, p.IsFree, isCurrent);
}

// ===================================================================== admin: plans and subscriptions

public sealed class PlanInput
{
    public int? Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal MonthlyPrice { get; set; }
    public decimal YearlyPrice { get; set; }
    public string Currency { get; set; } = "USD";
    public List<string> Features { get; set; } = [];
    public int? TutorMessagesPerDay { get; set; }
    public int? TranslationsPerDay { get; set; }
    public int? AiCallsPerDay { get; set; }
    public string? MonthlyProductId { get; set; }
    public string? YearlyProductId { get; set; }
    public bool IsFree { get; set; }
    public bool IsActive { get; set; } = true;
    public int Rank { get; set; }
}

public sealed record SubscriptionRow(
    long Id, Guid UserId, string Email, string PlanCode, string PlanName, SubscriptionStatus Status, PaymentProvider Provider,
    BillingPeriod? Period, DateTimeOffset StartedAt, DateTimeOffset? EndsAt, bool AutoRenew, string? Notes);

public sealed record BillingStats(int Trialing, int Paying, int Granted, decimal MonthlyRevenueEstimate, string Currency, int TrialsStarted30Days,
    int Purchases30Days, int Cancellations30Days);

public interface IBillingAdminService
{
    Task<IReadOnlyList<SubscriptionPlan>> PlansAsync(CancellationToken ct = default);
    Task<SubscriptionPlan?> PlanAsync(int id, CancellationToken ct = default);
    Task<Result<int>> SavePlanAsync(PlanInput input, CancellationToken ct = default);
    Task<(IReadOnlyList<SubscriptionRow> Rows, int Total)> SubscriptionsAsync(string? search, SubscriptionStatus? status, int page, int pageSize,
        CancellationToken ct = default);
    Task<BillingStats> StatsAsync(CancellationToken ct = default);
    /// <summary>Gives a learner a plan without payment (support, partners, prizes). Days null = no end.</summary>
    Task<Result> GrantAsync(string email, string planCode, int? days, string? notes, CancellationToken ct = default);
    Task<Result> ExtendAsync(long subscriptionId, int days, CancellationToken ct = default);
    /// <summary>Ends a trial or grant now. Store subscriptions are cancelled and refunded in the store's console.</summary>
    Task<Result> EndAsync(long subscriptionId, string? reason, CancellationToken ct = default);
    Task<IReadOnlyList<BillingEvent>> EventsAsync(Guid userId, CancellationToken ct = default);
}

internal sealed class BillingAdminService(IApplicationDbContext db, ICurrentUser user, IAuditLogger audit, TimeProvider clock) : IBillingAdminService
{
    public async Task<IReadOnlyList<SubscriptionPlan>> PlansAsync(CancellationToken ct = default) =>
        await db.SubscriptionPlans.AsNoTracking().OrderBy(p => p.Rank).ThenBy(p => p.Id).ToListAsync(ct);

    public Task<SubscriptionPlan?> PlanAsync(int id, CancellationToken ct = default) =>
        db.SubscriptionPlans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);

    public async Task<Result<int>> SavePlanAsync(PlanInput input, CancellationToken ct = default)
    {
        var code = (input.Code ?? "").Trim().ToLowerInvariant();
        var errors = new Dictionary<string, string[]>();
        if (code.Length is 0 or > 40 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            errors["Code"] = ["Use 1-40 letters, digits, - or _."];
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 100) errors["Name"] = ["Give the plan a name (up to 100 characters)."];
        if (input.MonthlyPrice < 0 || input.YearlyPrice < 0 || input.MonthlyPrice > 10000 || input.YearlyPrice > 100000)
            errors["MonthlyPrice"] = ["Prices must be between 0 and 10,000 a month."];
        if (input.IsFree && (input.MonthlyPrice > 0 || input.YearlyPrice > 0)) errors["IsFree"] = ["The free plan can't have a price."];
        if (!input.IsFree && input.IsActive && string.IsNullOrWhiteSpace(input.MonthlyProductId) && string.IsNullOrWhiteSpace(input.YearlyProductId))
            errors["MonthlyProductId"] = ["A paid plan needs at least one store product id."];
        if ((input.Currency ?? "").Trim().Length != 3) errors["Currency"] = ["Use a 3-letter currency code, e.g. USD."];
        foreach (var (field, value) in new[] { ("TutorMessagesPerDay", input.TutorMessagesPerDay), ("TranslationsPerDay", input.TranslationsPerDay), ("AiCallsPerDay", input.AiCallsPerDay) })
            if (value is < 0 or > 100000) errors[field] = ["Use 0-100,000, or leave empty for no plan limit."];
        if (await db.SubscriptionPlans.AnyAsync(p => p.Code == code && p.Id != (input.Id ?? 0), ct)) errors["Code"] = ["Another plan has this code."];
        foreach (var (field, product) in new[] { ("MonthlyProductId", input.MonthlyProductId), ("YearlyProductId", input.YearlyProductId) })
        {
            var id = product?.Trim();
            if (string.IsNullOrEmpty(id)) continue;
            if (await db.SubscriptionPlans.AnyAsync(p => p.Id != (input.Id ?? 0) && (p.MonthlyProductId == id || p.YearlyProductId == id), ct))
                errors[field] = ["Another plan uses this product id."];
        }
        if (errors.Count > 0) return Error.Validation(errors);

        var now = clock.GetUtcNow();
        SubscriptionPlan plan;
        if (input.Id is { } existing)
        {
            plan = await db.SubscriptionPlans.FirstOrDefaultAsync(p => p.Id == existing, ct) ?? throw new KeyNotFoundException();
            plan.UpdatedAt = now;
        }
        else
        {
            plan = new SubscriptionPlan { CreatedAt = now };
            db.SubscriptionPlans.Add(plan);
        }
        var before = new { plan.Code, plan.MonthlyPrice, plan.YearlyPrice, plan.Features, plan.IsActive };
        plan.Code = code;
        plan.Name = input.Name.Trim();
        plan.Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        plan.MonthlyPrice = Math.Round(input.MonthlyPrice, 2);
        plan.YearlyPrice = Math.Round(input.YearlyPrice, 2);
        plan.Currency = input.Currency!.Trim().ToUpperInvariant();
        plan.Features = BillingRules.NormaliseFeatures(input.Features);
        plan.TutorMessagesPerDay = input.TutorMessagesPerDay;
        plan.TranslationsPerDay = input.TranslationsPerDay;
        plan.AiCallsPerDay = input.AiCallsPerDay;
        plan.MonthlyProductId = string.IsNullOrWhiteSpace(input.MonthlyProductId) ? null : input.MonthlyProductId.Trim();
        plan.YearlyProductId = string.IsNullOrWhiteSpace(input.YearlyProductId) ? null : input.YearlyProductId.Trim();
        plan.IsFree = input.IsFree;
        plan.IsActive = input.IsActive;
        plan.Rank = input.Rank;

        // Only one free plan.
        if (plan.IsFree)
            foreach (var other in await db.SubscriptionPlans.Where(p => p.IsFree && p.Id != plan.Id).ToListAsync(ct)) other.IsFree = false;

        await db.SaveChangesAsync(ct);
        await audit.LogAsync(input.Id is null ? "PlanCreated" : "PlanUpdated", nameof(SubscriptionPlan), plan.Id.ToString(), before,
            new { plan.Code, plan.MonthlyPrice, plan.YearlyPrice, plan.Features, plan.IsActive }, ct);
        return plan.Id;
    }

    public async Task<(IReadOnlyList<SubscriptionRow> Rows, int Total)> SubscriptionsAsync(string? search, SubscriptionStatus? status, int page,
        int pageSize, CancellationToken ct = default)
    {
        var query = from s in db.UserSubscriptions.AsNoTracking()
                    join u in db.Users.AsNoTracking() on s.UserId equals u.Id
                    select new { s, u.Email, s.Plan.Code, s.Plan.Name };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Email!.Contains(term) || x.s.OrderId == term);
        }
        if (status is { } st) query = query.Where(x => x.s.Status == st);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.s.Id).Skip(Math.Max(0, page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var now = clock.GetUtcNow();
        return (rows.Select(x => new SubscriptionRow(x.s.Id, x.s.UserId, x.Email ?? "", x.Code, x.Name, BillingRules.StatusAt(x.s, now, 0),
            x.s.Provider, x.s.Period, x.s.StartedAt, x.s.CurrentPeriodEnd, x.s.AutoRenew, x.s.Notes)).ToList(), total);
    }

    public async Task<BillingStats> StatsAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var since = now.AddDays(-30);
        var current = await db.UserSubscriptions.AsNoTracking().Include(s => s.Plan)
            .Where(s => s.Status != SubscriptionStatus.Expired && (s.CurrentPeriodEnd == null || s.CurrentPeriodEnd > now)).ToListAsync(ct);
        var paying = current.Where(s => s.Provider is PaymentProvider.GooglePlay or PaymentProvider.AppStore && s.Status != SubscriptionStatus.Pending).ToList();
        var revenue = paying.Sum(s => s.Period == BillingPeriod.Yearly ? s.Plan.YearlyPrice / 12 : s.Plan.MonthlyPrice);
        var events = await db.BillingEvents.AsNoTracking().Where(e => e.CreatedAt >= since).GroupBy(e => e.Kind)
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int Count(string kind) => events.FirstOrDefault(e => e.Key == kind)?.Count ?? 0;
        return new BillingStats(current.Count(s => s.Provider == PaymentProvider.Trial && s.TrialEndsAt > now), paying.Count,
            current.Count(s => s.Provider == PaymentProvider.Admin), Math.Round(revenue, 2), paying.FirstOrDefault()?.Plan.Currency ?? "USD",
            Count("trial_started"), Count("purchased"), Count("canceled"));
    }

    public async Task<Result> GrantAsync(string email, string planCode, int? days, string? notes, CancellationToken ct = default)
    {
        var learner = await db.Users.FirstOrDefaultAsync(u => u.Email == (email ?? "").Trim(), ct);
        if (learner is null) return Error.Validation("Email", "No account with this email.");
        var plan = await db.SubscriptionPlans.FirstOrDefaultAsync(p => p.Code == planCode && !p.IsFree, ct);
        if (plan is null) return Error.Validation("PlanCode", "Choose a paid plan.");
        if (days is < 1 or > 3650) return Error.Validation("Days", "Give 1-3650 days, or leave empty for no end.");
        var now = clock.GetUtcNow();
        var grant = new UserSubscription
        {
            UserId = learner.Id, PlanId = plan.Id, Status = SubscriptionStatus.Active, Provider = PaymentProvider.Admin, StartedAt = now,
            CurrentPeriodEnd = days is { } d ? now.AddDays(d) : null, Notes = Clip(notes), CreatedAt = now
        };
        db.UserSubscriptions.Add(grant);
        db.BillingEvents.Add(new BillingEvent
        {
            UserId = learner.Id, Kind = "granted", Provider = PaymentProvider.Admin, PlanCode = plan.Code,
            Notes = Clip($"{(days is { } n ? $"{n} days" : "no end")}. {notes}"), ActorEmail = user.Email, CreatedAt = now
        });
        await db.SaveChangesAsync(ct);
        await audit.LogAsync("SubscriptionGranted", nameof(UserSubscription), grant.Id.ToString(), null, new { learner.Email, plan.Code, days }, ct);
        return Result.Success();
    }

    public async Task<Result> ExtendAsync(long subscriptionId, int days, CancellationToken ct = default)
    {
        if (days is < 1 or > 3650) return Error.Validation("Days", "Give 1-3650 days.");
        var s = await db.UserSubscriptions.Include(x => x.Plan).FirstOrDefaultAsync(x => x.Id == subscriptionId, ct);
        if (s is null) return Error.NotFound("Subscription");
        if (s.Provider is PaymentProvider.GooglePlay or PaymentProvider.AppStore)
            return Error.Conflict("store_managed", "Store subscriptions are extended in the store (e.g. a deferral in Google Play). Grant extra time instead.");
        var now = clock.GetUtcNow();
        var from = (s.Provider == PaymentProvider.Trial ? s.TrialEndsAt : s.CurrentPeriodEnd) is { } end && end > now ? end : now;
        if (s.Provider == PaymentProvider.Trial) s.TrialEndsAt = from.AddDays(days);
        s.CurrentPeriodEnd = from.AddDays(days);
        s.Status = s.Provider == PaymentProvider.Trial ? SubscriptionStatus.Trialing : SubscriptionStatus.Active;
        s.UpdatedAt = now;
        db.BillingEvents.Add(new BillingEvent
        {
            UserId = s.UserId, SubscriptionId = s.Id, Kind = "extended", Provider = s.Provider, PlanCode = s.Plan.Code, Notes = $"+{days} days",
            ActorEmail = user.Email, CreatedAt = now
        });
        await db.SaveChangesAsync(ct);
        await audit.LogAsync("SubscriptionExtended", nameof(UserSubscription), s.Id.ToString(), null, new { days }, ct);
        return Result.Success();
    }

    public async Task<Result> EndAsync(long subscriptionId, string? reason, CancellationToken ct = default)
    {
        var s = await db.UserSubscriptions.Include(x => x.Plan).FirstOrDefaultAsync(x => x.Id == subscriptionId, ct);
        if (s is null) return Error.NotFound("Subscription");
        if (s.Provider is PaymentProvider.GooglePlay or PaymentProvider.AppStore)
            return Error.Conflict("store_managed", "Cancel or refund store subscriptions in Google Play Console / App Store Connect; the app updates when the store tells us.");
        var now = clock.GetUtcNow();
        s.Status = SubscriptionStatus.Expired;
        s.CurrentPeriodEnd = now;
        if (s.Provider == PaymentProvider.Trial) s.TrialEndsAt = now;
        s.CanceledAt = now;
        s.UpdatedAt = now;
        db.BillingEvents.Add(new BillingEvent
        {
            UserId = s.UserId, SubscriptionId = s.Id, Kind = "revoked", Provider = s.Provider, PlanCode = s.Plan.Code, Notes = Clip(reason),
            ActorEmail = user.Email, CreatedAt = now
        });
        await db.SaveChangesAsync(ct);
        await audit.LogAsync("SubscriptionEnded", nameof(UserSubscription), s.Id.ToString(), null, new { reason }, ct);
        return Result.Success();
    }

    public async Task<IReadOnlyList<BillingEvent>> EventsAsync(Guid userId, CancellationToken ct = default) =>
        await db.BillingEvents.AsNoTracking().Where(e => e.UserId == userId).OrderByDescending(e => e.Id).Take(200).ToListAsync(ct);

    private static string? Clip(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= 1000 ? s.Trim() : s.Trim()[..1000];
}
