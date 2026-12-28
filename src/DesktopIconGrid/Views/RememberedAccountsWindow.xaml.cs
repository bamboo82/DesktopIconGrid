using System.Windows;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Resources;

namespace DesktopIconGrid.Views;

/// <summary>A remembered account as its window lists it.</summary>
public sealed record RememberedAccountRow(string Target, string User)
{
    public string RemoveName => string.Format(Strings.Drives_RemoveAccountOf, Target);
}

/// <summary>已記住的帳號 (0.20.0 plan 52 WP3): the servers and user names the bar remembers a password for, each removable.</summary>
public partial class RememberedAccountsWindow : Window
{
    private readonly IAccountMemory _accounts;

    public RememberedAccountsWindow(IAccountMemory accounts)
    {
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        InitializeComponent();
        DialogTheme.Apply(this);
        ShowRows();
    }

    private void ShowRows()
    {
        var rows = _accounts.List().Select(entry => new RememberedAccountRow(entry.Target, entry.User)).ToList();
        AccountRows.ItemsSource = rows;
        NoneText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string target)
        {
            _accounts.Forget(target);
            ShowRows();
            CloseButton.Focus(); // its button is gone
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
