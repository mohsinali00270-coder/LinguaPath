using LinguaPath.Mobile.Core.ViewModels;

namespace LinguaPath.Mobile.Pages;

public partial class TutorPage : BasePage
{
    private readonly TutorViewModel _viewModel;

    public TutorPage(TutorViewModel viewModel) : base(viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.MessageAdded += OnMessageAdded;
    }

    protected override void OnDisappearing()
    {
        _viewModel.MessageAdded -= OnMessageAdded;
        base.OnDisappearing();
    }

    /// <summary>Keep the newest message in view.</summary>
    private void OnMessageAdded(object? sender, EventArgs e) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_viewModel.Messages.Count > 0) MessageList.ScrollTo(_viewModel.Messages.Count - 1, position: ScrollToPosition.End, animate: true);
        });
}
