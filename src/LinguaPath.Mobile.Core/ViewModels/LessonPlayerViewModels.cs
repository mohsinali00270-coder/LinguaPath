using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LinguaPath.Mobile.Core.Api;
using LinguaPath.Mobile.Core.Localization;
using LinguaPath.Mobile.Core.Services;
using LinguaPath.Shared;
using LinguaPath.Shared.Contracts.Content;
using LinguaPath.Shared.Contracts.Narration;
using LinguaPath.Shared.Contracts.Tutor;

namespace LinguaPath.Mobile.Core.ViewModels;

/// <summary>
/// What a lesson is made of, so the player can make the scenes on the phone when the server can't be reached
/// (a downloaded lecture read offline, or an older server).
/// </summary>
public sealed record LessonSource(
    string Title,
    string? Body,
    IReadOnlyList<(string Text, string? Translation)> Examples,
    IReadOnlyList<(string Word, string Meaning)> Words,
    string? LanguageCode,
    string? SpeechLocale,
    TextDirection Direction,
    int Seed)
{
    public static LessonSource From(LectureDto l) => new(l.Title, l.BodyHtml,
        l.Examples.Select(e => (e.TargetText, e.Translation)).ToList(), l.Vocabulary.Select(v => (v.Word, v.Meaning)).ToList(),
        l.LanguageIsoCode, l.SpeechLocale ?? l.LanguageIsoCode, l.Direction, l.Id);

    public static LessonSource From(PostDto p, string? languageCode = null) =>
        new(p.Title, p.Body, [], [], languageCode, languageCode, TextDirection.Ltr, p.Id);

    public NarrationDto Build() =>
        NarrationBuilder.Build(Title, Body, Examples, Words, seed: Seed) with
        {
            LanguageCode = LanguageCode, SpeechLocale = SpeechLocale ?? LanguageCode, Direction = Direction
        };
}

/// <summary>One scene in the list under the player.</summary>
public sealed partial class SceneRow(NarrationSceneDto scene, int index, string speaker) : ObservableObject
{
    public NarrationSceneDto Scene { get; } = scene;
    public int Index { get; } = index;
    public string Number => (Index + 1).ToString();
    public string Icon => Scene.Icon;
    public string Text => Scene.Text;
    public string Speaker { get; } = speaker;
    public string KindText => Localizer.T($"Player_Kind_{Scene.Kind}");
    public bool IsDialogue => Scene.Kind == SceneKind.Dialogue;
    public bool IsHeading => Scene.Kind is SceneKind.Title or SceneKind.Heading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTranslation))]
    private string? translation = scene.Translation;

    [ObservableProperty] private bool isCurrent;
    [ObservableProperty] private bool isDone;

    public bool HasTranslation => !string.IsNullOrWhiteSpace(Translation);
}

/// <summary>Settings kept on the phone between lessons.</summary>
public sealed record LessonPlayerSettings(bool UseMyTutor = false, double Speed = 1, bool ShowTranslations = true);

/// <summary>
/// Lesson player (lectures and stories): a drawn presenter "presents" the lesson scene by scene with the phone's own voice — mouth moving,
/// expression following each scene, a picture on the board, the sentence on screen and its translation. No video is downloaded unless the
/// team attached a real presenter video and the learner opens it. Watching counts as reading time for the lecture.
/// </summary>
public sealed partial class LessonPlayerViewModel(
    IContentApi api,
    ITutorApi tutorApi,
    IPracticeApi practiceApi,
    IAccountApi accountApi,
    PracticeLanguage practiceLanguage,
    ISpeechService speech,
    IDialogService dialogs,
    IOfflineStore offline,
    IAppTheme theme,
    TimeProvider clock) : BaseViewModel
{
    private const string SettingsKey = "lesson-player-settings.json";
    public static readonly double[] Speeds = [0.75, 1, 1.25];

    private int? _lectureId;
    private int? _learnerCourseId;
    private int? _postId;
    private LessonSource? _source;
    private CancellationTokenSource? _cts;
    private long? _playingSince;
    private int _watchedSeconds;
    private bool _silent;
    private TutorProfileDto? _myTutor;

    public ObservableCollection<SceneRow> Scenes { get; } = [];

    /// <summary>Raised when the current scene changes, so the page can scroll the list to it.</summary>
    public event EventHandler<SceneRow>? SceneChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(HasVideo), nameof(IsRtl), nameof(HasScenes))]
    private NarrationDto? narration;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText), nameof(Progress), nameof(TimeLeftText), nameof(CanGoBack), nameof(CanGoNext))]
    private int index;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentTranslation))]
    private SceneRow? current;

    [ObservableProperty] private TutorLook look = TutorLook.From(TutorLooks.Default());
    [ObservableProperty] private string speakerName = "";
    [ObservableProperty] private TutorMood mood = TutorMood.Happy;
    [ObservableProperty] private bool isSpeaking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayText))]
    private bool isPlaying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayText))]
    private bool isFinished;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedText))]
    private double speed = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentTranslation))]
    private bool showTranslations = true;

    [ObservableProperty] private bool useMyTutor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoHtml))]
    private bool showVideo;

    [ObservableProperty] private bool isLocalCopy;

    public string Title => Narration?.Title ?? Localizer.T("Player_Title");
    public bool HasScenes => Scenes.Count > 0;
    public bool HasVideo => !string.IsNullOrWhiteSpace(Narration?.VideoUrl);
    public bool IsRtl => Narration?.Direction == TextDirection.Rtl;
    public string PlayText => IsPlaying ? "⏸" : IsFinished ? "↺" : "▶";
    public string SpeedText => Localizer.T("Player_Speed", Speed.ToString("0.##"));
    public string ProgressText => Scenes.Count == 0 ? "" : Localizer.T("Player_Progress", Index + 1, Scenes.Count);
    public double Progress => Scenes.Count == 0 ? 0 : (Index + 1) / (double)Scenes.Count;
    public bool CanGoBack => Index > 0;
    public bool CanGoNext => Index < Scenes.Count - 1;
    public bool HasCurrentTranslation => ShowTranslations && Current?.HasTranslation == true;

    public string TimeLeftText
    {
        get
        {
            if (Scenes.Count == 0) return "";
            var words = Scenes.Skip(Index).Sum(s => NarrationBuilder.WordCount(s.Text));
            var minutes = Math.Max(1, (int)Math.Round(NarrationBuilder.EstimateSeconds(words, Scenes.Count - Index) / Speed / 60));
            return Localizer.T("Player_MinutesLeft", minutes);
        }
    }

    /// <summary>The team's presenter video as a small streaming page (null until the learner opens it).</summary>
    public string? VideoHtml => ShowVideo && Narration?.VideoUrl is { } url ? VideoLinks.EmbedHtml(url, Narration.VideoPosterUrl, theme.IsDark) : null;

    public override void ApplyParameters(IDictionary<string, object> parameters)
    {
        if (int.TryParse(Param(parameters, "lectureId"), out var lecture)) _lectureId = lecture;
        if (int.TryParse(Param(parameters, "learnerCourseId"), out var lc)) _learnerCourseId = lc;
        if (int.TryParse(Param(parameters, "postId"), out var post)) _postId = post;
        if (parameters.TryGetValue("source", out var s) && s is LessonSource source) _source = source;
    }

    public override async Task OnAppearingAsync()
    {
        if (Narration is not null) return;
        await LoadSettingsAsync();
        await LoadAsync();
        if (UseMyTutor) await LoadMyTutorAsync();
        ShowScene(0);
    }

    public override async Task OnDisappearingAsync()
    {
        Pause();
        await SaveSettingsAsync();
        await FlushWatchedTimeAsync();
    }

    private async Task LoadAsync()
    {
        NarrationDto? dto = null;
        await RunAsync(async () =>
        {
            if (_lectureId is { } lecture) dto = (await api.LectureNarrationAsync(lecture, _learnerCourseId)).Data;
            else if (_postId is { } post) dto = (await api.PostNarrationAsync(post)).Data;
            else dto = _source?.Build();
        }, error =>
        {
            // Offline or an older server: make the scenes here from the copy the page already has.
            if (_source is null || error.Code == "lecture_locked") return Task.FromResult(false);
            dto = _source.Build();
            IsLocalCopy = true;
            return Task.FromResult(true);
        });
        if (dto is null) return;

        // Stories in the feed don't carry their language: fall back to the one being learned.
        if (dto.LanguageCode is null && practiceLanguage.IsoCode is { } iso) dto = dto with { LanguageCode = iso, SpeechLocale = practiceLanguage.SpeechLocale ?? iso };
        Show(dto);
    }

    /// <summary>Puts a narration on screen (also used by tests).</summary>
    public void Show(NarrationDto dto)
    {
        Scenes.Clear();
        for (var i = 0; i < dto.Scenes.Count; i++)
            Scenes.Add(new SceneRow(dto.Scenes[i], i, SpeakerOf(dto, dto.Scenes[i]).Name));
        Narration = dto;
        OnPropertyChanged(nameof(HasScenes));
        ShowScene(0);
    }

    // ------------------------------------------------------------------ who is speaking

    private (string Name, TutorAppearanceDto Look) SpeakerOf(NarrationDto dto, NarrationSceneDto scene)
    {
        var presenter = UseMyTutor && _myTutor is not null ? (_myTutor.Name, _myTutor.Appearance) : (dto.Presenter.Name, dto.Presenter.Appearance);
        return scene.Speaker switch
        {
            2 => (scene.SpeakerName ?? dto.Presenter.PartnerName, dto.Presenter.Partner),
            1 => (scene.SpeakerName ?? presenter.Item1, presenter.Item2),
            _ => presenter
        };
    }

    private void ShowScene(int i)
    {
        if (Narration is null || Scenes.Count == 0) return;
        i = Math.Clamp(i, 0, Scenes.Count - 1);
        if (Current is not null) Current.IsCurrent = false;
        for (var k = 0; k < Scenes.Count; k++) Scenes[k].IsDone = k < i;
        Index = i;
        Current = Scenes[i];
        Current.IsCurrent = true;
        var (name, appearance) = SpeakerOf(Narration, Current.Scene);
        Look = TutorLook.From(appearance);
        SpeakerName = name;
        Mood = Current.Scene.Mood;
        OnPropertyChanged(nameof(HasCurrentTranslation));
        SceneChanged?.Invoke(this, Current);
    }

    private float PitchNow() => TutorLook.PitchFor(Look.Gender);

    private float RateNow() => (float)(Speed * (UseMyTutor && _myTutor is not null ? Math.Clamp(_myTutor.SpeechRate, 0.5, 1.5) : 1));

    // ------------------------------------------------------------------ playing

    [RelayCommand]
    private Task TogglePlay()
    {
        if (IsPlaying)
        {
            Pause();
            return Task.CompletedTask;
        }
        return PlayAsync();
    }

    private async Task PlayAsync()
    {
        if (Narration is null || Scenes.Count == 0) return;
        if (IsFinished)
        {
            IsFinished = false;
            ShowScene(0);
        }
        ShowVideo = false;

        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsPlaying = true;
        _playingSince ??= clock.GetTimestamp();
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var row = Current!;
                IsSpeaking = true;
                await SayAsync(row.Text, cts.Token);
                IsSpeaking = false;
                if (cts.IsCancellationRequested) break;

                // A short breath between scenes, a longer one after headings.
                await Task.Delay(row.IsHeading ? 700 : 350, cts.Token);
                if (Index >= Scenes.Count - 1)
                {
                    row.IsDone = true;
                    IsFinished = true;
                    Mood = TutorMood.Proud;
                    break;
                }
                ShowScene(Index + 1);
            }
        }
        catch (OperationCanceledException)
        {
            // Paused, skipped or left the page.
        }
        finally
        {
            IsSpeaking = false;
            if (ReferenceEquals(_cts, cts))
            {
                IsPlaying = false;
                StopClock();
            }
        }
    }

    private async Task SayAsync(string text, CancellationToken ct)
    {
        if (!_silent)
        {
            try
            {
                await speech.SpeakAsync(text, Narration?.SpeechLocale ?? Narration?.LanguageCode, RateNow(), PitchNow(), ct);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // No voice on this phone: the presenter keeps "talking" and scenes move on at reading speed.
                _silent = true;
                await dialogs.ToastAsync(Localizer.T("Player_NoVoice"));
            }
        }
        var seconds = NarrationBuilder.EstimateSeconds(NarrationBuilder.WordCount(text), 1) / Speed;
        await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(seconds, 1.5, 20)), ct);
    }

    private void Pause()
    {
        _cts?.Cancel();
        _cts = null;
        speech.Stop();
        IsSpeaking = false;
        IsPlaying = false;
        StopClock();
    }

    private Task Restart(int i)
    {
        var wasPlaying = IsPlaying;
        Pause();
        IsFinished = false;
        ShowScene(i);
        return wasPlaying ? PlayAsync() : Task.CompletedTask;
    }

    [RelayCommand]
    private Task Next() => CanGoNext ? Restart(Index + 1) : Task.CompletedTask;

    [RelayCommand]
    private Task Previous() => Restart(Math.Max(0, Index - 1));

    [RelayCommand]
    private Task Jump(SceneRow row) => Restart(row.Index);

    /// <summary>Says the current scene once more without moving on.</summary>
    [RelayCommand]
    private async Task Repeat()
    {
        if (Current is null) return;
        Pause();
        var cts = _cts = new CancellationTokenSource();
        try
        {
            IsSpeaking = true;
            await SayAsync(Current.Text, cts.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            IsSpeaking = false;
        }
    }

    [RelayCommand]
    private void CycleSpeed()
    {
        var i = Array.IndexOf(Speeds, Speed);
        Speed = Speeds[(i + 1) % Speeds.Length];
        OnPropertyChanged(nameof(TimeLeftText));
    }

    [RelayCommand]
    private void ToggleVideo()
    {
        if (!HasVideo) return;
        if (!ShowVideo) Pause();
        ShowVideo = !ShowVideo;
    }

    // ------------------------------------------------------------------ translation and presenter

    /// <summary>Shows/hides translations; for a scene without one, asks the translator (counts toward the daily translations).</summary>
    [RelayCommand]
    private async Task Translate()
    {
        if (Current is null) return;
        if (Current.HasTranslation)
        {
            ShowTranslations = !ShowTranslations;
            return;
        }
        var row = Current;
        var from = Narration?.LanguageCode;
        await NativeLanguageResolver.EnsureAsync(practiceLanguage, accountApi, practiceApi);
        await RunAsync(async () =>
        {
            var result = (await practiceApi.TranslateAsync(new Shared.Contracts.Translation.TranslateRequest(row.Text, from, practiceLanguage.NativeCode))).Data;
            row.Translation = result?.TranslatedText;
            ShowTranslations = true;
            OnPropertyChanged(nameof(HasCurrentTranslation));
        });
    }

    partial void OnUseMyTutorChanged(bool value)
    {
        if (Narration is null) return;
        _ = ApplyPresenterAsync();
    }

    private async Task ApplyPresenterAsync()
    {
        if (UseMyTutor) await LoadMyTutorAsync();
        if (Narration is null) return;
        foreach (var row in Scenes.ToList()) Scenes[row.Index] = new SceneRow(row.Scene, row.Index, SpeakerOf(Narration, row.Scene).Name) { Translation = row.Translation };
        var i = Index;
        Current = null;
        ShowScene(i);
    }

    private async Task LoadMyTutorAsync()
    {
        if (_myTutor is not null) return;
        try
        {
            _myTutor = (await tutorApi.ProfileAsync()).Data;
        }
        catch
        {
            // Keep the lesson's own presenter.
        }
    }

    private async Task LoadSettingsAsync()
    {
        try
        {
            if (await offline.LoadAsync(SettingsKey) is { } json && JsonSerializer.Deserialize<LessonPlayerSettings>(json) is { } s)
            {
                Speed = Speeds.Contains(s.Speed) ? s.Speed : 1;
                ShowTranslations = s.ShowTranslations;
                useMyTutor = s.UseMyTutor; // field: don't rebuild before the lesson is loaded
                OnPropertyChanged(nameof(UseMyTutor));
            }
        }
        catch
        {
            // Defaults.
        }
    }

    private async Task SaveSettingsAsync()
    {
        try
        {
            await offline.SaveAsync(SettingsKey, JsonSerializer.Serialize(new LessonPlayerSettings(UseMyTutor, Speed, ShowTranslations)));
        }
        catch
        {
            // Not important enough to bother the learner.
        }
    }

    // ------------------------------------------------------------------ reading time

    private void StopClock()
    {
        if (_playingSince is not { } since) return;
        _watchedSeconds += (int)clock.GetElapsedTime(since).TotalSeconds;
        _playingSince = null;
    }

    /// <summary>Watching a lecture counts toward its minimum reading time.</summary>
    private async Task FlushWatchedTimeAsync()
    {
        if (_lectureId is not { } id || _learnerCourseId is not { } lc || _watchedSeconds <= 0 || IsLocalCopy) return;
        var seconds = Math.Min(_watchedSeconds, 3600);
        try
        {
            await api.AddProgressAsync(id, new LectureProgressRequest(lc, seconds));
            _watchedSeconds -= seconds;
        }
        catch
        {
            // Best effort, like the reader.
        }
    }
}
