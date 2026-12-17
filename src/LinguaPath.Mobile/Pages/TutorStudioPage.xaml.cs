using System.Globalization;
using LinguaPath.Mobile.Core.ViewModels;

namespace LinguaPath.Mobile.Pages;

public partial class TutorStudioPage : BasePage
{
    public TutorStudioPage(TutorStudioViewModel viewModel) : base(viewModel)
    {
        InitializeComponent();
    }
}

/// <summary>"#RRGGBB" → a solid brush, for the colour swatches in the look editor.</summary>
public sealed class HexBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } hex ? new SolidColorBrush(Color.FromArgb(hex)) : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}