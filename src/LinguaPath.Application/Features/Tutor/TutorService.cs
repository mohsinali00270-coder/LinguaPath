using System.Text;
using LinguaPath.Application.Common;
using LinguaPath.Application.Common.Interfaces;
using LinguaPath.Application.Features.Ai;
using LinguaPath.Application.Features.Billing;
using LinguaPath.Application.Features.Practice;
using LinguaPath.Domain.Constants;
using LinguaPath.Domain.Entities;
using LinguaPath.Shared;
using LinguaPath.Shared.Contracts.Billing;
using LinguaPath.Shared.Contracts.Tutor;
using Microsoft.EntityFrameworkCore;

namespace LinguaPath.Application.Features.Tutor;

/// <summary>The AI tutor: a talking avatar the learner designs, which chats with them and corrects their grammar and phrasing.</summary>
public interface ITutorService
{
    Task<TutorProfileDto> ProfileAsync(Guid userId, CancellationToken ct = default);
    Task<Result<TutorProfileDto>> SaveProfileAsync(Guid userId, SaveTutorProfileRequest request, CancellationToken ct = default);
    Task<TutorOptionsDto> OptionsAsync(Guid userId, CancellationToken ct = default);
    Task<Result<TutorReplyDto>> ChatAsync(Guid userId, TutorChatRequest request, CancellationToken ct = default);
    /// <summary>A spoken message: recognised in the learning language, then answered like a typed one.</summary>
    Task<Result<TutorReplyDto>> SpeakAsync(Guid userId, TutorChatRequest request, byte[] audio, CancellationToken ct = default);
}

internal sealed class TutorService(
    IApplicationDbContext db,
    IAiContentService ai,
    ISpeechAssessor speech,
    ISettingsService settings,
    IEntitlementService entitlements,
    TimeProvider clock) : ITutorService
{
    public const int MaxMessageLength = 500;
    public const int MaxNameLength = 30;

    // ------------------------------------------------------------------ profile

    public async Task<TutorProfileDto> ProfileAsync(Guid userId, CancellationToken ct = default)
    {
        var profile = await db.TutorProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == userId, ct);
        return profile is null ? DefaultProfile() : ToDto(profile);
    }

    public static TutorProfileDto DefaultProfile() =>
        new("Mia", TutorLooks.Default(), TutorPersonality.Friendly, TutorCorrection.Balanced, 1.0, true, true);

    public async Task<Result<TutorProfileDto>> SaveProfileAsync(Guid userId, SaveTutorProfileRequest request, CancellationToken ct = default)
    {
        var errors = TutorRules.Validate(request);
        if (errors.Count > 0) return Error.Validation(errors);
        if (TutorLooks.UsesPremium(request.Appearance) && !await entitlements.HasAsync(userId, PlanFeatures.TutorPremiumLooks, ct))
            return Error.Forbidden(Entitlements.PlanRequiredCode, "Some of these looks are premium. Start your free trial or upgrade to use them.");

        var profile = await db.TutorProfiles.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        if (profile is null)
        {
            profile = new TutorProfile { UserId = userId };
            db.TutorProfiles.Add(profile);
        }
        var a = request.Appearance;
        profile.Name = request.Name.Trim();
        profile.Gender = a.Gender;
        profile.SkinTone = Canonical(TutorLooks.SkinTones, a.SkinTone);
        profile.FaceShape = Canonical(TutorLooks.FaceShapes, a.FaceShape);
        profile.EyeColor = Canonical(TutorLooks.EyeColors, a.EyeColor);
        profile.HairStyle = Canonical(TutorLooks.HairStyles, a.HairStyle);
        profile.HairColor = Canonical(TutorLooks.HairColors, a.HairColor);
        profile.Outfit = Canonical(TutorLooks.Outfits, a.Outfit);
        profile.OutfitColor = Canonical(TutorLooks.OutfitColors, a.OutfitColor);
        profile.Accessory = Canonical(TutorLooks.Accessories, a.Accessory);
        profile.Background = Canonical(TutorLooks.Backgrounds, a.Background);
        profile.Personality = request.Personality;
        profile.Correction = request.Correction;
        profile.SpeechRate = Math.Round(request.SpeechRate, 2);
        profile.AutoSpeak = request.AutoSpeak;
        profile.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return ToDto(profile);
    }

    public async Task<TutorOptionsDto> OptionsAsync(Guid userId, CancellationToken ct = default)
    {
        var e = await entitlements.GetAsync(userId, ct);
        return new TutorOptionsDto(TutorLooks.SkinTones, TutorLooks.FaceShapes, TutorLooks.EyeColors, TutorLooks.HairStyles, TutorLooks.HairColors,
            TutorLooks.Outfits, TutorLooks.OutfitColors, TutorLooks.Accessories, TutorLooks.Backgrounds,
            e.Has(PlanFeatures.TutorPremiumLooks), e.Has(PlanFeatures.TutorVoice));
    }

    // ------------------------------------------------------------------ chat

    public async Task<Result<TutorReplyDto>> ChatAsync(Guid userId, TutorChatRequest request, CancellationToken ct = default)
    {
        if (await Entitlements.LockedAsync(entitlements, userId, PlanFeatures.Tutor, ct) is { } locked) return locked;
        var message = PracticeRules.CleanText(request.Message ?? "");
        if (message.Length == 0) return Error.Validation("Message", "Type or say something first.");
        if (message.Length > MaxMessageLength) return Error.Validation("Message", $"Keep messages under {MaxMessageLength} characters.");
        return await AnswerAsync(userId, request, message, null, ct);
    }

    public async Task<Result<TutorReplyDto>> SpeakAsync(Guid userId, TutorChatRequest request, byte[] audio, CancellationToken ct = default)
    {
        if (await Entitlements.LockedAsync(entitlements, userId, PlanFeatures.Tutor, ct) is { } locked) return locked;
        if (await Entitlements.LockedAsync(entitlements, userId, PlanFeatures.TutorVoice, ct) is { } voiceLocked) return voiceLocked;
        if (audio.Length == 0 || audio.Length > PracticeRules.MaxAudioBytes) return Error.Validation("Audio", "The recording is empty or too large.");
        var wav = WavAudio.ToSpeechFormat(audio);
        if (wav is null) return Error.Validation("Audio", "Send the recording as a WAV file (PCM).");
        if ((wav.Length - 44) / 2.0 / WavAudio.TargetRate > 60) return Error.Validation("Audio", "Keep the recording under 60 seconds.");

        var learner = await LearnerAsync(userId, request.LanguageId, ct);
        if (!learner.IsSuccess) return learner.Error!;
        // Check the limit before paying for speech recognition.
        var left = await MessagesLeftAsync(userId, learner.Value.TimeZone, ct);
        if (left <= 0) return LimitError();

        SpeechTranscript transcript;
        try
        {
            transcript = await speech.RecognizeAsync(wav, learner.Value.Language.SttLocale ?? learner.Value.Language.IsoCode, ct);
        }
        catch (LanguageServiceException ex)
        {
            return Error.Conflict(ex.Code, ex.Message);
        }
        var text = PracticeRules.CleanText(transcript.Text);
        if (text.Length == 0) return Error.Validation("Audio", "I couldn't hear any words. Try again a little closer to the microphone.");
        if (text.Length > MaxMessageLength) text = text[..MaxMessageLength];
        return await AnswerAsync(userId, request, text, text, ct, learner.Value, left);
    }

    private async Task<Result<TutorReplyDto>> AnswerAsync(Guid userId, TutorChatRequest request, string message, string? transcript,
        CancellationToken ct, Learner? known = null, int? knownLeft = null)
    {
        if (!Enum.IsDefined(request.Mode)) return Error.Validation("Mode", "Choose what to practise.");
        Learner learner;
        if (known is not null) learner = known;
        else
        {
            var found = await LearnerAsync(userId, request.LanguageId, ct);
            if (!found.IsSuccess) return found.Error!;
            learner = found.Value;
        }
        var left = knownLeft ?? await MessagesLeftAsync(userId, learner.TimeZone, ct);
        if (left <= 0) return LimitError();

        var profile = await ProfileAsync(userId, ct);
        var turns = await settings.GetIntAsync(SettingKeys.TutorHistoryTurns, 12, ct);
        var topic = string.IsNullOrWhiteSpace(request.Topic) ? TutorRules.DefaultTopic(request.Mode) : Safe(Clip(request.Topic.Trim(), 100));
        var values = new Dictionary<string, string?>
        {
            ["tutorName"] = Safe(profile.Name),
            ["personality"] = TutorRules.Describe(profile.Personality),
            ["language"] = learner.Language.Name,
            ["level"] = learner.Level.ToString(),
            ["nativeLanguage"] = learner.Native,
            ["mode"] = request.Mode.ToString(),
            ["modeGuide"] = TutorRules.ModeGuide(request.Mode),
            ["topic"] = topic,
            ["correction"] = profile.Correction.ToString(),
            ["correctionGuide"] = TutorRules.CorrectionGuide(profile.Correction),
            ["history"] = TutorRules.History(request.History, turns, profile.Name),
            ["message"] = Safe(message)
        };
        var outcome = await ai.TutorAsync(values, new AiCallContext(userId, null), ct);
        if (!outcome.IsSuccess)
            return outcome.Error!.Code.StartsWith("ai_", StringComparison.Ordinal)
                ? Error.Conflict("ai_unavailable", "Your tutor isn't available right now. Please try again in a moment.")
                : outcome.Error!;

        var r = outcome.Value.Value;
        var corrections = TutorRules.CleanCorrections(r.Corrections, message);
        var phrases = r.BetterPhrases.Where(p => !string.IsNullOrWhiteSpace(p.Phrase)).Take(3)
            .Select(p => new TutorPhraseDto(p.Phrase.Trim(), p.Meaning?.Trim() ?? "")).ToList();
        return new TutorReplyDto(r.Reply.Trim(), transcript, corrections, phrases, string.IsNullOrWhiteSpace(r.Tip) ? null : r.Tip.Trim(),
            TutorRules.ParseMood(r.Mood, corrections.Count), left - 1, outcome.Value.Model == AiProviders.OfflineModel);
    }

    // ------------------------------------------------------------------ helpers

    private sealed record Learner(Language Language, CefrLevel Level, string Native, string TimeZone);

    private async Task<Result<Learner>> LearnerAsync(Guid userId, int? languageId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.TimeZone, Native = u.NativeLanguage != null ? u.NativeLanguage.Name : null })
            .FirstOrDefaultAsync(ct);
        if (user is null) return Error.NotFound("Account");
        var courses = await db.LearnerCourses.AsNoTracking()
            .Where(c => c.UserId == userId && c.Status != LearnerCourseStatus.Cancelled)
            .OrderByDescending(c => c.Status == LearnerCourseStatus.Active).ThenByDescending(c => c.CreatedAt)
            .Select(c => new { c.LanguageId, c.CurrentLevel }).ToListAsync(ct);
        var id = languageId ?? courses.Select(c => (int?)c.LanguageId).FirstOrDefault();
        if (id is null) return Error.Conflict("no_language", "Pick a language to practise with your tutor first.");
        var language = await db.Languages.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id && l.Status == LanguageStatus.Published, ct);
        if (language is null) return Error.NotFound("Language");
        var level = courses.Where(c => c.LanguageId == language.Id).Select(c => (CefrLevel?)c.CurrentLevel).FirstOrDefault() ?? language.MinLevel;
        return new Learner(language, level, user.Native ?? "English", user.TimeZone);
    }

    /// <summary>Tutor messages left today: the Tutor.MessagesPerDay setting, lowered by the learner's plan. Counted from successful AI calls.</summary>
    private async Task<int> MessagesLeftAsync(Guid userId, string timeZone, CancellationToken ct)
    {
        var limit = await entitlements.DailyLimitAsync(userId, LimitKind.TutorMessages,
            await settings.GetIntAsync(SettingKeys.TutorMessagesPerDay, 100, ct), ct);
        var dayStart = PracticeRules.DayStartUtc(clock.GetUtcNow(), timeZone);
        var used = await db.AiUsageLogs.CountAsync(l => l.UserId == userId && l.Feature == AiFeature.Tutor && l.Status == AiCallStatus.Success
                                                        && l.CreatedAt >= dayStart, ct);
        return limit - used;
    }

    private static Error LimitError() =>
        Error.TooManyRequests("tutor_limit", "You've used today's tutor messages. Upgrade your plan for more, or come back tomorrow!");

    private static string Canonical(IReadOnlyList<TutorOptionDto> list, string id) => TutorLooks.Find(list, id)!.Id;
    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
    private static string Safe(string s) => s.Replace("<<<", "").Replace(">>>", "");

    private static TutorProfileDto ToDto(TutorProfile p) =>
        new(p.Name, new TutorAppearanceDto(p.Gender, p.SkinTone, p.FaceShape, p.EyeColor, p.HairStyle, p.HairColor, p.Outfit, p.OutfitColor,
            p.Accessory, p.Background), p.Personality, p.Correction, p.SpeechRate, p.AutoSpeak, false);
}

/// <summary>Tutor rules that don't need the database, kept apart so they can be tested on their own.</summary>
public static class TutorRules
{
    public static Dictionary<string, string[]> Validate(SaveTutorProfileRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > TutorService.MaxNameLength || name.Any(char.IsControl) || name.Contains('<') || name.Contains('>'))
            errors["Name"] = [$"Give your tutor a name (1-{TutorService.MaxNameLength} characters)."];
        if (request.Appearance is null)
        {
            errors["Appearance"] = ["Choose how your tutor looks."];
            return errors;
        }
        if (!Enum.IsDefined(request.Appearance.Gender)) errors["Gender"] = ["Choose female, male or neutral."];
        foreach (var (field, value, list) in TutorLooks.Parts(request.Appearance))
            if (TutorLooks.Find(list, value) is null) errors[field] = ["Choose one of the options."];
        if (!Enum.IsDefined(request.Personality)) errors["Personality"] = ["Choose a personality."];
        if (!Enum.IsDefined(request.Correction)) errors["Correction"] = ["Choose how much to correct."];
        if (double.IsNaN(request.SpeechRate) || request.SpeechRate is < 0.5 or > 1.5) errors["SpeechRate"] = ["Speed must be between 0.5 and 1.5."];
        return errors;
    }

    public static string DefaultTopic(TutorMode mode) => mode switch
    {
        TutorMode.Grammar => "the grammar the learner is using",
        TutorMode.Phrases => "everyday situations",
        TutorMode.RolePlay => "ordering food at a café (the tutor is the waiter)",
        TutorMode.Pronunciation => "short everyday sentences",
        _ => "the learner's day and interests"
    };

    public static string ModeGuide(TutorMode mode) => mode switch
    {
        TutorMode.Grammar => "Focus on grammar: after replying, explain one rule the learner needs and ask them to write a new sentence using it.",
        TutorMode.Phrases => "Focus on useful phrases: teach natural expressions for the topic and ask the learner to use one in a sentence.",
        TutorMode.RolePlay => "Role-play: stay in character for the scene in the topic, react naturally and keep the scene moving.",
        TutorMode.Pronunciation => "Pronunciation: give the learner one short sentence to say aloud next, and comment on words that look misheard (the message is speech recognised from their voice).",
        _ => "Free conversation: chat naturally like a friend and keep the learner talking."
    };

    public static string CorrectionGuide(TutorCorrection level) => level switch
    {
        TutorCorrection.Gentle => "Only list mistakes that change the meaning or make the sentence hard to understand; ignore small slips.",
        TutorCorrection.Strict => "List every mistake, including small ones (articles, prepositions, punctuation) and unnatural word choices.",
        _ => "List clear grammar and word-choice mistakes; ignore punctuation."
    };

    public static string Describe(TutorPersonality p) => p switch
    {
        TutorPersonality.Patient => "patient and calm, explains slowly and simply",
        TutorPersonality.Energetic => "energetic and enthusiastic, celebrates progress",
        TutorPersonality.Formal => "polite and professional, like a teacher",
        TutorPersonality.Funny => "light-hearted, uses gentle humour",
        _ => "warm and friendly, like a supportive friend"
    };

    public static string History(IEnumerable<TutorTurnDto>? turns, int keep, string tutorName)
    {
        var history = new StringBuilder();
        foreach (var turn in (turns ?? []).Where(t => !string.IsNullOrWhiteSpace(t.Text)).TakeLast(Math.Max(0, keep)))
        {
            var text = turn.Text.Length > TutorService.MaxMessageLength ? turn.Text[..TutorService.MaxMessageLength] : turn.Text;
            history.Append(string.Equals(turn.Role, "learner", StringComparison.OrdinalIgnoreCase) ? "Learner: " : "Tutor: ")
                .AppendLine(text.Replace("<<<", "").Replace(">>>", "").ReplaceLineEndings(" "));
        }
        return history.Length == 0 ? "(new conversation)" : history.ToString().TrimEnd();
    }

    /// <summary>Drops empty or no-op corrections (models sometimes "correct" a sentence by repeating it) and duplicates.</summary>
    public static IReadOnlyList<TutorCorrectionDto> CleanCorrections(IEnumerable<AiTutorCorrection>? corrections, string message) =>
        (corrections ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c.Original) && !string.IsNullOrWhiteSpace(c.Corrected))
            .Where(c => !string.Equals(c.Original.Trim().TrimEnd('.', '!', '?'), c.Corrected.Trim().TrimEnd('.', '!', '?'), StringComparison.Ordinal))
            .DistinctBy(c => c.Original.Trim())
            .Take(10)
            .Select(c => new TutorCorrectionDto(c.Original.Trim(), c.Corrected.Trim(), c.Explanation?.Trim() ?? ""))
            .ToList();

    public static TutorMood ParseMood(string? mood, int corrections) =>
        Enum.TryParse<TutorMood>(mood?.Trim(), true, out var m) && Enum.IsDefined(m) ? m
        : corrections > 0 ? TutorMood.Encouraging : TutorMood.Happy;
}
