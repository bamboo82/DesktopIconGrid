using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;
using Microsoft.Win32;

namespace DesktopIconGrid.Views;

/// <summary>The 磁碟機對應 window (0.20.0 plan 52 WP3). One of it at a time (<see cref="DialogService.ShowDrives"/>), beside the bar.</summary>
public partial class DriveMappingWindow : Window
{
    private readonly DriveService _drives;

    private readonly Action<char> _open;

    /// <param name="confirm">Asks a question; by default a message box whose default is No.</param>
    /// <param name="open">Opens a drive in File Explorer.</param>
    public DriveMappingWindow(DriveService drives, Func<string, string, bool>? confirm = null, Action<char>? open = null)
    {
        _drives = drives ?? throw new ArgumentNullException(nameof(drives));
        _open = open ?? (letter => ShellHelper.OpenDrive(letter));
        InitializeComponent();
        DialogTheme.Apply(this);
        DialogTheme.BaseListBoxRows(DriveRows, (Style)Resources["DriveRowStyle"]); // the look's own row, selection and all
        WorkAreaFit.Attach(this);
        ViewModel = new DriveMappingViewModel(drives, confirm ?? Ask);
        ViewModel.PasswordCleared += (_, _) => PasswordBox.Clear();
        DataContext = ViewModel;
        Loaded += (_, _) =>
        {
            _ = drives.RefreshAsync(); // what is there now, off this thread
            _ = drives.ForAdministrators?.RefreshAsync();
        };
        Closed += (_, _) =>
        {
            PasswordBox.Clear();
            ViewModel.Close();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !LetterBox.IsDropDownOpen)
            {
                e.Handled = true;
                Close();
            }
        };
    }

    internal DriveMappingViewModel ViewModel { get; }

    public void Select(char letter)
    {
        ViewModel.Select(letter);
        DriveRows.ScrollIntoView(ViewModel.Selected);
    }

    private static DriveRow? RowAt(object source) =>
        source is DependencyObject element && ItemsControl.ContainerFromElement(null, element) is ListBoxItem { DataContext: DriveRow row } ? row : null;

    /// <summary>
    /// A click on 新增磁碟機… goes on to the path. After the release, so the row's own press does not take the focus back;
    /// the arrow keys only pass over the row, and Enter goes on from it.
    /// </summary>
    private void DriveRows_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (RowAt(e.OriginalSource) is { IsNew: true })
        {
            PathBox.Focus();
        }
    }

    private void DriveRows_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && RowAt(e.OriginalSource) is { CanOpen: true } row)
        {
            e.Handled = true;
            _open(row.Letter);
        }
    }

    private void DriveRows_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = Entered(ViewModel.Selected);
        }
    }

    /// <summary>Enter on a row: the last one's goes on to the path, a connected one's opens its drive (review 72 F3).</summary>
    internal bool Entered(DriveRow row)
    {
        if (row.IsNew)
        {
            PathBox.Focus();
        }
        else if (row.CanOpen)
        {
            _open(row.Letter);
        }

        return row.IsNew || row.CanOpen;
    }

    private bool Ask(string title, string message) =>
        MessageBox.Show(this, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void PasswordBox_PasswordChanged(object sender, RoutedEventArgs e) => ViewModel.Password = PasswordBox.Password;

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Strings.Drives_Browse, Multiselect = false };
        if (DrivePaths.KindOf(ViewModel.Path) == DriveKind.Subst && Directory.Exists(ViewModel.Path))
        {
            dialog.InitialDirectory = ViewModel.Path; // never a network path here: it could hold the window
        }

        if (dialog.ShowDialog(this) == true)
        {
            ViewModel.Path = dialog.FolderName;
        }
    }

    private async void Add_Click(object sender, RoutedEventArgs e) => await ViewModel.AddAsync();

    private async void Save_Click(object sender, RoutedEventArgs e) => await ViewModel.SaveAsync();

    private async void Remove_Click(object sender, RoutedEventArgs e) => await ViewModel.RemoveAsync();

    private async void Connect_Click(object sender, RoutedEventArgs e) => await ViewModel.ConnectOrDisconnectAsync();

    private async void ElevatedUpdate_Click(object sender, RoutedEventArgs e) => await ViewModel.SetElevatedAsync(true);

    private void Accounts_Click(object sender, RoutedEventArgs e)
    {
        new RememberedAccountsWindow(_drives.Accounts) { Owner = this }.ShowDialog();
        ViewModel.LookForRemembered();
    }
}
