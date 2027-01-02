using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;
using Microsoft.Win32;

namespace DesktopIconGrid.Views;

/// <summary>The window 插件 (0.21.0 plan 56). One of it at a time (<see cref="DialogService.ShowPlugins"/>), beside the bar.</summary>
public partial class PluginsWindow : Window
{
    private readonly PluginDesk _desk;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _searches = new() { Interval = TimeSpan.FromMinutes(10) };
    private readonly WindowSize _own;
    private int _questions;

    internal PluginsWindow(PluginDesk desk)
    {
        _desk = desk ?? throw new ArgumentNullException(nameof(desk));
        InitializeComponent();
        _own = new WindowSize((int)Width, (int)Height);
        if (desk.Bar.Local.PluginsWindow is { } size)
        {
            (Width, Height) = (Math.Max(size.Width, MinWidth), Math.Max(size.Height, MinHeight));
        }

        DialogTheme.Apply(this); // makes the size larger with the text
        DialogTheme.BaseListBoxRows(PluginRows, (Style)Resources["PluginRowStyle"]);
        WorkAreaFit.Attach(this);
        ViewModel = new PluginsViewModel(desk)
        {
            AskApproval = question => Ask(() => new PluginApprovalWindow(question) { Owner = this }.ShowDialog() == true),
            Confirm = (title, text) => Ask(() => MessageBox.Show(this, text, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes),
            AskRemove = (name, isFolder, sharesData) => Ask(() => PluginRemoveWindow.Ask(this, name, isFolder, sharesData)),
            AskExportFile = name => Ask(() => AskExportFile(name)),
            ShowLog = id => ShowLog?.Invoke(id),
        };
        DataContext = ViewModel;
        SendButton.Content = Strings.Plugins_Send + " \u25BE";
        _timer.Tick += (_, _) => ViewModel.Tick();
        _searches.Tick += (_, _) => Run(ViewModel.SearchAsync);
        Loaded += (_, _) =>
        {
            _timer.Start();
            _searches.Start();
            Run(async () =>
            {
                await ViewModel.RefreshAsync(); // what is here, at once; the other places may take their time
                FocusSelected();
                await ViewModel.SearchAsync();
            });
        };
        Closing += (_, _) => KeepSize();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _searches.Stop();
            ViewModel.Close();
        };
    }

    internal PluginsViewModel ViewModel { get; }

    /// <summary>Opens the log at one plugin's lines.</summary>
    public Action<string>? ShowLog { get; init; }

    /// <summary>A question of its own is open over it.</summary>
    internal bool IsAsking => _questions > 0;

    /// <summary>Not disabled by a dialog that stands over the bar (Windows' own state, which WPF's <c>IsEnabled</c> does not show).</summary>
    internal bool IsEnabledNow => new WindowInteropHelper(this).Handle is var handle && (handle == IntPtr.Zero || IsWindowEnabled(handle));

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr window);

    /// <summary>What a click or a key begins: nothing that goes wrong in it ends the bar (review 93 X3).</summary>
    private async void Run(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ViewModel.Fail(ex);
        }
    }

    private T Ask<T>(Func<T> ask)
    {
        _questions++;
        try
        {
            return ask();
        }
        finally
        {
            _questions--;
        }
    }

    /// <summary>The size as it is at the text size 100 %, when it was changed; a maximised window keeps the one before.</summary>
    private void KeepSize()
    {
        var bounds = WindowState == WindowState.Normal ? new Size(ActualWidth, ActualHeight) : RestoreBounds.Size;
        if (bounds.IsEmpty || bounds.Width < 1)
        {
            return;
        }

        var size = new WindowSize((int)Math.Round(bounds.Width / UiFonts.TextFactor), (int)Math.Round(bounds.Height / UiFonts.TextFactor));
        var kept = size == _own ? null : size;
        if (kept != _desk.Bar.Local.PluginsWindow)
        {
            _desk.Change(local => local.PluginsWindow = kept);
        }
    }

    private string? AskExportFile(string name)
    {
        var dialog = new SaveFileDialog { Title = Strings.Plugins_ExportTitle, FileName = name, Filter = FileFilter, AddExtension = true, DefaultExt = PluginPackage.Extension };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private static string FileFilter => $"{Strings.Plugins_FileType} (*{PluginPackage.Extension})|*{PluginPackage.Extension}";

    private void FocusSelected()
    {
        if (ViewModel.Selected is { } row && IsActive)
        {
            PluginRows.ScrollIntoView(row);
            PluginRows.UpdateLayout();
            (PluginRows.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
        }
    }

    private void File_Click(object sender, RoutedEventArgs e) => Run(async () =>
    {
        var dialog = new OpenFileDialog { Title = Strings.Plugins_FromFileTitle, Filter = FileFilter, Multiselect = true };
        if (Ask(() => dialog.ShowDialog(this)) == true)
        {
            await ViewModel.OpenFilesAsync(dialog.FileNames);
        }
    });

    private void Folder_Click(object sender, RoutedEventArgs e) => Run(async () =>
    {
        var dialog = new OpenFolderDialog { Title = Strings.Plugins_FromFolderTitle, Multiselect = false };
        if (Ask(() => dialog.ShowDialog(this)) == true)
        {
            await ViewModel.OpenFolderAsync(dialog.FolderName);
        }
    });

    private void Search_Click(object sender, RoutedEventArgs e) => Run(async () =>
    {
        var dialog = new OpenFolderDialog { Title = Strings.Plugins_AddFolderTitle, Multiselect = false };
        if (Ask(() => dialog.ShowDialog(this)) == true)
        {
            await ViewModel.SearchFolderAsync(dialog.FolderName);
        }
    });

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        var menu = SendMenu();
        menu.PlacementTarget = SendButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    /// <summary>The PCs that are connected now; one that cannot take a plugin says why.</summary>
    internal ContextMenu SendMenu()
    {
        var menu = new ContextMenu();
        foreach (var peer in ViewModel.Peers())
        {
            var item = new MenuItem { Header = new TextBlock { Text = peer.Takes ? peer.Name : string.Format(Strings.Plugins_SendTooOld, peer.Name) }, IsEnabled = peer.Takes };
            item.Click += (_, _) => Run(() => ViewModel.SendAsync(peer));
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = Strings.Plugins_SendNobody, IsEnabled = false });
        }

        return menu;
    }

    private void Update_Click(object sender, RoutedEventArgs e) => Run(ViewModel.UpdateAsync);

    private void DeleteShared_Click(object sender, RoutedEventArgs e) => Run(ViewModel.DeleteSharedAsync);

    private void Step_Click(object sender, RoutedEventArgs e) => Run(ViewModel.StepAsync);

    private void Switch_Click(object sender, RoutedEventArgs e) => ViewModel.Switch();

    private void Restart_Click(object sender, RoutedEventArgs e) => ViewModel.Restart();

    private void Export_Click(object sender, RoutedEventArgs e) => Run(ViewModel.ExportAsync);

    private void Log_Click(object sender, RoutedEventArgs e) => ViewModel.OpenLog();

    private void Remove_Click(object sender, RoutedEventArgs e) => Run(RemoveAsync);

    private async Task RemoveAsync()
    {
        await ViewModel.RemoveAsync();
        FocusSelected();
    }

    private void AddTile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PluginKindLine kind)
        {
            ViewModel.AddTile(kind);
        }
    }

    private void PluginRows_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(PluginRows, source) is ListBoxItem && ViewModel is { HasStep: true, CanInstall: true })
        {
            Run(ViewModel.StepAsync);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            Run(async () =>
            {
                await ViewModel.RefreshAsync();
                await ViewModel.SearchAsync();
            });
        }
        else if (e.Key == Key.Delete && PluginRows.IsKeyboardFocusWithin && ViewModel.CanRemove)
        {
            e.Handled = true;
            Run(RemoveAsync);
        }
        else if (e.Key == Key.Enter && PluginRows.IsKeyboardFocusWithin && ViewModel is { HasStep: true, CanInstall: true })
        {
            e.Handled = true;
            Run(ViewModel.StepAsync);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private static string[] FilesIn(DragEventArgs e) => e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files ? files : [];

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = ViewModel.CanInstall && FilesIn(e).Any(file => file.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase)) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var files = FilesIn(e);
        Run(() => ViewModel.DropFilesAsync(files));
    }
}
