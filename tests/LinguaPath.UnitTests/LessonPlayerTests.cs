using LinguaPath.Application.Features.Content;
using LinguaPath.Mobile.Core.Localization;
using LinguaPath.Mobile.Core.Services;
using LinguaPath.Mobile.Core.ViewModels;
using LinguaPath.Shared;
using LinguaPath.Shared.Contracts.Content;
using LinguaPath.Shared.Contracts.Narration;
using LinguaPath.Shared.Contracts.Tutor;

namespace LinguaPath.UnitTests;

public sealed class NarrationBuilderTests
{
    [Fact]
    public void Html_becomes_title_heading_paragraph_tip_table_example_and_word_scenes()
    {
        const string html = """
            <h2>Saludos</h2><p>Decimos hola. ¿Y tú?</p><blockquote>Sonríe siempre.</blockquote>
            <ul><li>Nota: usa usted con adultos.</li></ul><table><tr><td>hola</td><td>hello</td></tr></table>
            """;
        var scenes = NarrationBuilder.Scenes("Lección 1", html, [("Hola, Ana.", "Hi, Ana.")], [("adiós", "goodbye")]);

        Assert.Equal([SceneKind.Title, SceneKind.Heading, SceneKind.Paragraph, SceneKind.Tip, SceneKind.Tip, SceneKind.Table, SceneKind.Example, SceneKind.Word],
            scenes.Select(s => s.Kind));
        Assert.Equal(TutorMood.Thinking, scenes[2].Mood); // ends with a question
        Assert.Equal("usa usted con adultos.", scenes[4].Text); // "Nota:" is a tip label, not a speaker
        Assert.Equal("hola — hello", scenes[5].Text);
        Assert.Equal("Hi, Ana.", scenes[6].Translation);
        Assert.Equal("goodbye", scenes[7].Translation);
        Assert.Equal(TutorMood.Proud, scenes[^1].Mood);
        Assert.Equal("👋", scenes[1].Icon); // "saludos" keyword
    }

    [Fact]
    public void Dialogues_need_two_speakers_in_a_row()
    {
        var single = NarrationBuilder.Scenes("", "<p>Ana: Hola.</p><p>Texto normal.</p>");
        Assert.DoesNotContain(single, s => s.Kind == SceneKind.Dialogue);

        var talk = NarrationBuilder.Scenes("", "A: Hi!\nB: Hello?\nA: Bye.\nThe end.");
        var lines = talk.Where(s => s.Kind == SceneKind.Dialogue).ToList();
        Assert.Equal([1, 2, 1], lines.Select(l => l.Speaker));
        Assert.Equal(["A", "B", "A"], lines.Select(l => l.SpeakerName!));
        Assert.Equal(TutorMood.Surprised, lines[0].Mood);
        Assert.Equal(TutorMood.Thinking, lines[1].Mood);
        Assert.Equal(SceneKind.Paragraph, talk[^1].Kind);
    }

    [Fact]
    public void Long_text_is_split_into_short_scenes_at_sentences_then_commas()
    {
        var sentence = string.Join(" ", Enumerable.Repeat("palabra", 20)) + ".";
        var chunks = NarrationBuilder.Chunks(string.Join(" ", Enumerable.Repeat(sentence, 6))).ToList();
        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c => Assert.True(c.Length <= NarrationBuilder.MaxSceneChars));
        Assert.All(chunks, c => Assert.EndsWith(".", c));

        var noStops = string.Join(", ", Enumerable.Repeat("uno dos tres cuatro", 30));
        Assert.All(NarrationBuilder.Chunks(noStops), c => Assert.True(c.Length <= NarrationBuilder.MaxSceneChars));

        var cjk = NarrationBuilder.Chunks("我喜欢咖啡。你呢？").ToList();
        Assert.Single(cjk);
        Assert.Equal(TutorMood.Thinking, NarrationBuilder.MoodOf("你呢？", TutorMood.Happy));
    }

    [Fact]
    public void Scene_count_is_capped_and_hash_follows_the_content()
    {
        var huge = string.Concat(Enumerable.Range(0, 400).Select(i => $"<p>Frase número {i}.</p>"));
        Assert.Equal(NarrationBuilder.MaxScenes, NarrationBuilder.Scenes("T", huge).Count);

        var a = NarrationBuilder.HashOf("T", "<p>x</p>", [("e", null)], []);
        Assert.Equal(a, NarrationBuilder.HashOf("T", "<p>x</p>", [("e", null)], []));
        Assert.NotEqual(a, NarrationBuilder.HashOf("T", "<p>y</p>", [("e", null)], []));
        Assert.NotEqual(a, NarrationBuilder.HashOf("T", "<p>x</p>", [("e", "t")], []));
    }

    [Theory]
    [InlineData("I love my dog 🐕 so much", SceneKind.Paragraph, "🐕")]
    [InlineData("Vamos al aeropuerto", SceneKind.Paragraph, "✈️")]
    [InlineData("Je mange une pomme", SceneKind.Paragraph, "🍎")]
    [InlineData("Nothing to see", SceneKind.Example, "✏️")]
    [InlineData("Nothing to see", SceneKind.Paragraph, "💬")]
    public void Icons_come_from_emoji_keywords_or_the_scene_kind(string text, SceneKind kind, string icon) =>
        Assert.Equal(icon, NarrationBuilder.IconFor(text, kind));

    [Fact]
    public void Default_presenters_vary_and_pair_a_woman_and_a_man()
    {
        var even = NarrationBuilder.DefaultPresenter(2);
        var odd = NarrationBuilder.DefaultPresenter(3);
        Assert.Equal(TutorGender.Female, even.Appearance.Gender);
        Assert.Equal(TutorGender.Male, even.Partner.Gender);
        Assert.Equal(TutorGender.Male, odd.Appearance.Gender);
        Assert.NotEqual(NarrationBuilder.DefaultPresenter(0).Appearance.OutfitColor, NarrationBuilder.DefaultPresenter(2).Appearance.OutfitColor);
        Assert.Equal(even.Appearance.Background, even.Partner.Background);
    }

    [Fact]
    public void Plain_text_and_empty_bodies()
    {
        Assert.Single(NarrationBuilder.Scenes("Only a title", null));
        Assert.Empty(NarrationBuilder.Scenes("", "   "));
        var plain = NarrationBuilder.Scenes("", "First line.\nSecond &amp; last line.");
        Assert.Equal(["First line.", "Second & last line."], plain.Select(s => s.Text));
        Assert.Equal(4, NarrationBuilder.WordCount("uno dos tres cuatro"));
    }
}

public sealed class VideoLinkTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=3", "dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/shorts/abcDEF12345", "abcDEF12345")]
    [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "dQw4w9WgXcQ")]
    [InlineData("https://notyoutube.com/watch?v=dQw4w9WgXcQ", null)]
    [InlineData("https://www.youtube.com/watch?v=<script>", null)]
    public void YouTube_ids(string url, string? id) => Assert.Equal(id, VideoLinks.YouTubeId(url));

    [Theory]
    [InlineData("https://cdn.example.com/a.mp4", true)]
    [InlineData("https://cdn.example.com/a.WEBM?sig=1", true)]
    [InlineData("https://cdn.example.com/live/index.m3u8", true)]
    [InlineData("https://cdn.example.com/a.avi", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    public void Video_links(string url, bool ok) => Assert.Equal(ok, VideoLinks.IsVideoLink(url));

    [Fact]
    public void Embed_page_streams_files_lazily_and_escapes_links()
    {
        var file = VideoLinks.EmbedHtml("https://cdn.example.com/a.mp4?x=1&y=\"2\"", "https://cdn.example.com/p.jpg");
        Assert.Contains("preload=\"metadata\"", file);
        Assert.Contains("&amp;y=&quot;2&quot;", file);
        Assert.Contains("poster=\"https://cdn.example.com/p.jpg\"", file);
        Assert.Contains("youtube-nocookie.com/embed/dQw4w9WgXcQ", VideoLinks.EmbedHtml("https://youtu.be/dQw4w9WgXcQ"));
    }

    [Theory]
    [InlineData("a.mp4", null, ".mp4")]
    [InlineData("a.M4V", null, ".mp4")]
    [InlineData("a.webm", null, ".webm")]
    [InlineData("blob", "video/mp4", ".mp4")]
    [InlineData("a.mov", "video/quicktime", null)]
    public void Uploaded_video_types(string name, string? type, string? ext) => Assert.Equal(ext, NarrationRules.VideoExtension(name, type));

    [Fact]
    public void Presenter_input_is_checked_against_the_catalogue()
    {
        Assert.Empty(NarrationRules.Validate(new PresenterInput()));
        var errors = NarrationRules.Validate(new PresenterInput { Name = " ", Outfit = "cape", PartnerName = new string('x', 31) });
        Assert.Equal(["Name", "PartnerName", "Outfit"], errors.Keys.OrderBy(k => k == "Outfit").ThenBy(k => k));
        var dto = new PresenterInput { Background = "night", PartnerGender = TutorGender.Female }.ToDto();
        Assert.Equal("night", dto.Partner.Background);
        Assert.Equal(TutorGender.Female, dto.Partner.Gender);
        Assert.Equal("Mia", PresenterInput.From(dto).Name);
    }
}

public sealed class LessonPlayerViewModelTests
{
    private sealed class Speech : ISpeechService
    {
        public List<(string Text, float Rate, float Pitch)> Said { get; } = [];
        public bool Broken { get; init; }
        public int Stops { get; private set; }

        public Task SpeakAsync(string text, string? locale, CancellationToken ct = default) => SpeakAsync(text, locale, 1, 1, ct);
        public Task SpeakAsync(string text, string? locale, float rate, CancellationToken ct = default) => SpeakAsync(text, locale, rate, 1, ct);

        public Task SpeakAsync(string text, string? locale, float rate, float pitch, CancellationToken ct = default)
        {
            if (Broken) throw new InvalidOperationException("no voice");
            Said.Add((text, rate, pitch));
            return Task.CompletedTask;
        }

        public void Stop() => Stops++;
    }

    private sealed class Dialogs : IDialogService
    {
        public List<string> Toasts { get; } = [];
        public Task AlertAsync(string title, string message, string ok = "OK") => Task.CompletedTask;
        public Task<bool> ConfirmAsync(string title, string message, string accept = "Yes", string cancel = "Cancel") => Task.FromResult(false);
        public Task<string?> PromptAsync(string title, string message, string accept = "OK", string? placeholder = null, bool isPassword = false) => Task.FromResult<string?>(null);
        public Task ToastAsync(string message) { Toasts.Add(message); return Task.CompletedTask; }
        public Task<string?> ChooseAsync(string title, string? message, string cancel, params string[] options) => Task.FromResult<string?>(null);
    }

    private sealed class Theme : IAppTheme { public bool IsDark => false; }

    private static (LessonPlayerViewModel Vm, Speech Speech, Dialogs Dialogs) Create(bool brokenVoice = false)
    {
        var speech = new Speech { Broken = brokenVoice };
        var dialogs = new Dialogs();
        var vm = new LessonPlayerViewModel(null!, null!, null!, null!, new PracticeLanguage(), speech, dialogs, null!, new Theme(), TimeProvider.System);
        return (vm, speech, dialogs);
    }

    private static NarrationDto Lesson() =>
        NarrationBuilder.Build("Hola", "<p>Ana: Hola.<br>Luis: Hola, Ana.</p><p>Fin.</p>", seed: 0) with { SpeechLocale = "es-ES", VideoUrl = "https://youtu.be/dQw4w9WgXcQ" };

    [Fact]
    public void Showing_a_lesson_puts_the_first_scene_on_the_board()
    {
        var (vm, _, _) = Create();
        vm.Show(Lesson());
        Assert.Equal(4, vm.Scenes.Count);
        Assert.Same(vm.Scenes[0], vm.Current);
        Assert.True(vm.Current!.IsCurrent);
        Assert.Equal("Mia", vm.SpeakerName);
        Assert.Equal("1 / 4", vm.ProgressText);
        Assert.False(vm.CanGoBack);
        Assert.True(vm.HasVideo);
        Assert.Null(vm.VideoHtml); // nothing loaded until the learner opens the video
        vm.ToggleVideoCommand.Execute(null);
        Assert.Contains("youtube-nocookie", vm.VideoHtml);
    }

    [Fact]
    public async Task Dialogue_lines_switch_presenter_and_voice()
    {
        var (vm, _, _) = Create();
        vm.Show(Lesson());
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal("Ana", vm.SpeakerName);
        Assert.Equal(TutorGender.Female, vm.Look.Gender);
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal("Luis", vm.SpeakerName);
        Assert.Equal(TutorGender.Male, vm.Look.Gender); // the partner
        Assert.True(vm.Scenes[1].IsDone);
        await vm.PreviousCommand.ExecuteAsync(null);
        Assert.Equal("Ana", vm.SpeakerName);
        Assert.False(vm.Scenes[1].IsDone);
    }

    [Fact]
    public async Task Playing_reads_every_scene_with_the_speakers_pitch_and_finishes_proud()
    {
        var (vm, speech, _) = Create();
        vm.Show(Lesson());
        vm.CycleSpeedCommand.Execute(null); // 1 → 1.25
        Assert.Equal(1.25, vm.Speed);
        await vm.TogglePlayCommand.ExecuteAsync(null);

        Assert.Equal(["Hola", "Hola.", "Hola, Ana.", "Fin."], speech.Said.Select(s => s.Text));
        Assert.Equal(TutorLook.PitchFor(TutorGender.Male), speech.Said[2].Pitch);
        Assert.Equal(TutorLook.PitchFor(TutorGender.Female), speech.Said[1].Pitch);
        Assert.All(speech.Said, s => Assert.Equal(1.25f, s.Rate));
        Assert.True(vm.IsFinished);
        Assert.False(vm.IsPlaying);
        Assert.Equal(TutorMood.Proud, vm.Mood);
        Assert.Equal("↺", vm.PlayText);
    }

    [Fact]
    public async Task Without_a_voice_the_scenes_move_on_by_themselves()
    {
        var (vm, _, dialogs) = Create(brokenVoice: true);
        vm.Show(NarrationBuilder.Build("Hi", null));
        await vm.TogglePlayCommand.ExecuteAsync(null);
        Assert.True(vm.IsFinished || vm.Scenes.Count == 1);
        Assert.Single(dialogs.Toasts);
    }

    [Fact]
    public void Offline_source_builds_the_same_scenes_as_the_server()
    {
        var lecture = new LectureDto(7, 1, 1, "Hola", null, null, CefrLevel.A1, 10, true, null, "<p>Hola. Adiós.</p>", "M", "Spanish", "es", "es-ES",
            TextDirection.Ltr, [new LectureExampleDto(1, "Buenos días.", "Good morning.", null, null)], [], [], [], RoadmapItemState.InProgress, 0, 0,
            false, null, null, null, 0, null, 1);
        var built = LessonSource.From(lecture).Build();
        var server = NarrationBuilder.Build("Hola", "<p>Hola. Adiós.</p>", [("Buenos días.", "Good morning.")], [], seed: 7);
        Assert.Equal(server.Hash, built.Hash);
        Assert.Equal(server.Scenes, built.Scenes);
        Assert.Equal("es-ES", built.SpeechLocale);
        Assert.Equal(server.Presenter.Name, built.Presenter.Name);
    }
}

public sealed class PlayerStringsTests
{
    public static IEnumerable<object[]> Keys() =>
        new[] { "Player_Title", "Player_Watch", "Player_WatchShort", "Player_MinutesLeft", "Player_NoVoice", "Player_Finished", "Player_Translate",
                "Player_Repeat", "Player_Video", "Player_UseMyTutor", "Player_Scenes", "Player_LocalCopy", "Player_Empty", "Player_VideoNote", "Player_Story" }
            .Concat(Enum.GetNames<SceneKind>().Select(k => $"Player_Kind_{k}"))
            .Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(Keys))]
    public void Every_player_string_exists_in_english_and_urdu(string key)
    {
        Assert.NotEqual(key, Localizer.In("en", key));
        Assert.NotEqual(key, Localizer.In("ur", key));
        Assert.NotEqual(Localizer.In("en", key), Localizer.In("ur", key));
    }
}