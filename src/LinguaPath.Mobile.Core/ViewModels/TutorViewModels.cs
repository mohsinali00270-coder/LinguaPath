using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LinguaPath.Mobile.Core.Api;
using LinguaPath.Mobile.Core.Localization;
using LinguaPath.Mobile.Core.Services;
using LinguaPath.Shared.Contracts.Billing;
using LinguaPath.Shared.Contracts.Tutor;
using Refit;

namespace LinguaPath.Mobile.Core.ViewModels;

// ===================================================================== AI tutor chat

/// <summary>One bubble in the tutor chat. Learner bubbles carry the tutor's corrections; tutor bubbles carry better phrases and a tip.</summary>
public sealed partial class TutorMessageRow : ObservableObject
{
    public TutorMessageRow(bool isLearner, string text, IReadOnlyList<TutorCorrectionDto>? corrections = null,
        IReadOnlyList<TutorPhraseDto>? phrases = null, string? tip = null, bool spoken = false)
    {
        IsLearner = isLearner;
        Text = text;
        Corrections = corrections ?? [];
        BetterPhrases = phrases ?? [];
        Tip = tip;
        Spoken = spoken;
    }

    public bool IsLearner { get; }
    public bool IsTutor => !IsLearner;
    public string Text { get; }
    public bool Spoken { get; }
    public IReadOnlyList<TutorCorrectionDto> Corrections { get; }
    public IReadOnlyList<TutorPhraseDto> BetterPhrases { get; }
    public string? Tip { get; }
    public bool HasCorrections => Corrections.Count > 0;
    public bool HasPhrases => BetterPhrases.Count > 0;
    public bool HasTip => !string.IsNullOrWhiteSpace(Tip);
    public bool IsPerfect => IsLearner && Corrections.Count == 0 && Checked;
    /// <summary>Set once the tutor has answered this learner message.</summary>
    public bool Checked { get; init; }

    [ObservableProperty] private bool isPlaying;
}

public sealed partial class TutorModeChoice(TutorMode mode, string label, string icon) : ObservableObject
{
    public TutorMode Mode { get; } = mode;
    public string Label { get; } = label;
    public string Icon { get; } = icon;
    [ObservableProperty] private bool isSelected;
}

public sealed partial class TutorViewModel(
    ITutorApi api,
    PracticeLanguage state,
    ISpeechService speech,
    IVoiceActivityRecorder listener,
    IDialogService dialogs,
    INavigationService navigation,
    EntitlementsCache entitlements) : BaseViewModel
{
    public const int HistoryTurns = 12;

    public ObservableCollection<TutorMessageRow> Messages { get; } = [];
    public ObservableCollection<TutorModeChoice> Modes { get; } =
    [
        new(TutorMode.FreeTalk, Localizer.T("Tutor_Mode_FreeTalk"), "💬"),
        new(TutorMode.Grammar, Localizer.T("Tutor_Mode_Grammar"), "📘"),
        new(TutorMode.Phrases, Localizer.T("Tutor_Mode_Phrases"), "🗣️"),
        new(TutorMode.RolePlay, Localizer.T("Tutor_Mode_RolePlay"), "🎭"),
        new(TutorMode.Pronunciation, Localizer.T("Tutor_Mode_Pronunciation"), "🎙️")
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Look), nameof(TutorName), nameof(Title))]
    private TutorProfileDto profile = TutorProfileDefaults.Profile;

    [ObservableProperty] private TutorMode mode = TutorMode.FreeTalk;
    [ObservableProperty] private string? topic;
    [ObservableProperty] private string? draft;
    [ObservableProperty] private TutorMood mood = TutorMood.Happy;
    [ObservableProperty] private bool isSpeaking;
    [ObservableProperty] private bool isListening;
    [ObservableProperty] private bool isThinking;
    [ObservableProperty] private double level;
    [ObservableProperty] private string? remainingText;
    [ObservableProperty] private bool isSample;
    [ObservableProperty] private bool voiceUnlocked = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUpgrade))]
    private string? upgradeMessage;

    public bool ShowUpgrade => !string.IsNullOrEmpty(UpgradeMessage);
    public TutorLook Look => TutorLook.From(Profile.Appearance);
    public string TutorName => Profile.Name;
    public string Title => Localizer.T("Tutor_Title", Profile.Name);
    public string StatusText => IsListening ? Localizer.T("Tutor_Listening") : IsThinking ? Localizer.T("Tutor_Thinking", TutorName)
        : IsSpeaking ? Localizer.T("Tutor_Speaking", TutorName) : "";

    /// <summary>Raised after a message is added so the page can scroll to the end.</summary>
    public event EventHandler? MessageAdded;

    partial void OnIsListeningChanged(bool value) => OnPropertyChanged(nameof(StatusText));
    partial void OnIsThinkingChanged(bool value) => OnPropertyChanged(nameof(StatusText));
    partial void OnIsSpeakingChanged(bool value) => OnPropertyChanged(nameof(StatusText));

    public override async Task OnAppearingAsync()
    {
        foreach (var m in Modes) m.IsSelected = m.Mode == Mode;
        try
        {
            // Quietly: the tutor still works with the default look if this fails.
            Profile = (await api.ProfileAsync()).Data ?? Profile;
            var options = (await api.OptionsAsync()).Data;
            if (options is not null) VoiceUnlocked = options.VoiceUnlocked;
            await entitlements.GetAsync();
        }
        catch (Exception)
        {
            // Offline or signed out: errors show when they send a message.
        }
        if (Messages.Count == 0) Greet();
    }

    public override Task OnDisappearingAsync()
    {
        speech.Stop();
        listener.FinishNow();
        return Task.CompletedTask;
    }

    private void Greet()
    {
        var hello = Localizer.T("Tutor_Greeting", TutorName, state.LanguageName.Length > 0 ? state.LanguageName : Localizer.T("Tutor_YourLanguage"));
        Messages.Add(new TutorMessageRow(false, hello));
        Mood = TutorMood.Happy;
        MessageAdded?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ChooseMode(TutorModeChoice choice)
    {
        if (Mode == choice.Mode) return;
        Mode = choice.Mode;
        foreach (var m in Modes) m.IsSelected = m.Mode == choice.Mode;
        Messages.Add(new TutorMessageRow(false, Localizer.T($"Tutor_ModeIntro_{choice.Mode}")));
        Mood = TutorMood.Encouraging;
        MessageAdded?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void NewChat()
    {
        speech.Stop();
        Messages.Clear();
        UpgradeMessage = null;
        Greet();
    }

    [RelayCommand]
    private async Task Send()
    {
        var text = Draft?.Trim();
        if (string.IsNullOrEmpty(text)) return;
        if (text.Length > 500)
        {
            Errors.Set("Message", Localizer.T("Tutor_TooLong"));
            return;
        }
        var history = History();
        Draft = null;
        IsThinking = true;
        await RunAsync(async () =>
        {
            var reply = (await api.ChatAsync(new TutorChatRequest(state.LanguageId, Mode, Clean(Topic), history, text))).Data!;
            await ShowReplyAsync(text, reply, false);
        }, error =>
        {
            Draft = text; // keep what they typed
            return Task.FromResult(HandleLimits(error));
        });
        IsThinking = false;
    }

    /// <summary>Tap to talk: listens until the learner stops speaking, then sends the recording.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task Talk()
    {
        if (IsListening)
        {
            listener.FinishNow();
            return;
        }
        if (!VoiceUnlocked)
        {
            UpgradeMessage = Localizer.T("Tutor_VoiceLocked");
            return;
        }
        if (IsBusy) return;
        if (!await listener.RequestPermissionAsync())
        {
            await dialogs.AlertAsync(Localizer.T("Conv_Microphone"), Localizer.T("Conv_AllowMicrophone"));
            return;
        }
        speech.Stop();
        RecordedAudio? recording;
        IsListening = true;
        listener.LevelChanged += OnLevel;
        try
        {
            recording = await listener.ListenAsync(ListenOptions.Conversation);
        }
        finally
        {
            listener.LevelChanged -= OnLevel;
            IsListening = false;
            Level = 0;
        }
        if (recording is null) return;

        var history = JsonSerializer.Serialize(History(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        IsThinking = true;
        await RunAsync(async () =>
        {
            await using var stream = await recording.OpenReadAsync();
            var reply = (await api.SpeakAsync(Mode.ToString(), state.LanguageId?.ToString(CultureInfo.InvariantCulture) ?? "", Clean(Topic) ?? "", history,
                new StreamPart(stream, recording.FileName, recording.ContentType))).Data!;
            await ShowReplyAsync(reply.Transcript ?? "", reply, true);
        }, error => Task.FromResult(HandleLimits(error)));
        IsThinking = false;
    }

    private void OnLevel(object? sender, double value) => Level = value;

    [RelayCommand]
    private void FinishTalking() => listener.FinishNow();

    private async Task ShowReplyAsync(string said, TutorReplyDto reply, bool spoken)
    {
        UpgradeMessage = null;
        Messages.Add(new TutorMessageRow(true, said, reply.Corrections, spoken: spoken) { Checked = true });
        var tutorRow = new TutorMessageRow(false, reply.Reply, phrases: reply.BetterPhrases, tip: reply.Tip);
        Messages.Add(tutorRow);
        Mood = reply.Mood;
        RemainingText = Localizer.T("Tutor_Remaining", reply.RemainingToday);
        IsSample = reply.IsSample;
        MessageAdded?.Invoke(this, EventArgs.Empty);
        if (Profile.AutoSpeak) _ = SayAsync(tutorRow);
        await Task.CompletedTask;
    }

    /// <summary>Plan and limit errors show an upgrade card instead of a plain error.</summary>
    private bool HandleLimits(ApiError error)
    {
        if (error.Code is not ("plan_required" or "tutor_limit")) return false;
        UpgradeMessage = error.Message;
        Mood = TutorMood.Thinking;
        return true;
    }

    private List<TutorTurnDto> History() =>
        Messages.TakeLast(HistoryTurns).Where(m => !string.IsNullOrWhiteSpace(m.Text))
            .Select(m => new TutorTurnDto(m.IsLearner ? "learner" : "tutor", m.Text)).ToList();

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    [RelayCommand]
    private Task Replay(TutorMessageRow row) => SayAsync(row);

    private async Task SayAsync(TutorMessageRow row)
    {
        foreach (var m in Messages) m.IsPlaying = false;
        row.IsPlaying = true;
        IsSpeaking = true;
        try
        {
            await speech.SpeakAsync(row.Text, state.SpeechLocale, (float)Profile.SpeechRate, TutorLook.PitchFor(Profile.Appearance.Gender));
        }
        catch (Exception)
        {
            // Stopped, or no voice for this language.
        }
        finally
        {
            row.IsPlaying = false;
            IsSpeaking = Messages.Any(m => m.IsPlaying);
        }
    }

    [RelayCommand]
    private void StopSpeaking()
    {
        speech.Stop();
        foreach (var m in Messages) m.IsPlaying = false;
        IsSpeaking = false;
    }

    /// <summary>Puts a suggested phrase or corrected sentence in the box so the learner can say or send it themselves.</summary>
    [RelayCommand]
    private void UsePhrase(string phrase) => Draft = phrase;

    [RelayCommand]
    private Task ListenTo(string phrase) =>
        speech.SpeakAsync(phrase, state.SpeechLocale, (float)Profile.SpeechRate, TutorLook.PitchFor(Profile.Appearance.Gender));

    [RelayCommand]
    private Task Customize() => navigation.GoToAsync(Routes.TutorStudio);

    [RelayCommand]
    private Task OpenPlans() => navigation.GoToAsync(Routes.Plans);
}

/// <summary>The tutor shown before the learner's own one loads (matches the server's default).</summary>
public static class TutorProfileDefaults
{
    public static readonly TutorProfileDto Profile =
        new("Mia", TutorLooks.Default(), TutorPersonality.Friendly, TutorCorrection.Balanced, 1.0, true, true);

    public static string NameFor(TutorGender gender) => gender switch
    {
        TutorGender.Male => "Leo",
        TutorGender.Neutral => "Sam",
        _ => "Mia"
    };
}

// ===================================================================== tutor look studio

public sealed partial class LookChoice(string section, TutorOptionDto option, bool locked) : ObservableObject
{
    public string Section { get; } = section;
    public string Id { get; } = option.Id;
    public string Label { get; } = option.Label;
    public string? Color { get; } = option.Color;
    public bool HasColor => Color is not null;
    public bool Premium { get; } = option.Premium;
    public bool Locked { get; } = locked;
    [ObservableProperty] private bool isSelected;
}

public sealed class LookSection(string key, string title, IEnumerable<LookChoice> choices)
{
    public string Key { get; } = key;
    public string Title { get; } = title;
    public ObservableCollection<LookChoice> Choices { get; } = new(choices);
    public string Selected => Choices.FirstOrDefault(c => c.IsSelected)?.Id ?? Choices[0].Id;
}

public sealed record EnumChoice<T>(T Value, string Label) where T : struct, Enum
{
    public override string ToString() => Label;
}

public sealed partial class TutorStudioViewModel(
    ITutorApi api,
    IDialogService dialogs,
    INavigationService navigation,
    ISpeechService speech,
    PracticeLanguage state) : BaseViewModel
{
    public ObservableCollection<LookSection> Sections { get; } = [];

    public IReadOnlyList<EnumChoice<TutorGender>> Genders { get; } =
        Enum.GetValues<TutorGender>().Select(g => new EnumChoice<TutorGender>(g, Localizer.T($"Tutor_Gender_{g}"))).ToList();
    public IReadOnlyList<EnumChoice<TutorPersonality>> Personalities { get; } =
        Enum.GetValues<TutorPersonality>().Select(p => new EnumChoice<TutorPersonality>(p, Localizer.T($"Tutor_Personality_{p}"))).ToList();
    public IReadOnlyList<EnumChoice<TutorCorrection>> Corrections { get; } =
        Enum.GetValues<TutorCorrection>().Select(c => new EnumChoice<TutorCorrection>(c, Localizer.T($"Tutor_Correction_{c}"))).ToList();

    [ObservableProperty] private string name = "Mia";
    [ObservableProperty] private EnumChoice<TutorGender>? gender;
    [ObservableProperty] private EnumChoice<TutorPersonality>? personality;
    [ObservableProperty] private EnumChoice<TutorCorrection>? correction;
    [ObservableProperty] private double speechRate = 1.0;
    [ObservableProperty] private bool autoSpeak = true;
    [ObservableProperty] private bool premiumUnlocked;
    [ObservableProperty] private TutorLook look = TutorLook.From(TutorLooks.Default());
    [ObservableProperty] private bool usesLockedLooks;

    private bool _loaded;

    public override async Task OnAppearingAsync()
    {
        if (_loaded) return;
        await RunAsync(async () =>
        {
            var profile = (await api.ProfileAsync()).Data!;
            var options = (await api.OptionsAsync()).Data!;
            PremiumUnlocked = options.PremiumLooksUnlocked;
            Build(options, profile.Appearance);
            Name = profile.Name;
            Gender = Genders.First(g => g.Value == profile.Appearance.Gender);
            Personality = Personalities.First(p => p.Value == profile.Personality);
            Correction = Corrections.First(c => c.Value == profile.Correction);
            SpeechRate = profile.SpeechRate;
            AutoSpeak = profile.AutoSpeak;
            _loaded = true;
            Refresh();
        });
    }

    internal void Build(TutorOptionsDto options, TutorAppearanceDto current)
    {
        Sections.Clear();
        void Add(string key, IReadOnlyList<TutorOptionDto> list, string value)
        {
            var section = new LookSection(key, Localizer.T($"Studio_{key}"), list.Select(o => new LookChoice(key, o, o.Premium && !options.PremiumLooksUnlocked)));
            foreach (var c in section.Choices) c.IsSelected = string.Equals(c.Id, value, StringComparison.OrdinalIgnoreCase);
            if (!section.Choices.Any(c => c.IsSelected)) section.Choices[0].IsSelected = true;
            Sections.Add(section);
        }
        Add("HairStyle", options.HairStyles, current.HairStyle);
        Add("HairColor", options.HairColors, current.HairColor);
        Add("SkinTone", options.SkinTones, current.SkinTone);
        Add("FaceShape", options.FaceShapes, current.FaceShape);
        Add("EyeColor", options.EyeColors, current.EyeColor);
        Add("Outfit", options.Outfits, current.Outfit);
        Add("OutfitColor", options.OutfitColors, current.OutfitColor);
        Add("Accessory", options.Accessories, current.Accessory);
        Add("Background", options.Backgrounds, current.Background);
    }

    public TutorAppearanceDto Appearance()
    {
        string S(string key) => Sections.FirstOrDefault(s => s.Key == key)?.Selected ?? "";
        return new TutorAppearanceDto(Gender?.Value ?? TutorGender.Female, S("SkinTone"), S("FaceShape"), S("EyeColor"), S("HairStyle"), S("HairColor"),
            S("Outfit"), S("OutfitColor"), S("Accessory"), S("Background"));
    }

    private void Refresh()
    {
        if (Sections.Count == 0) return;
        Look = TutorLook.From(Appearance());
        UsesLockedLooks = Sections.SelectMany(s => s.Choices).Any(c => c.IsSelected && c.Locked);
    }

    partial void OnGenderChanged(EnumChoice<TutorGender>? oldValue, EnumChoice<TutorGender>? newValue)
    {
        if (!_loaded || newValue is null || oldValue is null) return;
        // A new gender gets that gender's starting hair, face and outfit; colours stay as chosen.
        var start = TutorLooks.Default(newValue.Value);
        Select("HairStyle", start.HairStyle);
        Select("FaceShape", start.FaceShape);
        Select("Outfit", start.Outfit);
        if (Name == TutorProfileDefaults.NameFor(oldValue.Value)) Name = TutorProfileDefaults.NameFor(newValue.Value);
        Refresh();
    }

    private void Select(string section, string id)
    {
        var s = Sections.FirstOrDefault(x => x.Key == section);
        if (s is null) return;
        foreach (var c in s.Choices) c.IsSelected = c.Id == id;
    }

    [RelayCommand]
    private void Choose(LookChoice choice)
    {
        Select(choice.Section, choice.Id);
        Refresh();
        if (choice.Locked) _ = dialogs.ToastAsync(Localizer.T("Studio_PremiumPreview"));
    }

    [RelayCommand]
    private void Randomize()
    {
        var random = Random.Shared;
        foreach (var s in Sections)
        {
            var open = s.Choices.Where(c => !c.Locked && !(s.Key == "Accessory" && random.NextDouble() < 0.5 && c.Id != "none")).ToList();
            if (open.Count == 0) continue;
            Select(s.Key, open[random.Next(open.Count)].Id);
        }
        Refresh();
    }

    [RelayCommand]
    private Task PreviewVoice() =>
        speech.SpeakAsync(Localizer.T("Studio_VoiceSample", string.IsNullOrWhiteSpace(Name) ? "Mia" : Name.Trim()), state.SpeechLocale,
            (float)SpeechRate, TutorLook.PitchFor(Gender?.Value ?? TutorGender.Female));

    [RelayCommand]
    private async Task Save()
    {
        if (!Check.All(Errors, ("Name", string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > 30 ? Localizer.T("Studio_NameRequired") : null))) return;
        if (UsesLockedLooks)
        {
            if (await dialogs.ConfirmAsync(Localizer.T("Studio_PremiumTitle"), Localizer.T("Studio_PremiumMessage"), Localizer.T("Plans_SeePlans"),
                    Localizer.T("Cancel")))
                await navigation.GoToAsync(Routes.Plans);
            return;
        }
        await RunAsync(async () =>
        {
            await api.SaveProfileAsync(new SaveTutorProfileRequest(Name.Trim(), Appearance(), Personality?.Value ?? TutorPersonality.Friendly,
                Correction?.Value ?? TutorCorrection.Balanced, Math.Round(SpeechRate, 2), AutoSpeak));
            await dialogs.ToastAsync(Localizer.T("Studio_Saved", Name.Trim()));
            await navigation.GoBackAsync();
        });
    }
}

// ===================================================================== plans and subscription

public sealed partial class PlanRow(PlanDto dto) : ObservableObject
{
    public PlanDto Dto { get; } = dto;
    public string Name => Dto.Name;
    public string? Description => Dto.Description;
    public bool IsCurrent => Dto.IsCurrent;
    public bool IsFree => Dto.IsFree;
    public IReadOnlyList<string> Features { get; } =
        PlanFeatures.All.Where(f => dto.Features.Contains(f.Key)).Select(f => Localizer.T($"Feature_{f.Key}")).ToList();
    public string LimitsText { get; } = PlansViewModel.Limits(dto.Limits);
    public bool HasTrial => Dto.TrialDays > 0;
    public string TrialText => Localizer.T("Plans_TrialBadge", Dto.TrialDays);

    [ObservableProperty] private string priceText = "";
    [ObservableProperty] private string? priceNote;
    [ObservableProperty] private bool canBuy;
    [ObservableProperty] private string? productId;
}

public sealed partial class PlansViewModel(
    IBillingApi api,
    IStorePurchases store,
    EntitlementsCache cache,
    IDialogService dialogs,
    IMediaService media) : BaseViewModel
{
    public ObservableCollection<PlanRow> Plans { get; } = [];
    private Dictionary<string, StoreProduct> _products = [];

    [ObservableProperty] private bool yearly;
    [ObservableProperty] private EntitlementsDto? me;
    [ObservableProperty] private string? statusTitle;
    [ObservableProperty] private string? statusDetail;
    [ObservableProperty] private bool trialAvailable;
    [ObservableProperty] private bool billingEnabled = true;

    public bool StoreAvailable => store.IsSupported;
    public bool CanManage => store.IsSupported && Me?.Provider is PaymentProvider.GooglePlay or PaymentProvider.AppStore;

    public override Task OnAppearingAsync() => LoadAsync();

    [RelayCommand]
    private Task Refresh() => LoadAsync();

    private async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            var plans = (await api.PlansAsync()).Data ?? [];
            var me = await cache.GetAsync(refresh: true);
            if (store.IsSupported)
            {
                try
                {
                    var ids = plans.SelectMany(p => new[] { p.MonthlyProductId, p.YearlyProductId }).OfType<string>().Distinct();
                    _products = (await store.ProductsAsync(ids)).ToDictionary(p => p.ProductId);
                }
                catch (Exception)
                {
                    _products = []; // the store is unreachable: server prices are shown and buying explains why it can't
                }
            }
            Plans.Clear();
            foreach (var p in plans) Plans.Add(new PlanRow(p));
            Show(me);
        });
    }

    private void Show(EntitlementsDto? me)
    {
        Me = me;
        OnPropertyChanged(nameof(CanManage));
        if (me is null) return;
        BillingEnabled = me.BillingEnabled;
        TrialAvailable = me.TrialAvailable;
        (StatusTitle, StatusDetail) = Status(me, DateTimeOffset.Now);
        foreach (var row in Plans) Price(row);
    }

    partial void OnYearlyChanged(bool value)
    {
        foreach (var row in Plans) Price(row);
    }

    private void Price(PlanRow row)
    {
        var p = row.Dto;
        if (p.IsFree)
        {
            row.PriceText = Localizer.T("Plans_Free");
            row.PriceNote = null;
            row.CanBuy = false;
            return;
        }
        var productId = Yearly ? p.YearlyProductId : p.MonthlyProductId;
        row.ProductId = productId;
        var fallback = Money(Yearly ? p.YearlyPrice : p.MonthlyPrice, p.Currency);
        var price = productId is not null && _products.TryGetValue(productId, out var product) ? product.Price : fallback;
        row.PriceText = Localizer.T(Yearly ? "Plans_PerYear" : "Plans_PerMonth", price);
        row.PriceNote = Yearly && p.MonthlyPrice > 0 && p.YearlyPrice > 0
            ? Localizer.T("Plans_YearlySaving", SavingPercent(p.MonthlyPrice, p.YearlyPrice)) : null;
        row.CanBuy = productId is not null && !(p.IsCurrent && Me?.Period == (Yearly ? BillingPeriod.Yearly : BillingPeriod.Monthly) && !Me.IsTrial);
    }

    internal static string Money(decimal amount, string currency) =>
        $"{amount.ToString("0.00", CultureInfo.CurrentCulture)} {currency}";

    /// <summary>How much cheaper a year is than twelve months, rounded down.</summary>
    public static int SavingPercent(decimal monthly, decimal yearly) =>
        monthly <= 0 ? 0 : Math.Max(0, (int)Math.Floor(100 * (1 - yearly / (monthly * 12))));

    public static string Limits(PlanLimitsDto l)
    {
        string Part(int? v, string key) => v is { } n ? Localizer.T(key, n) : Localizer.T(key + "Unlimited");
        return string.Join(" · ", Part(l.TutorMessagesPerDay, "Plans_LimitTutor"), Part(l.TranslationsPerDay, "Plans_LimitTranslations"),
            Part(l.AiCallsPerDay, "Plans_LimitAi"));
    }

    /// <summary>The headline and detail under it for the learner's current plan.</summary>
    public static (string Title, string? Detail) Status(EntitlementsDto me, DateTimeOffset now)
    {
        if (!me.BillingEnabled) return (Localizer.T("Plans_AllFree"), null);
        string Date(DateTimeOffset? d) => d?.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture) ?? "";
        return me.Status switch
        {
            SubscriptionStatus.Trialing => (Localizer.T("Plans_StatusTrial", me.PlanName),
                Localizer.T("Plans_TrialEnds", Date(me.TrialEndsAt), Math.Max(0, (int)Math.Ceiling(((me.TrialEndsAt ?? now) - now).TotalDays)))),
            SubscriptionStatus.Active when me.RenewsOrEndsAt is null => (Localizer.T("Plans_StatusActive", me.PlanName), null),
            SubscriptionStatus.Active => (Localizer.T("Plans_StatusActive", me.PlanName),
                Localizer.T(me.AutoRenew ? "Plans_Renews" : "Plans_Ends", Date(me.RenewsOrEndsAt))),
            SubscriptionStatus.Canceled => (Localizer.T("Plans_StatusActive", me.PlanName), Localizer.T("Plans_Ends", Date(me.RenewsOrEndsAt))),
            SubscriptionStatus.GracePeriod => (Localizer.T("Plans_StatusActive", me.PlanName), Localizer.T("Plans_PaymentProblem")),
            SubscriptionStatus.Pending => (Localizer.T("Plans_StatusPending", me.PlanName), null),
            _ => (Localizer.T("Plans_StatusFree"), me.TrialAvailable ? Localizer.T("Plans_TrialOffer", me.TrialDays) : null)
        };
    }

    [RelayCommand]
    private async Task StartTrial()
    {
        await RunAsync(async () =>
        {
            var me = (await api.StartTrialAsync()).Data;
            cache.Set(me);
            Show(me);
            await dialogs.ToastAsync(Localizer.T("Plans_TrialStarted"));
        });
        await LoadAsync();
    }

    [RelayCommand]
    private async Task Buy(PlanRow row)
    {
        if (row.ProductId is not { } productId) return;
        if (!store.IsSupported)
        {
            await dialogs.AlertAsync(Localizer.T("Plans_Title"), Localizer.T("Plans_NoStore"));
            return;
        }
        await RunAsync(async () =>
        {
            var receipt = await store.PurchaseAsync(productId);
            if (receipt is null) return; // cancelled
            var me = (await api.VerifyAsync(new VerifyPurchaseRequest(receipt.Provider, receipt.ProductId, receipt.Token))).Data;
            await store.FinishAsync(receipt);
            cache.Set(me);
            Show(me);
            await dialogs.AlertAsync(Localizer.T("Plans_ThanksTitle"), Localizer.T("Plans_Thanks", me?.PlanName ?? row.Name));
        });
    }

    [RelayCommand]
    private async Task Restore()
    {
        if (!store.IsSupported)
        {
            await dialogs.AlertAsync(Localizer.T("Plans_Title"), Localizer.T("Plans_NoStore"));
            return;
        }
        await RunAsync(async () =>
        {
            var owned = await store.OwnedAsync();
            if (owned.Count == 0)
            {
                await dialogs.ToastAsync(Localizer.T("Plans_NothingToRestore"));
                return;
            }
            var me = (await api.RestoreAsync(new RestorePurchasesRequest(owned
                .Select(o => new VerifyPurchaseRequest(o.Provider, o.ProductId, o.Token)).ToList()))).Data;
            foreach (var o in owned) await store.FinishAsync(o);
            cache.Set(me);
            Show(me);
            await dialogs.ToastAsync(Localizer.T("Plans_Restored", me?.PlanName ?? ""));
        });
    }

    [RelayCommand]
    private Task Manage() => string.IsNullOrEmpty(store.ManageSubscriptionsUrl) ? Task.CompletedTask : media.OpenUrlAsync(store.ManageSubscriptionsUrl);
}
