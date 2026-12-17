using LinguaPath.Admin.Infrastructure;
using LinguaPath.Application.Features.Billing;
using LinguaPath.Domain.Constants;
using LinguaPath.Shared.Contracts.Billing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LinguaPath.Admin.Controllers;

/// <summary>Price plans: features, daily limits, prices and store product ids. Trial length and the trial plan are in Settings (Billing).</summary>
[Authorize(Policy = Policies.SuperAdminOnly)]
public sealed class PlansController(IBillingAdminService billing) : AdminControllerBase
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        ViewBag.Stats = await billing.StatsAsync(ct);
        return View(await billing.PlansAsync(ct));
    }

    public async Task<IActionResult> Edit(int? id, CancellationToken ct)
    {
        if (id is null) return View(new PlanInput { Features = [PlanFeatures.Tutor], Rank = 30 });
        var p = await billing.PlanAsync(id.Value, ct);
        if (p is null) return NotFound();
        return View(new PlanInput
        {
            Id = p.Id, Code = p.Code, Name = p.Name, Description = p.Description, MonthlyPrice = p.MonthlyPrice, YearlyPrice = p.YearlyPrice,
            Currency = p.Currency, Features = p.FeatureList.ToList(), TutorMessagesPerDay = p.TutorMessagesPerDay, TranslationsPerDay = p.TranslationsPerDay,
            AiCallsPerDay = p.AiCallsPerDay, MonthlyProductId = p.MonthlyProductId, YearlyProductId = p.YearlyProductId, IsFree = p.IsFree,
            IsActive = p.IsActive, Rank = p.Rank
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(PlanInput input, CancellationToken ct)
    {
        input.Features ??= [];
        var result = await billing.SavePlanAsync(input, ct);
        if (result.IsFailure)
        {
            AddErrors(result.Error!);
            return View(input);
        }
        Success($"Plan \"{input.Name}\" saved. Store prices are set in Google Play Console and App Store Connect; keep them in step.");
        return RedirectToAction(nameof(Index));
    }
}

/// <summary>Learners' trials and subscriptions: search, grant a plan, extend or end a trial or grant.</summary>
[Authorize(Policy = Policies.SuperAdminOnly)]
public sealed class SubscriptionsController(IBillingAdminService billing) : AdminControllerBase
{
    private const int PageSize = 30;

    public async Task<IActionResult> Index(string? search, SubscriptionStatus? status, int page = 1, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        var (rows, total) = await billing.SubscriptionsAsync(search, status, page, PageSize, ct);
        ViewBag.Search = search;
        ViewBag.Status = status;
        ViewBag.Page = page;
        ViewBag.Pages = Math.Max(1, (int)Math.Ceiling(total / (double)PageSize));
        ViewBag.Total = total;
        ViewBag.Plans = (await billing.PlansAsync(ct)).Where(p => !p.IsFree).ToList();
        return View(rows);
    }

    [HttpPost]
    public async Task<IActionResult> Grant(string email, string planCode, int? days, string? notes, CancellationToken ct)
    {
        var result = await billing.GrantAsync(email, planCode, days, notes, ct);
        if (result.IsFailure) Failure(result.Error!.Message);
        else Success($"Gave {email} the {planCode} plan{(days is { } d ? $" for {d} days" : "")}.");
        return RedirectToAction(nameof(Index), new { search = email });
    }

    [HttpPost]
    public async Task<IActionResult> Extend(long id, int days, string? search, CancellationToken ct)
    {
        var result = await billing.ExtendAsync(id, days, ct);
        if (result.IsFailure) Failure(result.Error!.Message);
        else Success($"Extended by {days} days.");
        return RedirectToAction(nameof(Index), new { search });
    }

    [HttpPost]
    public async Task<IActionResult> End(long id, string? reason, string? search, CancellationToken ct)
    {
        var result = await billing.EndAsync(id, reason, ct);
        if (result.IsFailure) Failure(result.Error!.Message);
        else Success("Ended.");
        return RedirectToAction(nameof(Index), new { search });
    }

    public async Task<IActionResult> History(Guid userId, string? email, CancellationToken ct)
    {
        ViewBag.Email = email;
        return View(await billing.EventsAsync(userId, ct));
    }
}
