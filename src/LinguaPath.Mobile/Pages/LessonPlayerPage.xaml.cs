using System.ComponentModel;
using LinguaPath.Mobile.Core.ViewModels;

namespace LinguaPath.Mobile.Pages;

public partial class LessonPlayerPage : BasePage
{
    private readonly LessonPlayerViewModel _viewModel;

    public LessonPlayerPage(LessonPlayerViewModel viewModel) : base(viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.SceneChanged += OnSceneChanged;
        _viewModel.PropertyChanged += OnViewModelChanged;
    }

    protected override void OnDisappearing()
    {
        _viewModel.SceneChanged -= OnSceneChanged;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        // Unload the video page so the stream and its decoder are released at once.
        VideoView.Source = null;
        base.OnDisappearing();
    }

    /// <summary>Keeps the scene being presented in view.</summary>
    private void OnSceneChanged(object? sender, SceneRow row) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (row.Index < _viewModel.Scenes.Count) SceneList.ScrollTo(row.Index, position: ScrollToPosition.MakeVisible, animate: true);
        });

    /// <summary>The video page is only created when the learner opens the video, and dropped when they close it.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LessonPlayerViewModel.VideoHtml)) return;
        MainThread.BeginInvokeOnMainThread(() =>
            VideoView.Source = _viewModel.VideoHtml is { } html ? new HtmlWebViewSource { Html = html } : null);
    }
}
