namespace LinguaPath.Shared.Contracts.Tutor;

// ------------------------------------------------------------------ AI tutor: a talking avatar the learner designs

public enum TutorGender { Female = 1, Male = 2, Neutral = 3 }

/// <summary>How the tutor talks.</summary>
public enum TutorPersonality { Friendly = 1, Patient = 2, Energetic = 3, Formal = 4, Funny = 5 }

/// <summary>How many mistakes the tutor points out.</summary>
public enum TutorCorrection
{
    /// <summary>Only mistakes that change the meaning.</summary>
    Gentle = 1,
    /// <summary>Clear grammar and word-choice mistakes.</summary>
    Balanced = 2,
    /// <summary>Every mistake, including small ones and unnatural phrasing.</summary>
    Strict = 3
}

/// <summary>What a tutor session practises.</summary>
public enum TutorMode
{
    FreeTalk = 1,
    /// <summary>Short grammar explanations and drills, built around the learner's own sentences.</summary>
    Grammar = 2,
    /// <summary>Useful, natural phrases for a situation.</summary>
    Phrases = 3,
    /// <summary>The tutor plays a role (waiter, shop assistant, interviewer…) in a scene.</summary>
    RolePlay = 4,
    /// <summary>The tutor gives sentences to say aloud and comments on what was heard.</summary>
    Pronunciation = 5
}

/// <summary>Expression for the avatar's face with each reply.</summary>
public enum TutorMood { Happy = 1, Thinking = 2, Encouraging = 3, Surprised = 4, Proud = 5 }

/// <summary>What the tutor looks like. Each value is an id from <see cref="TutorLooks"/>.</summary>
public record TutorAppearanceDto(
    TutorGender Gender,
    string SkinTone,
    string FaceShape,
    string EyeColor,
    string HairStyle,
    string HairColor,
    string Outfit,
    string OutfitColor,
    string Accessory,
    string Background);

public record TutorProfileDto(
    string Name,
    TutorAppearanceDto Appearance,
    TutorPersonality Personality,
    TutorCorrection Correction,
    /// <summary>Read-aloud speed, 0.5 (slow) to 1.5 (fast).</summary>
    double SpeechRate,
    bool AutoSpeak,
    bool IsDefault);

public record SaveTutorProfileRequest(
    string Name,
    TutorAppearanceDto Appearance,
    TutorPersonality Personality,
    TutorCorrection Correction,
    double SpeechRate,
    bool AutoSpeak);

public record TutorOptionDto(string Id, string Label, string? Color, bool Premium);

/// <summary>Everything the look editor can offer, and whether the learner's plan unlocks premium looks.</summary>
public record TutorOptionsDto(
    IReadOnlyList<TutorOptionDto> SkinTones,
    IReadOnlyList<TutorOptionDto> FaceShapes,
    IReadOnlyList<TutorOptionDto> EyeColors,
    IReadOnlyList<TutorOptionDto> HairStyles,
    IReadOnlyList<TutorOptionDto> HairColors,
    IReadOnlyList<TutorOptionDto> Outfits,
    IReadOnlyList<TutorOptionDto> OutfitColors,
    IReadOnlyList<TutorOptionDto> Accessories,
    IReadOnlyList<TutorOptionDto> Backgrounds,
    bool PremiumLooksUnlocked,
    bool VoiceUnlocked);

public record TutorTurnDto(string Role, string Text);

public record TutorChatRequest(int? LanguageId, TutorMode Mode, string? Topic, List<TutorTurnDto>? History, string Message);

public record TutorCorrectionDto(string Original, string Corrected, string Explanation);

public record TutorPhraseDto(string Phrase, string Meaning);

/// <summary>One tutor reply.</summary>
/// <param name="Transcript">What speech recognition heard, for a spoken message.</param>
/// <param name="Corrections">Mistakes in the learner's message, in the order they appear.</param>
/// <param name="BetterPhrases">More natural ways to say what the learner meant.</param>
/// <param name="Tip">One short tip (grammar rule, word usage), in the learner's native language.</param>
public record TutorReplyDto(
    string Reply,
    string? Transcript,
    IReadOnlyList<TutorCorrectionDto> Corrections,
    IReadOnlyList<TutorPhraseDto> BetterPhrases,
    string? Tip,
    TutorMood Mood,
    int RemainingToday,
    bool IsSample);

/// <summary>
/// The look catalogue, shared by the API (validation, premium gating) and the app (drawing the avatar).
/// Colours are hex; shapes are drawn by the app from the ids.
/// </summary>
public static class TutorLooks
{
    public static readonly IReadOnlyList<TutorOptionDto> SkinTones =
    [
        new("porcelain", "Porcelain", "#F9E0D0", false), new("light", "Light", "#F1C7A6", false), new("medium", "Medium", "#D9A07A", false),
        new("tan", "Tan", "#B97D55", false), new("brown", "Brown", "#8D5A3B", false), new("deep", "Deep", "#5E3B28", false)
    ];

    public static readonly IReadOnlyList<TutorOptionDto> FaceShapes =
    [
        new("oval", "Oval", null, false), new("round", "Round", null, false), new("square", "Square", null, false), new("heart", "Heart", null, true)
    ];

    public static readonly IReadOnlyList<TutorOptionDto> EyeColors =
    [
        new("brown", "Brown", "#5B3A1E", false), new("hazel", "Hazel", "#8E6B3A", false), new("green", "Green", "#4E7D4A", false),
        new("blue", "Blue", "#3C6FA8", false), new("grey", "Grey", "#6C7A86", false), new("violet", "Violet", "#7A4FA3", true)
    ];

    public static readonly IReadOnlyList<TutorOptionDto> HairStyles =
    [
        new("short", "Short", null, false), new("long", "Long", null, false), new("bob", "Bob", null, false), new("curly", "Curly", null, false),
        new("bun", "Bun", null, false), new("buzz", "Buzz cut", null, false), new("bald", "Bald", null, false), new("hijab", "Hijab", null, false),
        new("ponytail", "Ponytail", null, true), new("afro", "Afro", null, true), new("mohawk", "Mohawk", null, true)
    ];

    public static readonly IReadOnlyList<TutorOptionDto> HairColors =
    [
        new("black", "Black", "#1F1A17", false), new("dark-brown", "Dark brown", "#3B2416", false), new("brown", "Brown", "#6A4329", false),
        new("blonde", "Blonde", "#D8B46A", false), new("red", "Red", "#A2432A", false), new("grey", "Grey", "#A8A8A8", false),
        new("blue", "Blue", "#3F6FD8", true), new("pink", "Pink", "#E77BB0", true), new("purple", "Purple", "#7D4FC4", true)
    ];

    public static readonly IReadOnlyList<TutorOptionDto> Outfits =
    [
        new("tshirt", "T-shirt", null, false), new("shirt", "Shirt and collar", null, false), new("hoodie", "Hoodie", null, false),
        new("sweater", "Sweater", null, false), new("dress", "Dress", null, false), new("suit", "Suit and tie", null, true),
        new("blazer", "Blazer", null, true), new("traditional", "Traditional", null, true)
    ];

    public static readonly IReadOnlyList<TutorOptionDto> OutfitColors =
    [
        new("navy", "Navy", "#24365C", false), new("teal", "Teal", "#1C8C86", false), new("red", "Red", "#C0392B", false),
        new("green", "Green", "#2E8B57", false), new("grey", "Grey", "#6B7280", false), new("white", "White", "#F3F4F6", false),
        new("black", "Black", "#1F2937", false), new("gold", "Gold", "#C9A227", true), new("lilac", "Lilac", "#B794F4", true)
    ];

    public static readonly IReadOnlyList<TutorOptionDto> Accessories =
    [
        new("none", "None", null, false), new("glasses", "Glasses", null, false), new("earrings", "Earrings", null, false),
        new("headphones", "Headphones", null, true), new("cap", "Cap", null, true), new("sunglasses", "Sunglasses", null, true)
    ];

    public static readonly IReadOnlyList<TutorOptionDto> Backgrounds =
    [
        new("sky", "Sky", "#DCEBFF", false), new("mint", "Mint", "#D7F5EA", false), new("sand", "Sand", "#F6EBD9", false),
        new("night", "Night", "#1E2A47", true), new("sunset", "Sunset", "#FFD3B5", true)
    ];

    public static TutorAppearanceDto Default(TutorGender gender = TutorGender.Female) => gender switch
    {
        TutorGender.Male => new(TutorGender.Male, "medium", "square", "brown", "short", "dark-brown", "shirt", "navy", "none", "sky"),
        TutorGender.Neutral => new(TutorGender.Neutral, "tan", "oval", "hazel", "bob", "black", "sweater", "teal", "glasses", "mint"),
        _ => new(TutorGender.Female, "light", "oval", "brown", "long", "brown", "sweater", "teal", "none", "sky")
    };

    public static TutorOptionDto? Find(IReadOnlyList<TutorOptionDto> list, string? id) =>
        list.FirstOrDefault(o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Each part of a look with the list it comes from, for validation.</summary>
    public static IEnumerable<(string Field, string Value, IReadOnlyList<TutorOptionDto> List)> Parts(TutorAppearanceDto a) =>
    [
        ("SkinTone", a.SkinTone, SkinTones), ("FaceShape", a.FaceShape, FaceShapes), ("EyeColor", a.EyeColor, EyeColors),
        ("HairStyle", a.HairStyle, HairStyles), ("HairColor", a.HairColor, HairColors), ("Outfit", a.Outfit, Outfits),
        ("OutfitColor", a.OutfitColor, OutfitColors), ("Accessory", a.Accessory, Accessories), ("Background", a.Background, Backgrounds)
    ];

    /// <summary>True when the look uses any premium option.</summary>
    public static bool UsesPremium(TutorAppearanceDto a) => Parts(a).Any(p => Find(p.List, p.Value)?.Premium == true);
}
