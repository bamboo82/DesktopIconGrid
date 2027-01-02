using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.Services;

/// <summary>
/// The bar's plugins (plan 56): gives Core's <see cref="PluginRunner"/> the bar's tiles, look and choices, and real processes. Until a
/// plugin's tile is on the bar it does nothing. The runner asks on threads of its own, so what it may ask of the bar is taken down
/// here, on the bar's thread, whenever it may have changed.
/// </summary>
internal sealed class PluginHosts : IPluginBar, IDisposable
{
    private readonly LauncherViewModel _bar;
    private readonly SyncService _sync;
    private readonly Action<string, string> _notify;
    private readonly Dispatcher _dispatcher;
    private volatile Look _look;
    private volatile PluginChoices _choices;
    private volatile IReadOnlyList<BarItem> _items = [];
    private HashSet<Guid> _tiles = [];
    private readonly Dictionary<string, long> _stopNotices = [];
    private int _offersAsked;

    /// <param name="notify">Shows a notice: its title and its text.</param>
    /// <param name="program">The exe that is a host when asked, the bar's own; none when that is not what runs (<see cref="HostProgram"/>).</param>
    public PluginHosts(LauncherViewModel bar, SyncService sync, CommandTrust tileTrust, Action<string, string> notify, Dispatcher dispatcher, string dataDirectory, string? program, bool isAdministrator)
    {
        _bar = bar;
        _sync = sync;
        _notify = notify;
        _dispatcher = dispatcher;
        _look = LookNow();
        _choices = ChoicesNow();
        IsAdministrator = isAdministrator;
        HasProgram = program is not null;
        DataDirectory = dataDirectory;
        TileTrust = tileTrust;
        var version = typeof(PluginHosts).Assembly.GetName().Version!;
        Store = new PluginStore(dataDirectory, new PluginVersion(version.Major, version.Minor, version.Build));
        Trust = new PluginTrust(Path.Combine(dataDirectory, PluginTrust.FileName));
        Secrets = new PluginSecrets(new ProtectedAccountMemory(Path.Combine(dataDirectory, PluginSecrets.FileName), new DpapiSecretProtector(DpapiSecretProtector.PluginSecrets)));
        Catalog = () => PluginCatalog.Known(Store, Trust);
        Runner = new PluginRunner(new PluginRunnerParts(Store, Trust, tileTrust, Secrets, RulesNow, () => _choices, this, program is null ? null : folder => new PluginProcess(program, folder), dataDirectory, AppLog.Default, TimeProvider.System));
        Runner.PluginStopped += OnPluginStopped;
        bar.LayoutChanged += OnLayoutChanged;
        bar.LayoutReplaced += OnLayoutChanged;
        bar.SettingsChanged += OnLookChanged;
        bar.LocalChanged += OnChoicesChanged;
        bar.PropertyChanged += OnBarChanged;
        Trust.Changed += OnTrustChanged;
    }

    /// <summary>Raised on the bar's thread when <see cref="Offers"/> changed.</summary>
    public event EventHandler? OffersChanged;

    /// <summary>Raised on the bar's thread when <see cref="Found"/> changed.</summary>
    public event EventHandler? FoundChanged;

    /// <summary>The ids of which a package was found that could be installed (<see cref="PluginExchange"/>).</summary>
    public IReadOnlySet<string> Found { get; private set; } = new HashSet<string>();

    /// <summary>The kinds of which a tile can be added: those of plugins that are approved and would run now.</summary>
    public IReadOnlyList<PluginOffer> Offers { get; private set; } = [];

    /// <summary>The plugins that are here and wait for their approval on this PC; known when <see cref="Offers"/> is.</summary>
    public IReadOnlyList<PluginManifest> Waiting { get; private set; } = [];

    public CommandTrust TileTrust { get; }

    /// <summary>What is installed; tests have others.</summary>
    internal Func<IReadOnlyList<KnownPlugin>> Catalog { get; set; }

    public PluginStore Store { get; }

    public PluginTrust Trust { get; }

    public PluginSecrets Secrets { get; }

    public PluginRunner Runner { get; }

    public bool IsAdministrator { get; }

    /// <summary>False when the bar was not started from its own exe, and so has no host to run a plugin in.</summary>
    public bool HasProgram { get; }

    public string DataDirectory { get; }

    /// <summary>Tests have a PC with other drives.</summary>
    internal IPluginDrives Drives { get; set; } = new PluginDrives();

    /// <summary>Shows a notice of the bar's own about a plugin.</summary>
    public Action<Notice>? ShowNotice { get; set; }

    public string Language => _look.Language;

    public PluginTheme Theme => _look.Theme;

    public int PictureSize => _look.PictureSize;

    public IReadOnlyList<BarItem> Items => _items;

    /// <summary>The bar's exe; <see langword="null"/> when it runs as <c>dotnet DesktopIconGrid.dll</c>, whose process is no host.</summary>
    internal static string? HostProgram(string? processPath) => Path.GetFileNameWithoutExtension(processPath)?.Equals("dotnet", StringComparison.OrdinalIgnoreCase) == false ? processPath : null;

    internal void SetFound(IEnumerable<string> ids)
    {
        var found = ids.ToHashSet(StringComparer.Ordinal);
        if (!found.SetEquals(Found))
        {
            Found = found;
            FoundChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Once the bar shows.</summary>
    public void Begin()
    {
        FollowLayout();
        ForgetSecrets(); // of a tile removed just before the last end
        _ = Task.Run(() =>
        {
            try
            {
                Store.CleanUp(); // before any host starts
                PluginCatalog.DropLeftOver(Store, Trust);
            }
            catch (Exception ex)
            {
                AppLog.Default.Error("Plugins", "What an install left behind could not be tidied up", ex);
            }

            Runner.Begin();
        });
        FindOffers();
    }

    /// <summary>
    /// Looks anew at which kinds can be added: after an approval or its end, which every install and removal has, a plugin switched on or off,
    /// and a pause. The files are read on another thread, and the last question's answer counts. Without a plugin or a build folder there
    /// is nothing to read, and nothing is done.
    /// </summary>
    internal void FindOffers()
    {
        var asked = ++_offersAsked;
        var choices = _choices;
        if (IsAdministrator || choices.IsPaused || (choices.BuildFolders.Count == 0 && !Directory.Exists(Store.Root)))
        {
            Take([], []);
            return;
        }

        var rules = RulesNow();
        _ = Task.Run(() =>
        {
            var found = new List<PluginOffer>();
            var waiting = new List<PluginManifest>();
            foreach (var folder in choices.BuildFolders)
            {
                if (PluginBuildFolder.ManifestOf(folder) is not { } manifest)
                {
                    continue;
                }

                if (!Trust.IsFolderApproved(folder, manifest.Id, rules))
                {
                    waiting.Add(manifest);
                }
                else if (!found.Exists(offer => offer.Manifest.Id == manifest.Id))
                {
                    found.AddRange(manifest.Tiles.Select(kind => new PluginOffer(manifest, kind, folder)));
                }
            }

            IReadOnlyList<KnownPlugin> known = [];
            try
            {
                known = Catalog();
            }
            catch (Exception ex)
            {
                AppLog.Default.Error("Plugins", "What is installed could not be read, so its kinds are not offered", ex); // the next change looks again
            }

            foreach (var plugin in known.Where(plugin => plugin.IsApproved).GroupBy(plugin => plugin.Place.Id).Select(group => group.MaxBy(plugin => plugin.Place.Version)!))
            {
                if (!found.Exists(offer => offer.Manifest.Id == plugin.Manifest.Id)) // one in a build folder stands in for it
                {
                    found.AddRange(plugin.Manifest.Tiles.Select(kind => new PluginOffer(plugin.Manifest, kind, null)));
                }
            }

            waiting.AddRange(known.Where(plugin => !plugin.IsApproved).Select(plugin => plugin.Manifest));
            waiting = [.. waiting.Where(manifest => !found.Exists(offer => offer.Manifest.Id == manifest.Id)).DistinctBy(manifest => manifest.Id)];
            found.RemoveAll(offer => choices.Disabled.Contains(offer.Manifest.Id));
            _dispatcher.BeginInvoke(() =>
            {
                if (asked == _offersAsked)
                {
                    Take(found, waiting);
                }
            });
        });

        void Take(IReadOnlyList<PluginOffer> offers, IReadOnlyList<PluginManifest> waiting)
        {
            if (offers.Count > 0 || Offers.Count > 0 || waiting.Count > 0 || Waiting.Count > 0)
            {
                (Offers, Waiting) = (offers, waiting);
                OffersChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>As a click, which nobody can make while a dialog is open.</summary>
    public Task<bool> LaunchAsync(Guid item) => _dispatcher.InvokeAsync(() => !ComponentDispatcher.IsThreadModal && _bar.LaunchById(item)).Task;

    /// <summary>As a double click in Explorer, and like <see cref="LaunchAsync"/> not under a dialog. Only that is asked of the bar's thread: a share may take its time.</summary>
    public async Task<bool> OpenAsync(string target)
    {
        var isPage = PluginOpenTarget.IsPage(target);
        if ((!isPage && !await Task.Run(() => File.Exists(target) || Directory.Exists(target)).ConfigureAwait(false))
            || await _dispatcher.InvokeAsync(() => ComponentDispatcher.IsThreadModal).Task.ConfigureAwait(false))
        {
            return false;
        }

        var result = await Task.Run(() => ProcessLauncher.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = (isPage ? null : Path.GetDirectoryName(target)) ?? string.Empty })).ConfigureAwait(false);
        result.Process?.Dispose();
        return result.Outcome == LaunchOutcome.Started;
    }

    /// <summary>The plugin's name stands first, so that no notice looks like the bar's own.</summary>
    public void Notify(PluginManifest plugin, string title, string text) =>
        _dispatcher.BeginInvoke(() => _notify($"{plugin.Name.For(CultureInfo.CurrentUICulture)}: {title}", text));

    public void Dispose()
    {
        _bar.LayoutChanged -= OnLayoutChanged;
        _bar.LayoutReplaced -= OnLayoutChanged;
        _bar.SettingsChanged -= OnLookChanged;
        _bar.LocalChanged -= OnChoicesChanged;
        _bar.PropertyChanged -= OnBarChanged;
        Trust.Changed -= OnTrustChanged;
        Runner.PluginStopped -= OnPluginStopped;
        Runner.Dispose();
        _bar.FinishLocalSaves(); // what the window 插件 changed last
    }

    /// <summary><c>#RRGGBB</c> of a theme's colour, which may have its opacity in front.</summary>
    internal static string Opaque(string color) => color.Length == 9 ? "#" + color[3..] : color;

    internal static PluginTheme ThemeOf(ThemePalette palette)
    {
        var background = Opaque(palette.Background);
        var rgb = int.Parse(background.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var light = ((rgb >> 16) * 0.299) + (((rgb >> 8) & 0xFF) * 0.587) + ((rgb & 0xFF) * 0.114);
        return new PluginTheme(light < 128, background, Opaque(palette.Foreground), Opaque(palette.Accent));
    }

    private Look LookNow() => new(CultureInfo.CurrentUICulture.Name, ThemeOf(ThemeManager.EffectivePalette(_bar.Palette)), (int)Math.Round(_bar.IconSize * _bar.IconScale));

    private PluginChoices ChoicesNow() => new(_bar.Local.PluginsPaused is true, (_bar.Local.DisabledPlugins ?? []).ToHashSet(StringComparer.Ordinal), [.. _bar.Local.PluginBuildFolders ?? []]);

    internal TimeSpan StopNoticeEvery { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>A plugin that was stopped for good is told of, and only once in a while: one that is tried again and again fails again and again.</summary>
    internal void OnPluginStopped(PluginManifest plugin) => _dispatcher.BeginInvoke(() =>
    {
        if (_stopNotices.TryGetValue(plugin.Id, out var last) && Stopwatch.GetElapsedTime(last) < StopNoticeEvery)
        {
            return;
        }

        _stopNotices[plugin.Id] = Stopwatch.GetTimestamp();
        var name = plugin.Name.For(CultureInfo.CurrentUICulture);
        ShowNotice?.Invoke(new Notice(string.Format(Strings.Plugins_StoppedTitle, name), Strings.Plugins_StoppedText, NoticeKind.Warning, NoticeTarget.PluginLog, plugin.Id));
    });

    /// <summary>On whatever thread approved.</summary>
    private void OnTrustChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(FindOffers);

    /// <summary>Where files from elsewhere arrive now, Downloads too, which takes the receive folder's place when that fails; and the bar's own data.</summary>
    internal PluginFolderRules RulesNow() => new(Drives, [.. new[] { _sync.Settings.SyncFolder, ReceiveFolder.Expand(_sync.Settings.ReceiveFolder), InboxService.DownloadsPath() }.OfType<string>()], DataDirectory);

    private void OnLayoutChanged(object? sender, EventArgs e) => FollowLayout();

    private void FollowLayout()
    {
        var tiles = PluginBarItems.TilesOf(_bar.Model);
        _items = tiles.Count > 0 ? PluginBarItems.Of(_bar.Model) : [];
        Runner.SetTiles(tiles);
        var now = tiles.Select(tile => tile.Id).ToHashSet();
        var isOneGone = !_tiles.IsSubsetOf(now);
        _tiles = now;
        if (isOneGone)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Background, ForgetSecrets); // when it is known whether the removal can be undone
        }
    }

    /// <summary>
    /// A tile's secrets go when it has gone: the layout without it is saved, is known to be the right one, and no undo brings the tile
    /// back any more (<see cref="LauncherViewModel.IsLayoutSettled"/>; asked again when the undo ends). A move takes nothing off the bar.
    /// </summary>
    private void ForgetSecrets()
    {
        if (_bar.IsLayoutSettled)
        {
            Secrets.ForgetAllBut(PluginBarItems.TilesOf(_bar.Model).Select(tile => tile.Id).ToHashSet());
        }
    }

    private void OnChoicesChanged(object? sender, EventArgs e)
    {
        var before = _choices;
        _choices = ChoicesNow();
        Runner.Refresh();
        if (before.IsPaused != _choices.IsPaused || !before.Disabled.SetEquals(_choices.Disabled) || !before.BuildFolders.SequenceEqual(_choices.BuildFolders))
        {
            FindOffers();
        }
    }

    private void OnLookChanged(object? sender, EventArgs e) => FollowLook();

    private void OnBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LauncherViewModel.Palette) or nameof(LauncherViewModel.IconScale))
        {
            FollowLook();
        }
        else if (e.PropertyName == nameof(LauncherViewModel.CanUndoRemove) && !_bar.CanUndoRemove)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Background, ForgetSecrets); // after an undo has put the tile back
        }
    }

    private void FollowLook()
    {
        var now = LookNow();
        if (now != _look)
        {
            _look = now;
            Runner.LookChanged();
        }
    }

    private sealed record Look(string Language, PluginTheme Theme, int PictureSize);
}
