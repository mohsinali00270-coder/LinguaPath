using LinguaPath.Mobile.Core.Localization;
using LinguaPath.Mobile.Core.Services;
using LinguaPath.Mobile.Core.ViewModels;
using LinguaPath.Shared.Contracts.Billing;
using LinguaPath.Shared.Contracts.Tutor;

namespace LinguaPath.UnitTests;

public sealed class TutorLookTests
{
    [Fact]
    public void Look_takes_colours_from_the_catalogue_and_falls_back_for_unknown_ids()
    {
        var look = TutorLook.From(TutorLooks.Default(TutorGender.Male) with { HairColor = "blue", Background = "night", Outfit = "nope" });
        Assert.Equal("#3F6FD8", look.Hair);
        Assert.True(look.DarkBackground);
        Assert.Equal("tshirt", look.Outfit); // unknown → first option
        Assert.Equal(TutorGender.Male, look.Gender);
        Assert.False(TutorLook.From(TutorLooks.Default()).DarkBackground);
    }

    [Fact]
    public void Shade_darkens_and_pitch_follows_gender()
    {
        Assert.Equal("#808080", TutorLook.Shade("#FFFFFF", 0.5021));
        Assert.Equal("#000000", TutorLook.Shade("#123456", 0));
        Assert.True(TutorLook.PitchFor(TutorGender.Male) < 1 && TutorLook.PitchFor(TutorGender.Female) > 1);
        Assert.Equal(1f, TutorLook.PitchFor(TutorGender.Neutral));
    }
}

public sealed class PlansTextTests
{
    private static EntitlementsDto Me(SubscriptionStatus status, DateTimeOffset? ends = null, bool autoRenew = false, bool trialAvailable = false,
        bool enabled = true) =>
        new("premium", "Premium", status, PaymentProvider.Trial, null, status == SubscriptionStatus.Trialing ? ends : null, ends, autoRenew,
            trialAvailable, 14, ["tutor"], new PlanLimitsDto(null, null, null), enabled);

    [Theory]
    [InlineData(4.99, 39.99, 33)]
    [InlineData(10, 120, 0)]
    [InlineData(10, 130, 0)]
    [InlineData(0, 10, 0)]
    public void Yearly_saving_is_rounded_down(decimal monthly, decimal yearly, int expected) =>
        Assert.Equal(expected, PlansViewModel.SavingPercent(monthly, yearly));

    [Fact]
    public void Status_lines_describe_trial_paid_and_free()
    {
        var now = DateTimeOffset.Now;
        var trial = PlansViewModel.Status(Me(SubscriptionStatus.Trialing, now.AddDays(3.5)), now);
        Assert.Equal(Localizer.T("Plans_StatusTrial", "Premium"), trial.Title);
        Assert.Contains("4", trial.Detail);

        var renewing = PlansViewModel.Status(Me(SubscriptionStatus.Active, now.AddDays(30), autoRenew: true), now);
        Assert.StartsWith(Localizer.T("Plans_Renews", "").Trim(), renewing.Detail);

        var free = PlansViewModel.Status(Me(SubscriptionStatus.None, trialAvailable: true), now);
        Assert.Equal(Localizer.T("Plans_StatusFree"), free.Title);
        Assert.Equal(Localizer.T("Plans_TrialOffer", 14), free.Detail);

        Assert.Equal(Localizer.T("Plans_AllFree"), PlansViewModel.Status(Me(SubscriptionStatus.Active, enabled: false), now).Title);
    }

    [Fact]
    public void Limits_text_shows_numbers_or_unlimited()
    {
        var text = PlansViewModel.Limits(new PlanLimitsDto(10, null, 5));
        Assert.Contains(Localizer.T("Plans_LimitTutor", 10), text);
        Assert.Contains(Localizer.T("Plans_LimitTranslationsUnlimited"), text);
        Assert.Contains(Localizer.T("Plans_LimitAi", 5), text);
    }

    [Fact]
    public void Entitlements_check_features_unless_billing_is_off()
    {
        Assert.True(Me(SubscriptionStatus.Active).Has("tutor"));
        Assert.False(Me(SubscriptionStatus.Active).Has("tutor_voice"));
        Assert.True(Me(SubscriptionStatus.Active, enabled: false).Has("tutor_voice"));
    }
}

public sealed class TutorStudioTests
{
    [Fact]
    public void Sections_select_the_current_look_and_lock_premium_options_without_the_feature()
    {
        var options = new TutorOptionsDto(TutorLooks.SkinTones, TutorLooks.FaceShapes, TutorLooks.EyeColors, TutorLooks.HairStyles, TutorLooks.HairColors,
            TutorLooks.Outfits, TutorLooks.OutfitColors, TutorLooks.Accessories, TutorLooks.Backgrounds, false, false);
        var vm = new TutorStudioViewModel(null!, null!, null!, null!, new PracticeLanguage());
        var look = TutorLooks.Default(TutorGender.Neutral);
        vm.Build(options, look);

        Assert.Equal(9, vm.Sections.Count);
        Assert.Equal(look with { Gender = TutorGender.Female }, vm.Appearance()); // gender comes from the picker, not set yet
        var suit = vm.Sections.Single(s => s.Key == "Outfit").Choices.Single(c => c.Id == "suit");
        Assert.True(suit.Locked);
        Assert.False(vm.Sections.Single(s => s.Key == "Outfit").Choices.Single(c => c.Id == "shirt").Locked);

        vm.Build(options with { PremiumLooksUnlocked = true }, look with { Outfit = "unknown" });
        Assert.False(vm.Sections.Single(s => s.Key == "Outfit").Choices.Single(c => c.Id == "suit").Locked);
        Assert.Equal("tshirt", vm.Appearance().Outfit); // unknown ids fall back to the first option
    }
}

public sealed class TutorStringsTests
{
    public static IEnumerable<object[]> Keys()
    {
        var keys = new List<string>
        {
            "Tutor_Title", "Tutor_Greeting", "Tutor_YourLanguage", "Tutor_Listening", "Tutor_Thinking", "Tutor_Speaking", "Tutor_TooLong",
            "Tutor_VoiceLocked", "Tutor_Remaining", "Studio_PremiumPreview", "Studio_VoiceSample", "Studio_NameRequired", "Studio_PremiumTitle",
            "Studio_PremiumMessage", "Studio_Saved", "Plans_SeePlans", "Plans_TrialBadge", "Plans_Free", "Plans_PerYear", "Plans_PerMonth",
            "Plans_YearlySaving", "Plans_TrialStarted", "Plans_Title", "Plans_NoStore", "Plans_ThanksTitle", "Plans_Thanks", "Plans_NothingToRestore",
            "Plans_Restored", "Plans_PaymentProblem", "Plans_StatusPending", "Plans_StatusActive", "Plans_Ends", "Profile_Plans"
        };
        keys.AddRange(Enum.GetValues<TutorMode>().SelectMany(m => new[] { $"Tutor_Mode_{m}", $"Tutor_ModeIntro_{m}" }));
        keys.AddRange(Enum.GetNames<TutorGender>().Select(g => $"Tutor_Gender_{g}"));
        keys.AddRange(Enum.GetNames<TutorPersonality>().Select(p => $"Tutor_Personality_{p}"));
        keys.AddRange(Enum.GetNames<TutorCorrection>().Select(c => $"Tutor_Correction_{c}"));
        keys.AddRange(TutorLooks.Parts(TutorLooks.Default()).Select(p => $"Studio_{p.Field}"));
        keys.AddRange(PlanFeatures.All.Select(f => $"Feature_{f.Key}"));
        return keys.Select(k => new object[] { k });
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void Every_tutor_and_plans_string_exists_in_english_and_urdu(string key)
    {
        Assert.NotEqual(key, Localizer.In("en", key));
        Assert.NotEqual(key, Localizer.In("ur", key));
        Assert.NotEqual(Localizer.In("en", key), Localizer.In("ur", key));
    }
}
