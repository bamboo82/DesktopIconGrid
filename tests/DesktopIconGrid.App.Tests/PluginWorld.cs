using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>A bar in a window on the WPF thread, with its plugins. Its members are called from the test's thread, unless they say else.</summary>
internal sealed class PluginWorld : IDisposable
{
    private readonly WpfThread _wpf;

    public PluginWorld(WpfThread wpf, bool isAdministrator = false)
    {
        _wpf = wpf;
        Folder = Directory.CreateTempSubdirectory("dig-tiles-").FullName;
        (PluginTileHandler, TestBar, PluginHosts, Window, Core.Sync.SyncService)? made = null;
        wpf.Invoke(() =>
        {
            TestBar? bar = null;
            var handler = new PluginTileHandler(() => null, Dispatcher.CurrentDispatcher)
            {
                AskApproval = (title, intro, details, button) => bar!.Dialogs.ConfirmApproval(title, intro, details, button),
                Notify = (title, text) => bar!.Dialogs.Inform(title, text),
                ShowWindow = viewModel => Answer(viewModel),
                ShowPlugins = PluginsAsked.Add,
            };
            bar = new TestBar(Folder, new LauncherModel(), forPlugins: handler);
            Resize(bar, 48); // at which captions are drawn
            var settings = Sync;
            var auth = new Core.Sync.GoogleAuthorization(new HttpClient(), new Core.Sync.InMemoryTokenStore(), () => settings.Credentials, _ => Task.CompletedTask);
            var sync = new Core.Sync.SyncService(auth, new SyncWindowStates.EmptyDrive(), settings, () => SaveSync());
            var hosts = new PluginHosts(bar.ViewModel, sync, TileTrust, (_, _) => { }, Dispatcher.CurrentDispatcher, Folder, Path.Combine(AppContext.BaseDirectory, "DesktopIconGrid.exe"), isAdministrator);
            handler.Use(hosts);
            hosts.OffersChanged += (_, _) =>
            {
                bar.ViewModel.SpecialIcons.PluginKinds = [.. hosts.Offers.Select(offer => new PluginKindHandler(handler, offer))]; // as the app does
                bar.ViewModel.SpecialIcons.PluginsWaiting = hosts.Waiting;
            };
            var window = new Window { Width = 700, Height = 700, Content = new IconGridControl { DataContext = bar.ViewModel.RootItems } };
            window.Show();
            made = (handler, bar, hosts, window, sync);
        });
        (Handler, Bar, Hosts, Window, _service) = made!.Value;
    }

    private readonly Core.Sync.SyncService _service;

    /// <summary>Where this PC's bar looks beyond itself, once a test asks for it.</summary>
    public PluginExchange? Exchange { get; private set; }

    public PluginDesk Desk => new(Hosts, Bar.ViewModel, Exchange);

    /// <summary>What the exchange told of.</summary>
    public List<Notice> Notices { get; } = [];

    /// <summary>As the app makes it, with a sync folder or none.</summary>
    public PluginExchange UseExchange(string? syncFolder, IPluginPeers? peers = null)
    {
        Sync.SyncFolder = syncFolder;
        _wpf.Invoke(() => Exchange = new PluginExchange(Hosts, Bar.ViewModel, _service, new PluginInbox(Folder, new PluginArrivals(Path.Combine(Folder, PluginArrivals.FileName))), Notices.Add, Dispatcher.CurrentDispatcher) { Peers = peers });
        return Exchange!;
    }

    public string Folder { get; }

    /// <summary>For what is not the bar's own.</summary>
    public string Beside { get; } = Directory.CreateTempSubdirectory("dig-beside-").FullName;

    public Core.Sync.SyncSettings Sync { get; } = new();

    /// <summary>What writing the sync settings does.</summary>
    public Action SaveSync { get; set; } = () => { };

    /// <summary>At which plugins the window 插件 was asked for.</summary>
    public List<string> PluginsAsked { get; } = [];

    public CommandTrust TileTrust { get; } = new(null);

    public PluginTileHandler Handler { get; }

    public TestBar Bar { get; }

    public PluginHosts Hosts { get; }

    public Window Window { get; }

    /// <summary>What the user does with the next Properties; on the WPF thread.</summary>
    public Func<PluginTileViewModel, bool> Answer { get; set; } = _ => false;

    public static IEnumerable<DependencyObject> Descendants(DependencyObject root) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root)).Select(i => VisualTreeHelper.GetChild(root, i)).SelectMany(child => Descendants(child).Prepend(child));

    /// <summary>On the WPF thread.</summary>
    public static void Resize(TestBar bar, int iconSize)
    {
        var settings = bar.Model.Settings.Clone();
        settings.IconSize = iconSize;
        bar.ViewModel.ApplySettings(settings);
    }

    public static IEnumerable<DependencyObject> Ancestors(DependencyObject element)
    {
        for (var node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            yield return node;
        }
    }

    public void Begin() => _wpf.Invoke(Hosts.Begin);

    public void Settle() => _wpf.Settle();

    public SpecialIconItem Add(SpecialIconItem tile)
    {
        _wpf.Invoke(() =>
        {
            Bar.Model.Add(tile);
            Bar.ViewModel.RootItems.Sync();
        });
        return tile;
    }

    public PluginApproval Install(string build, bool isApproved)
    {
        var file = Path.Combine(Folder, Guid.NewGuid().ToString("N") + PluginPackage.Extension);
        PluginPacker.Pack(build, file);
        using var package = PluginPackage.Open(file);
        var approval = Hosts.Store.Install(package).Approval;
        if (isApproved)
        {
            Hosts.Trust.Approve(approval);
        }

        Hosts.Runner.Refresh();
        return approval;
    }

    public string Name(PluginApproval approval) => PluginCatalog.Known(Hosts.Store, Hosts.Trust).First(plugin => plugin.Place.Id == approval.Id).Manifest.Name.For(System.Globalization.CultureInfo.CurrentUICulture);

    /// <summary>As the window 插件 will: its approvals, then its host, then its files. On any thread.</summary>
    public void Remove(string id)
    {
        Hosts.Trust.RemovePlugin(id, TileTrust);
        Hosts.Runner.Refresh();
        for (var end = Environment.TickCount64 + 30_000; !Hosts.Store.Remove(id) || Hosts.Store.List().Any(plugin => plugin.Id == id); Thread.Sleep(50))
        {
            Assert.True(Environment.TickCount64 < end, "its files are still in use");
        }

        Hosts.Runner.Refresh();
    }

    public string CopyOf(string build)
    {
        var target = Directory.CreateDirectory(Path.Combine(Beside, "build")).FullName; // not in the data folder, which is refused
        foreach (var file in Directory.GetFiles(build, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(target, Path.GetRelativePath(build, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        return target;
    }

    public void Approve(SpecialIconItem tile) => TileTrust.ApprovePluginTile(PluginTile.Parse(tile.Kind)!.HashOf(tile.Settings, null)!, PluginTile.Parse(tile.Kind)!.Id);

    public void KeepSecret(SpecialIconItem tile, string field, string value)
    {
        var kind = PluginTile.Parse(tile.Kind)!;
        Assert.True(Hosts.Secrets.Keep(kind.Id, tile.Id, field, value, kind.HashOf(Model(tile).Settings, null)!));
    }

    /// <summary>What the plugin would be given with the settings the tile has now.</summary>
    public string? SecretOf(SpecialIconItem tile, string field)
    {
        var kind = PluginTile.Parse(tile.Kind)!;
        return Hosts.Secrets.Find(kind.Id, tile.Id, field, kind.HashOf(Model(tile).Settings, null)!);
    }

    public void Change(Action<LocalSettings> change) => _wpf.Invoke(() =>
    {
        var local = Bar.ViewModel.Local.Clone();
        change(local);
        Bar.ViewModel.ApplyLocalSettings(local);
    });

    public IEnumerable<string> Offered(string id) => Hosts.Offers.Where(offer => offer.Manifest.Id == id).Select(offer => offer.Tile.ToString());

    public void Click(SpecialIconItem tile) => _wpf.Invoke(() => Bar.ViewModel.ActivateAndReport(Item(tile), null, ActivationModifiers.None));

    public ItemViewModel Item(SpecialIconItem tile) => Bar.ViewModel.RootItems.Items.Single(item => item.Id == tile.Id);

    /// <summary>The item as it is now: an edit puts another in its place.</summary>
    public SpecialIconItem Model(SpecialIconItem tile) => (SpecialIconItem)Item(tile).Model;

    /// <summary>On the WPF thread.</summary>
    public PluginFaceView ViewOf(SpecialIconItem tile) => Descendants(Window).OfType<PluginFaceView>().Single(view => view.DataContext is ItemViewModel item && item.Id == tile.Id);

    public string? TextOf(SpecialIconItem tile) => Item(tile) is { ShowsGauge: true } item ? item.Gauge!.LabelText?.Replace('\n', ' ') : null;

    public void UntilText(SpecialIconItem tile, string text) => Until(() => TextOf(tile) == text, $"no {text}");

    public void UntilFace(SpecialIconItem tile) => Until(() => Item(tile).PluginLook is { IsPuzzle: false }, $"{tile.Name} has no face");

    public void ExpectPuzzle(SpecialIconItem tile, bool isGrey, PluginMark mark, string toolTip) => Until(
        () => Item(tile) is { ShowsGauge: false, ShowsImage: false, PluginLook: { IsPuzzle: true } look } item && look.IsGrey == isGrey && look.Mark == mark && item.ToolTipText == $"{item.Name}\n{toolTip}",
        $"{tile.Name} does not say: {toolTip}");

    public void Until(Func<bool> isSo, string what)
    {
        for (var end = Environment.TickCount64 + 30_000; ; Thread.Sleep(10))
        {
            var isNow = false;
            _wpf.Invoke(() => isNow = isSo());
            if (isNow)
            {
                return;
            }

            Assert.True(Environment.TickCount64 < end, what);
            _wpf.Settle();
        }
    }

    public void Dispose()
    {
        _wpf.Invoke(() =>
        {
            Window.Close();
            Exchange?.Dispose();
            Hosts.Dispose();
            Bar.Dispose();
        });
        try
        {
            Directory.Delete(Folder, recursive: true);
            Directory.Delete(Beside, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the machine is thrown away
        }
    }
}
