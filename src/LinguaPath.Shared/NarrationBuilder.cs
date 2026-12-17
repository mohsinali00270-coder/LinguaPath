using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LinguaPath.Shared.Contracts.Narration;
using LinguaPath.Shared.Contracts.Tutor;

namespace LinguaPath.Shared;

/// <summary>
/// Turns a lesson (HTML body, examples, vocabulary) or a story into presenter scenes. Plain rules, no AI and no media files: it runs
/// in milliseconds when a lesson is seeded or saved, and the app can run the same code on an offline copy.
/// </summary>
public static partial class NarrationBuilder
{
    /// <summary>Bump when the rules change, so stored narrations are rebuilt on next use.</summary>
    public const int Version = 1;
    public const int MaxScenes = 240;
    public const int MaxSceneChars = 260;
    public const int MaxWordScenes = 12;

    public static NarrationDto Build(string title, string? body, IEnumerable<(string Text, string? Translation)>? examples = null,
        IEnumerable<(string Word, string Meaning)>? words = null, PresenterDto? presenter = null, string? videoUrl = null,
        string? videoPosterUrl = null, int seed = 0)
    {
        var exampleList = examples?.ToList() ?? [];
        var wordList = words?.ToList() ?? [];
        var scenes = Scenes(title, body, exampleList, wordList);
        var count = scenes.Sum(s => WordCount(s.Text));
        return new NarrationDto(Version, HashOf(title, body, exampleList, wordList), title.Trim(), scenes, presenter ?? DefaultPresenter(seed),
            videoUrl, videoPosterUrl, count, EstimateSeconds(count, scenes.Count));
    }

    /// <summary>Changes when anything the scenes are made from changes (or the rules do).</summary>
    public static string HashOf(string title, string? body, IEnumerable<(string Text, string? Translation)>? examples = null,
        IEnumerable<(string Word, string Meaning)>? words = null)
    {
        var sb = new StringBuilder().Append(Version).Append('\u001f').Append(title).Append('\u001f').Append(body);
        foreach (var (text, translation) in examples ?? []) sb.Append('\u001e').Append(text).Append('\u001f').Append(translation);
        foreach (var (word, meaning) in words ?? []) sb.Append('\u001d').Append(word).Append('\u001f').Append(meaning);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..20];
    }

    public static int EstimateSeconds(int words, int scenes) => (int)Math.Ceiling(words / 2.4 + scenes * 0.6);

    /// <summary>Two presenters (one for each half of a dialogue), varied by <paramref name="seed"/> so lessons don't all look alike.</summary>
    public static PresenterDto DefaultPresenter(int seed = 0)
    {
        string[] colors = ["teal", "navy", "green", "red", "grey"];
        string[] backgrounds = ["sky", "mint", "sand"];
        var color = colors[Math.Abs(seed) % colors.Length];
        var background = backgrounds[Math.Abs(seed / colors.Length) % backgrounds.Length];
        var female = TutorLooks.Default(TutorGender.Female) with { OutfitColor = color, Background = background };
        var male = TutorLooks.Default(TutorGender.Male) with { OutfitColor = colors[(Math.Abs(seed) + 2) % colors.Length], Background = background };
        return seed % 2 == 0 ? new PresenterDto("Mia", female, "Leo", male) : new PresenterDto("Leo", male, "Mia", female);
    }

    // ------------------------------------------------------------------ scenes

    private enum Block { Heading, Paragraph, Tip, Table }

    private sealed record Line(Block Block, string Text, string? Name, string? Said);

    public static IReadOnlyList<NarrationSceneDto> Scenes(string title, string? body, IReadOnlyList<(string Text, string? Translation)>? examples = null,
        IReadOnlyList<(string Word, string Meaning)>? words = null)
    {
        var scenes = new List<NarrationSceneDto>();
        if (!string.IsNullOrWhiteSpace(title)) scenes.Add(Scene(SceneKind.Title, Clip(Clean(title), MaxSceneChars), null, 0, null, TutorMood.Happy));

        var lines = Lines(body);
        var dialogue = DialogueLines(lines);
        var speakers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lines.Count && scenes.Count < MaxScenes; i++)
        {
            var line = lines[i];
            if (dialogue.Contains(i))
            {
                if (!speakers.TryGetValue(line.Name!, out var who)) speakers[line.Name!] = who = speakers.Count % 2 + 1;
                foreach (var chunk in Chunks(line.Said!))
                    scenes.Add(Scene(SceneKind.Dialogue, chunk, null, who, line.Name, MoodOf(chunk, TutorMood.Happy)));
                continue;
            }

            switch (line.Block)
            {
                case Block.Heading:
                    scenes.Add(Scene(SceneKind.Heading, Clip(line.Text, MaxSceneChars), null, 0, null, TutorMood.Happy));
                    break;
                case Block.Table:
                    scenes.Add(Scene(SceneKind.Table, Clip(line.Text, MaxSceneChars), null, 0, null, TutorMood.Encouraging));
                    break;
                default:
                    var kind = line.Block == Block.Tip || line.Name is { } n && TipWords.Contains(n) ? SceneKind.Tip : SceneKind.Paragraph;
                    var text = kind == SceneKind.Tip && line.Said is not null ? line.Said : line.Text;
                    var n2 = 0;
                    foreach (var chunk in Chunks(text))
                        scenes.Add(Scene(kind, chunk, null, 0, null,
                            kind == SceneKind.Tip ? TutorMood.Thinking : MoodOf(chunk, n2++ % 3 == 2 ? TutorMood.Encouraging : TutorMood.Happy)));
                    break;
            }
        }

        foreach (var (text, translation) in examples ?? [])
        {
            if (scenes.Count >= MaxScenes) break;
            if (string.IsNullOrWhiteSpace(text)) continue;
            scenes.Add(Scene(SceneKind.Example, Clip(Clean(text), MaxSceneChars), Blank(translation), 0, null, TutorMood.Encouraging));
        }

        foreach (var (word, meaning) in (words ?? []).Take(MaxWordScenes))
        {
            if (scenes.Count >= MaxScenes) break;
            if (string.IsNullOrWhiteSpace(word)) continue;
            scenes.Add(Scene(SceneKind.Word, Clip(Clean(word), 80), Blank(meaning), 0, null, TutorMood.Encouraging));
        }

        // The presenter looks proud at the end of the lesson.
        if (scenes.Count > 1) scenes[^1] = scenes[^1] with { Mood = TutorMood.Proud };
        return scenes;
    }

    private static NarrationSceneDto Scene(SceneKind kind, string text, string? translation, int speaker, string? name, TutorMood mood) =>
        new(kind, text, translation, speaker, name, mood, IconFor(text, kind));

    /// <summary>The body as headings, paragraphs, tips and table rows. HTML with no block tags (or plain text) is split on line breaks.</summary>
    private static List<Line> Lines(string? body)
    {
        var lines = new List<Line>();
        if (string.IsNullOrWhiteSpace(body)) return lines;

        var matched = 0;
        if (body.Contains('<'))
        {
            foreach (Match m in BlockRegex().Matches(body))
            {
                matched += m.Length;
                var tag = m.Groups[1].Value.ToLowerInvariant();
                var inner = m.Groups[2].Value;
                if (tag == "tr")
                {
                    var cells = CellRegex().Matches(inner).Select(c => Clean(c.Groups[1].Value)).Where(c => c.Length > 0).ToList();
                    if (cells.Count > 0) lines.Add(new Line(Block.Table, string.Join(" — ", cells), null, null));
                    continue;
                }

                var block = tag[0] == 'h' && tag.Length == 2 ? Block.Heading : tag == "blockquote" ? Block.Tip : Block.Paragraph;
                foreach (var part in BreakRegex().Split(inner))
                    AddLine(lines, block, Clean(part));
            }
        }

        // Plain text (stories, posts) or HTML that is mostly outside block tags.
        if (matched < body.Length / 3)
        {
            lines.Clear();
            var plain = TagRegex().Replace(BreakRegex().Replace(body, "\n"), " ");
            foreach (var part in plain.Split('\n')) AddLine(lines, Block.Paragraph, Clean(part));
        }
        return lines;
    }

    private static void AddLine(List<Line> lines, Block block, string text)
    {
        if (text.Length == 0) return;
        var m = block == Block.Heading ? null : SpeakerRegex().Match(text);
        lines.Add(m is { Success: true }
            ? new Line(block, text, m.Groups["name"].Value.Trim(), m.Groups["text"].Value.Trim())
            : new Line(block, text, null, null));
    }

    /// <summary>"Ana: Hola" lines count as a dialogue only in runs of two or more lines with at least two different speakers.</summary>
    private static HashSet<int> DialogueLines(List<Line> lines)
    {
        var result = new HashSet<int>();
        var i = 0;
        while (i < lines.Count)
        {
            if (lines[i].Name is null || TipWords.Contains(lines[i].Name!)) { i++; continue; }
            var start = i;
            while (i < lines.Count && lines[i].Name is { } name && !TipWords.Contains(name)) i++;
            var run = lines.Skip(start).Take(i - start).ToList();
            if (run.Count >= 2 && run.Select(l => l.Name!).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2)
                for (var k = start; k < i; k++) result.Add(k);
        }
        return result;
    }

    /// <summary>Sentences grouped into short scenes, so each one fits the board and the presenter pauses naturally.</summary>
    public static IEnumerable<string> Chunks(string text)
    {
        var current = new StringBuilder();
        foreach (var raw in SentenceRegex().Split(text))
        {
            var sentence = raw.Trim();
            if (sentence.Length == 0) continue;
            foreach (var piece in sentence.Length <= MaxSceneChars ? [sentence] : SplitLong(sentence))
            {
                if (current.Length > 0 && current.Length + 1 + piece.Length > MaxSceneChars)
                {
                    yield return current.ToString();
                    current.Clear();
                }
                if (current.Length > 0) current.Append(' ');
                current.Append(piece);
            }
        }
        if (current.Length > 0) yield return current.ToString();
    }

    private static IEnumerable<string> SplitLong(string sentence)
    {
        var rest = sentence;
        while (rest.Length > MaxSceneChars)
        {
            var cut = rest.LastIndexOfAny([',', ';', ':', '،', '、', '，'], MaxSceneChars - 1);
            if (cut < MaxSceneChars / 3) cut = rest.LastIndexOf(' ', MaxSceneChars - 1);
            if (cut < MaxSceneChars / 3) cut = MaxSceneChars - 1;
            yield return rest[..(cut + 1)].Trim();
            rest = rest[(cut + 1)..].Trim();
        }
        if (rest.Length > 0) yield return rest;
    }

    public static TutorMood MoodOf(string text, TutorMood fallback)
    {
        var t = text.TrimEnd(' ', '"', '\'', '»', '”', ')');
        if (t.EndsWith('?') || t.EndsWith('؟') || t.EndsWith('？')) return TutorMood.Thinking;
        if (t.EndsWith('!') || t.EndsWith('！')) return TutorMood.Surprised;
        return fallback;
    }

    // ------------------------------------------------------------------ pictures

    /// <summary>An emoji for the scene: one already in the text, else a keyword (several languages), else one for the kind of scene.</summary>
    public static string IconFor(string text, SceneKind kind)
    {
        foreach (var rune in text.EnumerateRunes())
            if (rune.Value is >= 0x1F300 and <= 0x1FAFF or >= 0x2600 and <= 0x27BF) return rune.ToString();

        foreach (Match w in WordRegex().Matches(text))
            if (Keywords.TryGetValue(w.Value.ToLowerInvariant(), out var icon)) return icon;

        return kind switch
        {
            SceneKind.Title => "🎬",
            SceneKind.Heading => "📌",
            SceneKind.Example => "✏️",
            SceneKind.Dialogue => "🗣️",
            SceneKind.Word => "🔤",
            SceneKind.Tip => "💡",
            SceneKind.Table => "📋",
            _ => "💬"
        };
    }

    private static readonly HashSet<string> TipWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "tip", "note", "remember", "hint", "important", "careful", "example", "rule", "nota", "consejo", "ojo", "recuerda", "ejemplo",
        "astuce", "remarque", "attention", "exemple", "hinweis", "tipp", "beispiel", "achtung", "suggerimento", "esempio", "dica", "exemplo"
    };

    private static readonly Dictionary<string, string> Keywords = BuildKeywords();

    private static Dictionary<string, string> BuildKeywords()
    {
        var groups = new (string Icon, string Words)[]
        {
            ("👋", "hello hi greet greeting greetings goodbye bye hola adiós adios saludo saludos bonjour salut revoir hallo tschüss ciao olá ola"),
            ("🍎", "food eat eating apple fruit comida comer fruta manzana nourriture manger pomme essen apfel cibo mangiare"),
            ("☕", "coffee tea café cafe té thé kaffee tee caffè"),
            ("🍽️", "restaurant menu dinner lunch breakfast waiter cena almuerzo desayuno camarero dîner déjeuner abendessen frühstück"),
            ("🛒", "shop shopping market buy price supermarket tienda mercado comprar precio magasin acheter prix marché einkaufen kaufen preis"),
            ("💶", "money pay euro dollar cash bank dinero pagar banco argent payer geld bezahlen soldi"),
            ("✈️", "travel trip airport plane flight viaje viajar aeropuerto avión vuelo voyage aéroport avion vol reise flughafen flugzeug viaggio"),
            ("🚆", "train station metro subway bus tren estación autobús gare métro zug bahnhof"),
            ("🏨", "hotel room reservation habitación reserva chambre zimmer"),
            ("🗺️", "map directions street left right city ciudad calle izquierda derecha mapa ville rue gauche droite stadt straße links rechts"),
            ("🏠", "home house family casa hogar familia maison famille haus familie"),
            ("👨‍👩‍👧", "mother father brother sister parents children madre padre hermano hermana padres hijos mère père frère sœur mutter vater bruder schwester"),
            ("💼", "work job office business meeting trabajo oficina negocio reunión travail bureau réunion arbeit büro besprechung lavoro"),
            ("🏫", "school class teacher student lesson escuela clase profesor estudiante lección école classe professeur élève schule lehrer"),
            ("📚", "book books read reading library libro libros leer biblioteca livre lire bibliothèque buch lesen"),
            ("✍️", "write writing letter escribir carta écrire lettre schreiben brief"),
            ("🕒", "time hour hours clock minute minutes o'clock hora horas reloj minuto heure heures uhr stunde minuten"),
            ("📅", "day days week month year calendar monday tuesday wednesday thursday friday saturday sunday día semana mes año lunes martes miércoles jueves viernes sábado domingo jour semaine mois année lundi tag woche monat jahr"),
            ("🌦️", "weather rain sun sunny cold hot snow tiempo lluvia sol frío calor nieve météo pluie soleil froid chaud neige wetter regen sonne kalt"),
            ("🎨", "color colour colors red blue green yellow color colores rojo azul verde amarillo couleur rouge bleu vert jaune farbe rot blau grün"),
            ("🔢", "number numbers count one two three número números uno dos tres nombre nombres un deux trois zahl zahlen eins zwei drei"),
            ("⚽", "sport sports football soccer play game deporte fútbol jugar juego sport foot jouer spiel spielen fußball"),
            ("🎵", "music song sing listen música canción cantar escuchar musique chanson chanter écouter musik lied singen hören"),
            ("🩺", "doctor hospital sick health ill medicine médico hospital enfermo salud médecin malade santé arzt krank gesundheit"),
            ("👕", "clothes shirt dress wear ropa camisa vestido llevar vêtements chemise robe kleidung hemd kleid"),
            ("🐶", "dog cat animal animals pet perro gato animal mascota chien chat hund katze tier"),
            ("❤️", "love like heart friend friends amor gustar corazón amigo amigos amour aimer cœur ami amis liebe lieben herz freund"),
            ("😊", "happy feel feelings emotion sad angry feliz triste enfadado sentir heureux triste content glücklich traurig"),
            ("📞", "phone call telephone teléfono llamar llamada téléphone appeler telefon anrufen"),
            ("🎉", "party birthday celebrate fiesta cumpleaños celebrar fête anniversaire party geburtstag feiern"),
            ("❓", "question questions ask pregunta preguntas preguntar question questions demander frage fragen"),
            ("🌍", "country countries language languages world país países idioma idiomas mundo pays langue langues monde land sprache sprachen welt"),
            ("🏖️", "beach holiday holidays vacation sea playa vacaciones mar plage vacances mer strand urlaub meer"),
            ("🚗", "car drive driving coche conducir carro voiture conduire auto fahren")
        };

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (icon, list) in groups)
            foreach (var word in list.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                map.TryAdd(word.ToLowerInvariant(), icon);
        return map;
    }

    // ------------------------------------------------------------------ text helpers

    public static string Clean(string html)
    {
        var text = WebUtility.HtmlDecode(TagRegex().Replace(html, " "));
        return SpaceRegex().Replace(text, " ").Trim();
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : Clean(s);

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    public static int WordCount(string text)
    {
        var words = WordRegex().Count(text);
        // Scripts without spaces (Chinese, Japanese): about two characters a word.
        var cjk = text.Count(c => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.OtherLetter && c >= 0x3040);
        return Math.Max(words, cjk / 2);
    }

    [GeneratedRegex(@"<(h[1-6]|p|li|blockquote|tr|pre|dd|dt)\b[^>]*>(.*?)</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BlockRegex();

    [GeneratedRegex(@"<t[dh]\b[^>]*>(.*?)</t[dh]\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CellRegex();

    [GeneratedRegex(@"<br\s*/?>|</div\s*>|\r?\n", RegexOptions.IgnoreCase)]
    private static partial Regex BreakRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();

    [GeneratedRegex(@"(?<=[.!?؟।…])\s+|(?<=[。！？])")]
    private static partial Regex SentenceRegex();

    [GeneratedRegex(@"^\s*(?:[-–—•*]\s*)?(?<name>\p{L}[\p{L}\p{M} .'’-]{0,23}?)\s*[:：]\s+(?<text>\S.*)$", RegexOptions.Singleline)]
    private static partial Regex SpeakerRegex();

    [GeneratedRegex(@"[\p{L}\p{M}'’]+")]
    private static partial Regex WordRegex();
}
