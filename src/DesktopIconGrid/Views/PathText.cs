using System.Windows;
using System.Windows.Controls;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Views;

/// <summary>A path in a text of one line, cut in its middle where it does not fit, so that its last folder can be read (review 93).</summary>
public static class PathText
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.RegisterAttached("Path", typeof(string), typeof(PathText), new PropertyMetadata(null, OnPathChanged));

    public static string? GetPath(TextBlock text) => (string?)text?.GetValue(PathProperty);

    public static void SetPath(TextBlock text, string? path) => text?.SetValue(PathProperty, path);

    private static void OnPathChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBlock text)
        {
            text.SizeChanged -= OnSizeChanged;
            text.SizeChanged += OnSizeChanged;
            text.Text = (string?)e.NewValue ?? string.Empty;
            Fit(text);
        }
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            Fit((TextBlock)sender);
        }
    }

    private static void Fit(TextBlock text)
    {
        if (GetPath(text) is not { Length: > 0 } path || text.ActualWidth <= 0)
        {
            return;
        }

        var probe = new TextBlock { FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, FontStyle = text.FontStyle, FontStretch = text.FontStretch };
        System.Windows.Media.TextOptions.SetTextFormattingMode(probe, System.Windows.Media.TextOptions.GetTextFormattingMode(text));
        text.Text = PathShortener.Shorten(path, part =>
        {
            probe.Text = part;
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize.Width <= text.ActualWidth;
        });
    }
}
