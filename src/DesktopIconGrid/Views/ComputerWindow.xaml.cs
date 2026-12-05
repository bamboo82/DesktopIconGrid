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
/// Cancel.
/// </summary>
public partial class ComputerWindow : Window
{
    private readonly ComputerSends? _sends;
    private readonly string? _peerId;

    public ComputerWindow(string name, ComputerView view, DateTimeOffset now, TimeZoneInfo zone, ComputerSends? sends = null, string? peerId = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        InitializeComponent();
        DialogTheme.Apply(this);
        Title = name;
        NameLine.Text = view.IsThisPc ? name + " " + Strings.Computer_ThisPc : name;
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
