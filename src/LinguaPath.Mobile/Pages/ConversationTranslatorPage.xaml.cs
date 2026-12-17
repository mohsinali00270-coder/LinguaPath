using System.Collections.Specialized;
using System.Globalization;
using LinguaPath.Mobile.Core.ViewModels;

namespace LinguaPath.Mobile.Pages;

public partial class ConversationTranslatorPage : BasePage
{
    private readonly ConversationTranslatorViewModel _viewModel;

    public ConversationTranslatorPage(ConversationTranslatorViewModel viewModel) : base(viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _viewModel.Turns.CollectionChanged += OnTurnsChanged;
        // The screen stays on while two people are talking through the phone.
        DeviceDisplay.Current.KeepScreenOn = true;
    }

    protected override void OnDisappearing()
    {
        _viewModel.Turns.CollectionChanged -= OnTurnsChanged;
        DeviceDisplay.Current.KeepScreenOn = false;
        base.OnDisappearing();
    }

    /// <summary>Keep the newest turn in view.</summary>
    private void OnTurnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action is not (NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Reset)) return;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_viewModel.Turns.Count > 0) TurnList.ScrollTo(_viewModel.Turns.Count - 1, position: ScrollToPosition.End, animate: true);
        });
    }
}

/// <summary>Conversation bubbles: the learner's turns on the right (End), the partner's on the left (Start).</summary>
public sealed class TurnSideConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? LayoutOptions.End : LayoutOptions.Start;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>The learner's bubbles are tinted with the primary colour; the partner's use the card surface.</summary>
public sealed class TurnBubbleColorConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
        var key = value is true ? (dark ? "PrimaryLightDark" : "PrimaryLight") : (dark ? "SurfaceDark" : "Surface");
        return Application.Current?.Resources.TryGetValue(key, out var color) == true ? color : null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
