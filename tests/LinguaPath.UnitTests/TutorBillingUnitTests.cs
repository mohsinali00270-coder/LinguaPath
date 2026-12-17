using System.Text.Json;
using LinguaPath.Application.Features.Ai;
using LinguaPath.Application.Features.Billing;
using LinguaPath.Application.Features.Tutor;
using LinguaPath.Domain.Entities;
using LinguaPath.Infrastructure.Billing;
using LinguaPath.Shared.Contracts.Billing;
using LinguaPath.Shared.Contracts.Tutor;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LinguaPath.UnitTests;

public sealed class BillingRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly SubscriptionPlan Free = new() { Id = 1, Code = "free", IsFree = true, Rank = 0, Features = "tutor", TutorMessagesPerDay = 10 };
    private static readonly SubscriptionPlan Plus = new() { Id = 2, Code = "plus", Rank = 10, Features = "tutor,tutor_voice,unknown_feature", MonthlyProductId = "p.m", YearlyProductId = "p.y" };
    private static readonly SubscriptionPlan Premium = new() { Id = 3, Code = "premium", Rank = 20, Features = "tutor,tutor_voice,tutor_premium_looks" };

    private static UserSubscription Sub(SubscriptionPlan plan, PaymentProvider provider, DateTimeOffset? end, SubscriptionStatus status = SubscriptionStatus.Active,
        bool autoRenew = true) => new()
    {
        Plan = plan, PlanId = plan.Id, Provider = provider, Status = provider == PaymentProvider.Trial ? SubscriptionStatus.Trialing : status,
        TrialEndsAt = provider == PaymentProvider.Trial ? end : null, CurrentPeriodEnd = end, AutoRenew = autoRenew
    };

    [Fact]
    public void Trial_runs_until_its_end()
    {
        Assert.Equal(SubscriptionStatus.Trialing, BillingRules.StatusAt(Sub(Premium, PaymentProvider.Trial, Now.AddDays(1)), Now, 3));
        Assert.Equal(SubscriptionStatus.Expired, BillingRules.StatusAt(Sub(Premium, PaymentProvider.Trial, Now.AddSeconds(-1)), Now, 3));
    }

    [Fact]
    public void Store_renewal_failure_gets_grace_days_but_grants_do_not()
    {
        var lapsed = Sub(Plus, PaymentProvider.GooglePlay, Now.AddDays(-1));
        Assert.Equal(SubscriptionStatus.GracePeriod, BillingRules.StatusAt(lapsed, Now, 3));
        Assert.Equal(SubscriptionStatus.Expired, BillingRules.StatusAt(lapsed, Now, 0));
        Assert.Equal(SubscriptionStatus.Expired, BillingRules.StatusAt(Sub(Plus, PaymentProvider.GooglePlay, Now.AddDays(-1), autoRenew: false), Now, 3));
        Assert.Equal(SubscriptionStatus.Expired, BillingRules.StatusAt(Sub(Plus, PaymentProvider.Admin, Now.AddDays(-1)), Now, 3));
        Assert.Equal(SubscriptionStatus.Active, BillingRules.StatusAt(Sub(Plus, PaymentProvider.Admin, null), Now, 3));
        Assert.Equal(SubscriptionStatus.Canceled,
            BillingRules.StatusAt(Sub(Plus, PaymentProvider.AppStore, Now.AddDays(5), SubscriptionStatus.Canceled, false), Now, 3));
    }

    [Fact]
    public void Highest_ranked_plan_in_force_wins_otherwise_free()
    {
        var subs = new[]
        {
            Sub(Plus, PaymentProvider.GooglePlay, Now.AddDays(20)),
            Sub(Premium, PaymentProvider.Trial, Now.AddDays(3)),
            Sub(Premium, PaymentProvider.Admin, Now.AddDays(-3))
        };
        var effective = BillingRules.Resolve(subs, Free, Now, 3);
        Assert.Equal("premium", effective.Plan.Code);
        Assert.Equal(SubscriptionStatus.Trialing, effective.Status);

        var later = BillingRules.Resolve(subs, Free, Now.AddDays(4), 3);
        Assert.Equal("plus", later.Plan.Code);

        var none = BillingRules.Resolve(subs, Free, Now.AddDays(40), 3);
        Assert.Same(Free, none.Plan);
        Assert.Null(none.Subscription);
    }

    [Theory]
    [InlineData(100, null, 100)]
    [InlineData(100, 10, 10)]
    [InlineData(5, 10, 5)]
    [InlineData(100, -4, 0)]
    public void Plan_limits_only_lower_the_global_cap(int global, int? plan, int expected) =>
        Assert.Equal(expected, BillingRules.EffectiveLimit(global, plan));

    [Fact]
    public void Features_ignore_unknown_keys_and_all_unlock_when_billing_is_off()
    {
        Assert.Equal(["tutor", "tutor_voice"], BillingRules.Features(Plus, true));
        Assert.Equal(PlanFeatures.All.Count, BillingRules.Features(Free, false).Count);
        Assert.Equal("tutor,tutor_voice,ai_writing_check", BillingRules.NormaliseFeatures(["AI_WRITING_CHECK", "tutor_voice", "tutor", "nope", "tutor"]));
    }

    [Fact]
    public void Product_ids_map_to_periods()
    {
        Assert.Equal(BillingPeriod.Monthly, BillingRules.PeriodFor(Plus, "p.m"));
        Assert.Equal(BillingPeriod.Yearly, BillingRules.PeriodFor(Plus, "p.y"));
        Assert.Null(BillingRules.PeriodFor(Plus, "other"));
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero), BillingRules.AddPeriod(Now, BillingPeriod.Monthly));
    }

    [Theory]
    [InlineData(StorePurchaseState.Active, 5, SubscriptionStatus.Active)]
    [InlineData(StorePurchaseState.Canceled, 5, SubscriptionStatus.Canceled)]
    [InlineData(StorePurchaseState.Canceled, -1, SubscriptionStatus.Expired)]
    [InlineData(StorePurchaseState.Active, -1, SubscriptionStatus.Expired)]
    [InlineData(StorePurchaseState.GracePeriod, -1, SubscriptionStatus.GracePeriod)]
    [InlineData(StorePurchaseState.Revoked, 5, SubscriptionStatus.Expired)]
    [InlineData(StorePurchaseState.OnHold, 5, SubscriptionStatus.Expired)]
    [InlineData(StorePurchaseState.Pending, 5, SubscriptionStatus.Pending)]
    public void Store_states_map_to_our_status(StorePurchaseState state, int daysLeft, SubscriptionStatus expected) =>
        Assert.Equal(expected, BillingRules.FromStore(new StorePurchase("p", "r", null, state, Now, Now.AddDays(daysLeft), true, false, null, null), Now));
}

public sealed class StoreParserTests
{
    [Fact]
    public void Google_play_subscription_v2_is_read()
    {
        const string json = """
            {"subscriptionState":"SUBSCRIPTION_STATE_ACTIVE","startTime":"2026-05-01T10:00:00Z","latestOrderId":"GPA.1234",
             "acknowledgementState":"ACKNOWLEDGEMENT_STATE_PENDING",
             "lineItems":[{"productId":"linguapath.plus.monthly","expiryTime":"2026-06-01T10:00:00.5Z","autoRenewingPlan":{"autoRenewEnabled":true}}]}
            """;
        var verifier = new GooglePlayStoreVerifier(Options.Create(new BillingOptions()), null!, NullLogger<GooglePlayStoreVerifier>.Instance);
        var p = verifier.Parse(json, "linguapath.plus.monthly", "tok")!;
        Assert.Equal(StorePurchaseState.Active, p.State);
        Assert.Equal("GPA.1234", p.OrderId);
        Assert.True(p.AutoRenew);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 10, 0, 0, 500, TimeSpan.Zero), p.ExpiresAt);
        Assert.Equal("tok", p.Reference);
        Assert.Null(verifier.Parse(json, "another.product", "tok"));
        Assert.Equal(StorePurchaseState.OnHold,
            verifier.Parse(json.Replace("SUBSCRIPTION_STATE_ACTIVE", "SUBSCRIPTION_STATE_ON_HOLD"), "linguapath.plus.monthly", "tok")!.State);
    }

    private static string Jws(object payload) =>
        "eyJhbGciOiJFUzI1NiJ9." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".sig";

    [Fact]
    public void App_store_status_response_is_read()
    {
        var expires = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
        var body = JsonSerializer.Serialize(new
        {
            bundleId = "com.linguapath.app",
            data = new[]
            {
                new
                {
                    subscriptionGroupIdentifier = "1",
                    lastTransactions = new[]
                    {
                        new
                        {
                            status = 1,
                            originalTransactionId = "1000",
                            signedTransactionInfo = Jws(new
                            {
                                productId = "linguapath.premium.yearly", originalTransactionId = "1000", transactionId = "1005",
                                originalPurchaseDate = expires.AddYears(-1).ToUnixTimeMilliseconds(), expiresDate = expires.ToUnixTimeMilliseconds(),
                                price = 79990, currency = "USD", offerType = 1
                            }),
                            signedRenewalInfo = Jws(new { autoRenewStatus = 0 })
                        }
                    }
                }
            }
        });
        var p = AppStoreVerifier.Parse(body, "linguapath.premium.yearly", "com.linguapath.app")!;
        Assert.Equal("1000", p.Reference);
        Assert.Equal(StorePurchaseState.Canceled, p.State); // active but won't renew
        Assert.Equal(expires, p.ExpiresAt);
        Assert.Equal(79.99m, p.Price);
        Assert.True(p.IsIntroOffer);
        Assert.Null(AppStoreVerifier.Parse(body, "linguapath.premium.yearly", "com.someone.else"));
        Assert.Null(AppStoreVerifier.Parse(body, "linguapath.plus.monthly", "com.linguapath.app"));
    }

    [Fact]
    public async Task Sandbox_tokens_choose_the_state_and_are_off_by_default()
    {
        var on = new SandboxStoreVerifier(Options.Create(new BillingOptions { AllowSandbox = true }), TimeProvider.System);
        Assert.False(new SandboxStoreVerifier(Options.Create(new BillingOptions()), TimeProvider.System).IsConfigured);
        Assert.Equal(StorePurchaseState.Active, (await on.VerifyAsync("x.yearly", "sandbox:1"))!.State);
        Assert.True((await on.VerifyAsync("x.yearly", "sandbox:1"))!.ExpiresAt > DateTimeOffset.UtcNow.AddMonths(11));
        Assert.Equal(StorePurchaseState.Canceled, (await on.VerifyAsync("x", "sandbox-canceled:1"))!.State);
        Assert.Null(await on.VerifyAsync("x", "real-token"));
    }
}

public sealed class TutorRulesTests
{
    private static SaveTutorProfileRequest Valid => new("Mia", TutorLooks.Default(), TutorPersonality.Friendly, TutorCorrection.Balanced, 1.0, true);

    [Fact]
    public void Valid_profile_has_no_errors_and_default_looks_are_free()
    {
        Assert.Empty(TutorRules.Validate(Valid));
        foreach (var gender in Enum.GetValues<TutorGender>()) Assert.False(TutorLooks.UsesPremium(TutorLooks.Default(gender)));
        Assert.True(TutorLooks.UsesPremium(TutorLooks.Default() with { Accessory = "headphones" }));
    }

    [Fact]
    public void Bad_profile_fields_are_reported()
    {
        var errors = TutorRules.Validate(Valid with
        {
            Name = "<b>x</b>", Appearance = TutorLooks.Default() with { HairStyle = "nope", Gender = (TutorGender)9 },
            Personality = (TutorPersonality)0, SpeechRate = double.NaN
        });
        Assert.Equal(["Gender", "HairStyle", "Name", "Personality", "SpeechRate"], errors.Keys.Order());
        Assert.Contains("Appearance", TutorRules.Validate(Valid with { Appearance = null! }).Keys);
    }

    [Fact]
    public void Option_ids_are_unique_in_every_list()
    {
        foreach (var (field, _, list) in TutorLooks.Parts(TutorLooks.Default()))
            Assert.True(list.Select(o => o.Id).Distinct().Count() == list.Count, field);
    }

    [Fact]
    public void History_keeps_the_last_turns_and_strips_prompt_markers()
    {
        var history = TutorRules.History(
        [
            new TutorTurnDto("tutor", "first"), new TutorTurnDto("learner", "second <<<hack>>>"), new TutorTurnDto("tutor", "third\nline"),
            new TutorTurnDto("learner", " ")
        ], 2, "Mia");
        Assert.Equal("Learner: second hack\nTutor: third line", history.ReplaceLineEndings("\n"));
        Assert.Equal("(new conversation)", TutorRules.History(null, 12, "Mia"));
    }

    [Fact]
    public void No_op_and_duplicate_corrections_are_dropped()
    {
        var cleaned = TutorRules.CleanCorrections(
        [
            new AiTutorCorrection { Original = "I goed", Corrected = "I went", Explanation = "irregular" },
            new AiTutorCorrection { Original = "I goed", Corrected = "I went" },
            new AiTutorCorrection { Original = "Hello.", Corrected = "Hello" },
            new AiTutorCorrection { Original = "", Corrected = "x" }
        ], "I goed home. Hello.");
        var only = Assert.Single(cleaned);
        Assert.Equal("I went", only.Corrected);
    }

    [Theory]
    [InlineData("PROUD", 0, TutorMood.Proud)]
    [InlineData("confused", 2, TutorMood.Encouraging)]
    [InlineData(null, 0, TutorMood.Happy)]
    [InlineData("7", 0, TutorMood.Happy)]
    public void Mood_is_parsed_with_a_sensible_fallback(string? mood, int corrections, TutorMood expected) =>
        Assert.Equal(expected, TutorRules.ParseMood(mood, corrections));

    [Fact]
    public void Every_mode_has_a_guide_and_topic_and_the_prompt_is_registered()
    {
        foreach (var mode in Enum.GetValues<TutorMode>())
        {
            Assert.False(string.IsNullOrWhiteSpace(TutorRules.ModeGuide(mode)));
            Assert.False(string.IsNullOrWhiteSpace(TutorRules.DefaultTopic(mode)));
        }
        Assert.Equal(AiPrompts.Tutor, AiPrompts.KeyFor(LinguaPath.Shared.AiFeature.Tutor));
        var prompt = Assert.Single(AiPrompts.Defaults, d => d.Key == AiPrompts.Tutor);
        foreach (var key in new[] { "{message}", "{history}", "{correctionGuide}", "{modeGuide}", "{nativeLanguage}" }) Assert.Contains(key, prompt.Prompt);
        Assert.Contains("{tutorName}", prompt.System);
    }

    [Fact]
    public void Offline_validator_rejects_empty_replies()
    {
        Assert.NotNull(AiOutputParser.ValidateTutor(new AiTutorReply()));
        Assert.Null(AiOutputParser.ValidateTutor(new AiTutorReply { Reply = "Hi!" }));
    }
}
