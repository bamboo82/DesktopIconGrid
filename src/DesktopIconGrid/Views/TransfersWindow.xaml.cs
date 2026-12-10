using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Sync.Direct;
using DesktopIconGrid.Infrastructure;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.Views;

/// <summary>A row of the Transfers window as it is drawn.</summary>
public sealed class TransferRowView : ObservableObject
{
    private string _line = string.Empty;
    private bool _isRunning = true;
    private bool _showsProgress = true;
    private GridLength _doneWidth = new(0, GridUnitType.Star);
    private GridLength _restWidth = new(100, GridUnitType.Star);

    public TransferRowView(TransferRow row)
    {
        Key = row.Key;
        Name = row.Name;
        Glyph = row.Direction == TransferDirection.Sending ? "" : ""; // ↑ sending, ↓ receiving
        Update(row);
    }

    public string Key { get; }

    public string Name { get; }

    public string Glyph { get; }

    /// <summary>The PC and how far, or how it ended.</summary>
    public string Line
    {
        get => _line;
        private set => SetProperty(ref _line, value);
    }

    /// <summary>Its ✕ is there only while it runs.</summary>
    public bool IsRunning
    {
        get => _isRunning;
        private set => SetProperty(ref _isRunning, value);
    }

    /// <summary>
    /// The accent part of the line over its track: none once the row failed or was cancelled, so a row stopped at 60 % does
    /// not look as if it were still on its way (review 68 C2); a row done has it across.
    /// </summary>
    public bool ShowsProgress
    {
        get => _showsProgress;
        private set => SetProperty(ref _showsProgress, value);
    }

    public GridLength DoneWidth
    {
        get => _doneWidth;
        private set => SetProperty(ref _doneWidth, value);
    }

    public GridLength RestWidth
    {
        get => _restWidth;
        private set => SetProperty(ref _restWidth, value);
    }

    public void Update(TransferRow row)
    {
        Line = Transfers.LineOf(row);
        IsRunning = row.State == TransferState.Running;
        ShowsProgress = row.State is TransferState.Running or TransferState.Done;
        var percent = row.Percent;
        if (DoneWidth.Value != percent)
        {
            DoneWidth = new GridLength(percent, GridUnitType.Star);
            RestWidth = new GridLength(100 - percent, GridUnitType.Star);
        }
    }
}

/// <summary>
/// The transfers going on directly (0.20.0 plan 45 WP3): a small window in the dialogs' colours (review 70 E5,
/// <see cref="DialogColors"/>) at the lower right of the work area of the bar's screen, 12 units from its edges, 360 wide and as high as its rows, four of them in sight, then it
/// scrolls. It appears without taking the focus, on top, with no taskbar button and not in Alt+Tab. Its ✕ hides it
/// (<see cref="Transfers.Dismiss"/>), a row's ✕ gives up that row's transfer; it is closed only with the program.
/// </summary>
public partial class TransfersWindow : Window, ITransfersView
{
    /// <summary>The room left to the work area's edges, in WPF units.</summary>
    internal const double Gap = 12;

    /// <summary>The rows in sight before it scrolls.</summary>
    internal const int RowsInSight = 4;

    private readonly Transfers _transfers;
    private readonly ObservableCollection<TransferRowView> _rows = [];
    private bool _closing;

    public TransfersWindow(Transfers transfers)
    {
        _transfers = transfers ?? throw new ArgumentNullException(nameof(transfers));
        InitializeComponent();
        DialogColors.Current().Apply(Resources); // the dialogs' colours, not the bar's (review 70 E5)
        UiFonts.Apply(this); // the dialogs' font, as the folder stack has it
        DialogTheme.ScaleText(this, UiFonts.TextFactor);
        TextSharpness.Apply(this, TextRenderingMode.ClearType, scaled: Content is FrameworkElement { LayoutTransform.Value.IsIdentity: false });
        RowList.ItemsSource = _rows;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            NativeMethods.SetExStyle(handle, NativeMethods.GetExStyle(handle) | NativeMethods.WS_EX_TOOLWINDOW); // not in Alt+Tab
        };
        SizeChanged += (_, _) => Place();
    }

    /// <summary>The rows as shown, in their order (tests).</summary>
    internal IReadOnlyList<TransferRowView> Shown => _rows;

    public void Present(IReadOnlyList<TransferRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var keys = rows.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        for (var i = _rows.Count - 1; i >= 0; i--)
        {
            if (!keys.Contains(_rows[i].Key))
            {
                _rows.RemoveAt(i);
            }
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var existing = _rows.FirstOrDefault(view => view.Key == rows[i].Key);
            if (existing is null)
            {
                _rows.Insert(Math.Min(i, _rows.Count), new TransferRowView(rows[i]));
            }
            else
            {
                existing.Update(rows[i]);
            }
        }

        if (!IsVisible)
        {
            DialogColors.Current().Apply(Resources); // at each showing: Windows' mode may have changed meanwhile
            Show(); // ShowActivated is false: whatever has the focus keeps it
        }

        LimitRows();
        Place();
    }

    public void Conceal() => Hide();

    public void CloseForGood()
    {
        _closing = true;
        Close();
    }

    /// <summary>Four rows in sight, then the list scrolls.</summary>
    private void LimitRows()
    {
        UpdateLayout();
        if (RowList.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement first && first.ActualHeight > 0)
        {
            RowsScroll.MaxHeight = first.ActualHeight * RowsInSight;
        }
    }

    /// <summary>At the lower right of the work area of the screen the bar is on, <see cref="Gap"/> units from its edges.</summary>
    internal void Place()
    {
        var own = new WindowInteropHelper(this).Handle;
        if (own == IntPtr.Zero)
        {
            return;
        }

        var bar = Application.Current?.MainWindow is { } main && !ReferenceEquals(main, this) ? new WindowInteropHelper(main).Handle : IntPtr.Zero;
        var anchor = bar != IntPtr.Zero ? bar : own;
        if (!NativeMethods.GetWindowRect(anchor, out var rect)
            || ScreenGeometry.AreaAt((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2) is not { WorkArea.Width: > 0 } area)
        {
            return;
        }

        var scale = area.Scale > 0 ? area.Scale : 1;
        var width = (int)Math.Round(ActualWidth * scale);
        var height = (int)Math.Round(ActualHeight * scale);
        var gap = (int)Math.Round(Gap * scale);
        var work = area.WorkArea;
        var left = Math.Max(work.Left, work.Left + work.Width - gap - width);
        var top = Math.Max(work.Top, work.Top + work.Height - gap - height);
        if (!NativeMethods.GetWindowRect(own, out var now) || now.Left != left || now.Top != top || now.Right - now.Left != width || now.Bottom - now.Top != height)
        {
            ScreenGeometry.MoveToPixels(this, new PixelRect(left, top, width, height));
        }
    }

    private void Hide_Click(object sender, RoutedEventArgs e) => _transfers.Dismiss();

    private void CancelRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string key)
        {
            _transfers.Cancel(key);
        }
    }

    /// <summary>Alt+F4 hides it as its ✕ does; it is closed only with the program.</summary>
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_closing)
        {
            e.Cancel = true;
            _transfers.Dismiss();
        }
    }
}
