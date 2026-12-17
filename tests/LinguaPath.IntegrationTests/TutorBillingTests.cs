using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using LinguaPath.Application.Common.Interfaces;
using LinguaPath.Application.Features.Practice;
using LinguaPath.Domain.Constants;
using LinguaPath.Domain.Entities;
using LinguaPath.Infrastructure.Persistence;
using LinguaPath.Shared;
using LinguaPath.Shared.Contracts.Auth;
using LinguaPath.Shared.Contracts.Billing;
using LinguaPath.Shared.Contracts.Learning;
using LinguaPath.Shared.Contracts.Practice;
using LinguaPath.Shared.Contracts.Translation;
using LinguaPath.Shared.Contracts.Tutor;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LinguaPath.IntegrationTests;

/// <summary>AI tutor (profile, looks, chat, voice) and billing (free trial, plans, feature gating, limits, sandbox purchases).</summary>
public sealed class TutorBillingTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Password = "Learner123";

    private async Task<(int LanguageId, int CourseId)> SeedAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var iso = "t" + Guid.NewGuid().ToString("N")[..5];
        var language = new Language { Name = "Lang " + iso, NativeName = iso, IsoCode = iso, SttLocale = "en-US", Status = LanguageStatus.Published, MaxLevel = CefrLevel.A2 };
        var course = new Course { Language = language, Title = "Tutor course", StartLevel = CefrLevel.A1, EndLevel = CefrLevel.A2, Status = ContentStatus.Published };
        var module = new CourseModule { Title = "Month one", Level = CefrLevel.A1, MonthNo = 1, SortOrder = 1 };
        module.Lectures.Add(new Lecture { Title = "L1", EstimatedMinutes = 20, IsCore = true, SortOrder = 1, Level = CefrLevel.A1, Status = ContentStatus.Published, BodyHtml = "<p>x</p>" });
        course.Modules.Add(module);
        db.Courses.Add(course);
        await db.SaveChangesAsync();
        return (language.Id, course.Id);
    }

    private async Task<(HttpClient Client, Guid UserId)> LearnerAsync(int courseId)
    {
        var email = $"tutor-{Guid.NewGuid():N}@test.local";
        var client = factory.CreateClient();
        await client.PostJsonAsync("/api/v1/auth/register", new RegisterRequest("Tutor Learner", email, Password, null, "UTC", "en"));
        var verify = await client.PostJsonAsync("/api/v1/auth/verify-email", new VerifyEmailRequest(email, factory.Emails.LatestCodeFor(email), null));
        var auth = await verify.ReadDataAsync<AuthResponse>();
        var authed = factory.CreateClient().WithBearer(auth.AccessToken);
        var plan = new LearningPlanRequest(courseId, CefrLevel.A1, CefrLevel.A2, LearningGoal.Travel, null, 3, null, 10,
            StudyDays.Everyday, new TimeOnly(19, 0), FocusSkill.All);
        Assert.Equal(HttpStatusCode.OK, (await authed.PostJsonAsync("/api/v1/learner-courses", plan)).StatusCode);
        using var scope = factory.Services.CreateScope();
        var userId = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
        return (authed, userId);
    }

    private async Task SetAsync(string key, string value)
    {
        using var scope = factory.Services.CreateScope();
        Assert.True((await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(key, value)).IsSuccess);
    }

    /// <summary>Ends the learner's free trial, as if its days had run out.</summary>
    private async Task EndTrialAsync(HttpClient client, Guid userId)
    {
        // The trial starts the first time the learner uses the app; make sure it exists first.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/billing/me")).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var s in await db.UserSubscriptions.Where(s => s.UserId == userId && s.Provider == PaymentProvider.Trial).ToListAsync())
        {
            s.TrialEndsAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            s.CurrentPeriodEnd = s.TrialEndsAt;
        }
        await db.SaveChangesAsync();
    }

    private static MultipartFormDataContent Audio(byte[] wav, params (string Name, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "audio", "message.wav");
        return form;
    }

    private static byte[] Tone(double seconds, int rate = 16000) =>
        WavAudio.Write(Enumerable.Range(0, (int)(seconds * rate)).Select(i => (float)Math.Sin(2 * Math.PI * 300 * i / rate) * 0.3f).ToArray(), rate);

    private static TutorAppearanceDto PremiumLook => TutorLooks.Default(TutorGender.Male) with { Outfit = "suit", HairColor = "blue" };

    // ------------------------------------------------------------------ trial and plans

    [Fact]
    public async Task A_new_learner_gets_the_free_trial_of_premium_once()
    {
        var (languageId, courseId) = await SeedAsync();
        var (client, userId) = await LearnerAsync(courseId);

        var me = await (await client.GetAsync("/api/v1/billing/me")).ReadDataAsync<EntitlementsDto>();
        Assert.Equal("premium", me.PlanCode);
        Assert.Equal(SubscriptionStatus.Trialing, me.Status);
        Assert.Equal(PaymentProvider.Trial, me.Provider);
        Assert.False(me.TrialAvailable);
        Assert.InRange(me.TrialEndsAt!.Value, DateTimeOffset.UtcNow.AddDays(13.9), DateTimeOffset.UtcNow.AddDays(14.1));
        Assert.Contains(PlanFeatures.TutorVoice, me.Features);

        var plans = await (await client.GetAsync("/api/v1/billing/plans")).ReadDataAsync<List<PlanDto>>();
        Assert.Equal(["free", "plus", "premium"], plans.Select(p => p.Code));
        Assert.True(plans.Single(p => p.Code == "premium").IsCurrent);
        Assert.Equal(14, plans.Single(p => p.Code == "premium").TrialDays);
        Assert.Equal(10, plans.Single(p => p.Code == "free").Limits.TutorMessagesPerDay);

        // A second trial isn't possible, and only one was started however often the learner looks.
        var again = await client.PostAsync("/api/v1/billing/trial", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("trial_used", (await again.ReadProblemAsync()).Code);

        await EndTrialAsync(client, userId);
        var after = await (await client.GetAsync("/api/v1/billing/me")).ReadDataAsync<EntitlementsDto>();
        Assert.Equal("free", after.PlanCode);
        Assert.Equal(SubscriptionStatus.None, after.Status);
        Assert.False(after.TrialAvailable);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.UserSubscriptions.CountAsync(s => s.UserId == userId));
        Assert.Equal("trial_started", (await db.BillingEvents.SingleAsync(e => e.UserId == userId)).Kind);
        _ = languageId;
    }

    [Fact]
    public async Task Free_plan_locks_paid_features_and_lowers_limits()
    {
        var (languageId, courseId) = await SeedAsync();
        var (client, userId) = await LearnerAsync(courseId);
        await EndTrialAsync(client, userId);

        // Tutor voice, premium looks and the conversation translator need a paid plan.
        var voice = await client.PostAsync("/api/v1/tutor/speak", Audio(Tone(1.5), ("mode", "FreeTalk"), ("languageId", languageId.ToString())));
        Assert.Equal(HttpStatusCode.Forbidden, voice.StatusCode);
        Assert.Equal("plan_required", (await voice.ReadProblemAsync()).Code);

        var look = await client.PutAsJsonAsync("/api/v1/tutor/profile",
            new SaveTutorProfileRequest("Leo", PremiumLook, TutorPersonality.Energetic, TutorCorrection.Strict, 1.1, true));
        Assert.Equal(HttpStatusCode.Forbidden, look.StatusCode);

        var options = await (await client.GetAsync("/api/v1/tutor/options")).ReadDataAsync<TutorOptionsDto>();
        Assert.False(options.PremiumLooksUnlocked);
        Assert.False(options.VoiceUnlocked);

        var conversation = await client.PostJsonAsync("/api/v1/translate/conversation/text", new ConversationTextRequest("Hello there", "en", "es", "a"));
        Assert.Equal(HttpStatusCode.Forbidden, conversation.StatusCode);

        // The free plan's AI limit (5) is lower than the app-wide cap (30).
        var summaryWrite = await client.PostJsonAsync("/api/v1/practice/write/check", new WriteCheckRequest(languageId, null, "Free", "Hola amigos."));
        Assert.Equal(HttpStatusCode.Forbidden, summaryWrite.StatusCode); // AI writing check isn't on the free plan
        var talk = await (await client.PostJsonAsync("/api/v1/practice/conversation",
            new ConversationRequest(languageId, "Travel", [], "Hola"))).ReadDataAsync<ConversationReplyDto>();
        Assert.Equal(4, talk.RemainingToday);

        // A free-plan look still saves; the free tutor answers, with 10 messages a day.
        var saved = await (await client.PutAsJsonAsync("/api/v1/tutor/profile",
            new SaveTutorProfileRequest("Leo", TutorLooks.Default(TutorGender.Male), TutorPersonality.Energetic, TutorCorrection.Strict, 1.1, true)))
            .ReadDataAsync<TutorProfileDto>();
        Assert.Equal(TutorGender.Male, saved.Appearance.Gender);
        var reply = await (await client.PostJsonAsync("/api/v1/tutor/chat",
            new TutorChatRequest(languageId, TutorMode.FreeTalk, null, null, "Hello!"))).ReadDataAsync<TutorReplyDto>();
        Assert.Equal(9, reply.RemainingToday);
    }

    [Fact]
    public async Task Sandbox_purchase_unlocks_the_plan_and_cannot_be_reused_by_another_account()
    {
        var (_, courseId) = await SeedAsync();
        var (client, userId) = await LearnerAsync(courseId);
        await EndTrialAsync(client, userId);

        var token = "sandbox:" + Guid.NewGuid().ToString("N");
        var me = await (await client.PostJsonAsync("/api/v1/billing/purchases/verify",
            new VerifyPurchaseRequest(PaymentProvider.Sandbox, "linguapath.plus.monthly", token))).ReadDataAsync<EntitlementsDto>();
        Assert.Equal("plus", me.PlanCode);
        Assert.Equal(SubscriptionStatus.Active, me.Status);
        Assert.Equal(BillingPeriod.Monthly, me.Period);
        Assert.True(me.AutoRenew);
        Assert.Contains(PlanFeatures.TutorVoice, me.Features);
        Assert.DoesNotContain(PlanFeatures.TutorPremiumLooks, me.Features);

        // Checking the same purchase again changes nothing.
        await client.PostJsonAsync("/api/v1/billing/purchases/verify", new VerifyPurchaseRequest(PaymentProvider.Sandbox, "linguapath.plus.monthly", token));
        var history = await (await client.GetAsync("/api/v1/billing/history")).ReadDataAsync<List<BillingEventDto>>();
        Assert.Single(history, h => h.Kind == "purchased");

        var (other, _) = await LearnerAsync(courseId);
        var stolen = await other.PostJsonAsync("/api/v1/billing/purchases/verify", new VerifyPurchaseRequest(PaymentProvider.Sandbox, "linguapath.plus.monthly", token));
        Assert.Equal(HttpStatusCode.Conflict, stolen.StatusCode);
        Assert.Equal("purchase_in_use", (await stolen.ReadProblemAsync()).Code);

        var unknown = await client.PostJsonAsync("/api/v1/billing/purchases/verify", new VerifyPurchaseRequest(PaymentProvider.Sandbox, "not.a.plan", "sandbox:x"));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        var notConfigured = await client.PostJsonAsync("/api/v1/billing/purchases/verify",
            new VerifyPurchaseRequest(PaymentProvider.GooglePlay, "linguapath.plus.monthly", "token"));
        Assert.Equal("store_not_configured", (await notConfigured.ReadProblemAsync()).Code);

        // Restore picks up an expired purchase without failing, and the active one still wins.
        var restored = await (await client.PostJsonAsync("/api/v1/billing/purchases/restore", new RestorePurchasesRequest(
        [
            new VerifyPurchaseRequest(PaymentProvider.Sandbox, "linguapath.premium.yearly", "sandbox-expired:" + Guid.NewGuid().ToString("N")),
            new VerifyPurchaseRequest(PaymentProvider.Sandbox, "linguapath.plus.monthly", token)
        ]))).ReadDataAsync<EntitlementsDto>();
        Assert.Equal("plus", restored.PlanCode);
    }

    [Fact]
    public async Task Switching_billing_off_unlocks_everything()
    {
        var (_, courseId) = await SeedAsync();
        var (client, userId) = await LearnerAsync(courseId);
        await EndTrialAsync(client, userId);
        await SetAsync(SettingKeys.BillingEnabled, "false");
        try
        {
            var me = await (await client.GetAsync("/api/v1/billing/me")).ReadDataAsync<EntitlementsDto>();
            Assert.False(me.BillingEnabled);
            Assert.Equal(PlanFeatures.All.Count, me.Features.Count);
            var options = await (await client.GetAsync("/api/v1/tutor/options")).ReadDataAsync<TutorOptionsDto>();
            Assert.True(options.PremiumLooksUnlocked);
        }
        finally
        {
            await SetAsync(SettingKeys.BillingEnabled, "true");
        }
    }

    // ------------------------------------------------------------------ tutor

    [Fact]
    public async Task Tutor_profile_chat_corrections_voice_and_daily_limit()
    {
        var (languageId, courseId) = await SeedAsync();
        var (client, _) = await LearnerAsync(courseId);

        var initial = await (await client.GetAsync("/api/v1/tutor/profile")).ReadDataAsync<TutorProfileDto>();
        Assert.True(initial.IsDefault);

        // During the premium trial, premium looks can be saved.
        var saved = await (await client.PutAsJsonAsync("/api/v1/tutor/profile",
            new SaveTutorProfileRequest("  Leo ", PremiumLook, TutorPersonality.Funny, TutorCorrection.Strict, 0.9, false))).ReadDataAsync<TutorProfileDto>();
        Assert.Equal("Leo", saved.Name);
        Assert.Equal("suit", saved.Appearance.Outfit);
        Assert.False(saved.IsDefault);

        var invalid = await client.PutAsJsonAsync("/api/v1/tutor/profile",
            new SaveTutorProfileRequest("", PremiumLook with { Outfit = "spacesuit" }, TutorPersonality.Funny, TutorCorrection.Strict, 3, false));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.ReadProblemAsync();
        Assert.Contains("Name", problem.Errors!.Keys);
        Assert.Contains("Outfit", problem.Errors.Keys);
        Assert.Contains("SpeechRate", problem.Errors.Keys);

        var reply = await (await client.PostJsonAsync("/api/v1/tutor/chat", new TutorChatRequest(languageId, TutorMode.Grammar, null,
            [new TutorTurnDto("tutor", "Hi! What does your brother do?")], "He go to school and he don't like it"))).ReadDataAsync<TutorReplyDto>();
        Assert.True(reply.IsSample);
        Assert.Contains(reply.Corrections, c => c.Original == "He go" && c.Corrected == "He goes");
        Assert.Contains(reply.Corrections, c => c.Corrected == "he doesn't");
        Assert.Equal(TutorMood.Encouraging, reply.Mood);
        Assert.NotEmpty(reply.BetterPhrases);

        var spoken = await (await client.PostAsync("/api/v1/tutor/speak", Audio(Tone(1.5), ("mode", "FreeTalk"), ("languageId", languageId.ToString()),
            ("history", "[{\"role\":\"tutor\",\"text\":\"Hello!\"}]")))).ReadDataAsync<TutorReplyDto>();
        Assert.False(string.IsNullOrWhiteSpace(spoken.Transcript));
        Assert.Equal(reply.RemainingToday - 1, spoken.RemainingToday);

        var empty = await client.PostJsonAsync("/api/v1/tutor/chat", new TutorChatRequest(languageId, TutorMode.FreeTalk, null, null, "   "));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        await SetAsync(SettingKeys.TutorMessagesPerDay, "2");
        try
        {
            var limited = await client.PostJsonAsync("/api/v1/tutor/chat", new TutorChatRequest(languageId, TutorMode.FreeTalk, null, null, "One more"));
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.Equal("tutor_limit", (await limited.ReadProblemAsync()).Code);
        }
        finally
        {
            await SetAsync(SettingKeys.TutorMessagesPerDay, "100");
        }
    }
}
