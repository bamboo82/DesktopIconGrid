using System.Globalization;
using System.Windows;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.Views;

/// <summary>
/// What a Computer icon's click opens (0.18.0 plan 42 WP3): the icon's caption (and <em>(this PC)</em> on its own PC), the
/// PC's addresses one per line in a box to select from and a Copy button for all of them, when its card was updated, and
/// whether it is gone from Neighbors. While files go to the PC directly (0.19.0 plan 44 WP4), how far they are, and
/// Cancel. Under the name, online or offline while the direct connection is on, and <em>Send files…</em> beside Copy
/// (WP6).
/// </summary>
public partial class ComputerWindow : Window
{
    private readonly PcSends? _sends;
    private readonly string? _peerId;

    /// <param name="openLog">Opens the connection log on a PC's lines (0.19.0 plan 47 W2.1); none hides 連線記錄….</param>
    public ComputerWindow(string name, ComputerView view, DateTimeOffset now, TimeZoneInfo zone, PcSends? sends = null, string? peerId = null, Action<string?>? openLog = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        InitializeComponent();
        DialogTheme.Apply(this);
        Title = name;
        NameLine.Text = view.IsThisPc ? name + " " + Strings.Computer_ThisPc : name;
        StateLine.Text = view.Online switch { true => Strings.Neighbors_Online, false => Strings.Neighbors_Offline, null => string.Empty };
        StateLine.Visibility = view.Online is null ? Visibility.Collapsed : Visibility.Visible;
        NotReceivingLine.Visibility = ComputerHandler.NotReceiving(view) ? Visibility.Visible : Visibility.Collapsed;
        _name = name;
        var addresses = view.Card?.Addresses ?? [];
        AddressBox.Text = addresses.Count > 0 ? string.Join(Environment.NewLine, addresses) : Strings.Neighbors_NoAddress;
        AddressBox.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, name);
        CopyButton.IsEnabled = addresses.Count > 0;
        if (view.Card?.Updated is { } updated)
        {
            UpdatedLine.Text = string.Format(CultureInfo.CurrentCulture, Strings.Neighbors_Updated, NeighborMapViewModel.UpdatedWords(updated, now, zone));
            UpdatedLine.ToolTip = TimeZoneInfo.ConvertTime(updated, zone).DateTime.ToString("F", CultureInfo.CurrentCulture);
        }
        else
        {
            UpdatedLine.Visibility = Visibility.Collapsed;
        }

        AwayLine.Visibility = view.IsAway ? Visibility.Visible : Visibility.Collapsed;
        _sends = sends;
        _peerId = peerId;
        if (sends is not null)
        {
            ShowSending();
            sends.Changed += OnSendingChanged;
            Closed += (_, _) => sends.Changed -= OnSendingChanged;
        }

        _openLog = openLog;
        ConnectionLogButton.Visibility = openLog is null || peerId is null || view.IsThisPc ? Visibility.Collapsed : Visibility.Visible;
        SendFilesButton.Visibility = sends is null || peerId is null || view.IsThisPc ? Visibility.Collapsed : Visibility.Visible;
        SendFilesButton.ToolTip = Strings.Computer_NotReachable;
        if (SendFilesButton.Visibility == Visibility.Visible)
        {
            Loaded += async (_, _) =>
            {
                try
                {
                    ShowReachable(await sends!.IsReachableAsync(peerId!));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    DesktopIconGrid.Core.Diagnostics.AppLog.Default.Debug("Direct", $"Whether the PC takes files could not be told: {ex.Message}"); // greyed it stays
                }
            };
        }
    }

    private string _name = string.Empty;
    private readonly Action<string?>? _openLog;

    /// <summary>連線記錄…: the log on this PC's lines, beside this window (which stays open).</summary>
    private void ConnectionLog_Click(object sender, RoutedEventArgs e)
    {
        if (_peerId is not null)
        {
            _openLog?.Invoke(_peerId);
        }
    }

    /// <summary>Whether <em>Send files…</em> can be used: the PC is online, or takes files through the sync place.</summary>
    internal void ShowReachable(bool reachable)
    {
        SendFilesButton.IsEnabled = reachable;
        SendFilesButton.ToolTip = reachable ? null : Strings.Computer_NotReachable;
    }

    /// <summary>Windows' file picker, several files at once; they go as files dropped on the icon go.</summary>
    private async void SendFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true, CheckFileExists = true, Title = Strings.Computer_SendFiles.TrimEnd('…', '.') };
        if (_sends is null || _peerId is null || picker.ShowDialog(this) != true || picker.FileNames.Length == 0)
        {
            return;
        }

        try
        {
            await _sends.SendAndTellAsync(_peerId, _name, picker.FileNames);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DesktopIconGrid.Core.Diagnostics.AppLog.Default.Warning("Direct", $"Files could not be sent from the Computer window: {ex.Message}"); // async void: nothing escapes
        }
    }

    private void OnSendingChanged(object? sender, string peerId)
    {
        if (string.Equals(peerId, _peerId, StringComparison.OrdinalIgnoreCase))
        {
            ShowSending();
        }
    }

    private void ShowSending()
    {
        var sending = _sends?.Sending(_peerId);
        SendingRow.Visibility = sending is null ? Visibility.Collapsed : Visibility.Visible;
        if (sending is not null)
        {
            SendingLine.Text = ComputerHandler.SendingLine(sending);
            CancelSendingButton.IsEnabled = !sending.IsCancelled;
        }
    }

    private void CancelSending_Click(object sender, RoutedEventArgs e)
    {
        _sends?.Sending(_peerId)?.Cancel();
        ShowSending();
    }

    /// <summary>Every address, one per line, as the box shows them.</summary>
    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(AddressBox.Text);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // another program holds the clipboard: nothing is copied
        }
    }
}
