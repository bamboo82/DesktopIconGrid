using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Documents;
using System.Windows.Media;

namespace DesktopIconGrid.Views;

/// <summary>
/// The Neighbors map's lines (0.18.0 plan 42 WP2): from this PC's card to a trunk 22 units to its right, down the
/// trunk, and a branch to each neighbour's row. Decoration only: nothing in the automation tree, no hit test. It stands
/// beside the list, as high as the list, and draws in the dialog's text colour, 1 unit, square corners.
/// </summary>
public sealed class NeighborTrunk : FrameworkElement
{
    /// <summary>Where the trunk stands, from the left edge (this PC's card's right edge).</summary>
    public const double TrunkX = 22;

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(int), typeof(NeighborTrunk), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Where this PC's card's middle is, from this element's top.</summary>
    public static readonly DependencyProperty JoinYProperty = DependencyProperty.Register(
        nameof(JoinY), typeof(double), typeof(NeighborTrunk), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public NeighborTrunk()
    {
        IsHitTestVisible = false;
        Focusable = false;
        SnapsToDevicePixels = true;
    }

    public int Rows
    {
        get => (int)GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    public double JoinY
    {
        get => (double)GetValue(JoinYProperty);
        set => SetValue(JoinYProperty, value);
    }

    /// <summary>A row's height and the gap under it, as the map's list lays them out.</summary>
    public static double RowHeight => 48;

    public static double RowGap => 6;

    /// <summary>The middles of the rows, from the list's top.</summary>
    public static IEnumerable<double> RowMiddles(int rows) => Enumerable.Range(0, Math.Max(0, rows)).Select(i => (i * (RowHeight + RowGap)) + (RowHeight / 2));

    protected override AutomationPeer? OnCreateAutomationPeer() => null; // lines say nothing to a screen reader

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        var middles = RowMiddles(Rows).ToList();
        if (middles.Count == 0)
        {
            return;
        }

        var pen = new Pen(TextElement.GetForeground(this) ?? Brushes.Gray, 1);
        pen.Freeze();
        var dpi = VisualTreeHelper.GetDpi(this);
        double Snap(double value, double scale) => (Math.Round((value * scale) - 0.5) + 0.5) / scale; // a 1 px line on a pixel
        var x = Snap(TrunkX, dpi.DpiScaleX);
        var join = Snap(JoinY, dpi.DpiScaleY);
        var top = Math.Min(join, Snap(middles[0], dpi.DpiScaleY));
        var bottom = Math.Max(join, Snap(middles[^1], dpi.DpiScaleY));

        drawingContext.DrawLine(pen, new Point(0, join), new Point(x, join)); // from this PC
        if (bottom > top)
        {
            drawingContext.DrawLine(pen, new Point(x, top), new Point(x, bottom)); // the trunk
        }

        foreach (var middle in middles)
        {
            var y = Snap(middle, dpi.DpiScaleY);
            drawingContext.DrawLine(pen, new Point(x, y), new Point(ActualWidth, y)); // a branch to each row
        }
    }
}
