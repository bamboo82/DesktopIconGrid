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
        var version = typeof(PluginHosts).Assembly.GetName().Version!;
        Store = new PluginStore(dataDirectory, new PluginVersion(version.Major, version.Minor, version.Build));
        Trust = new PluginTrust(Path.Combine(dataDirectory, PluginTrust.FileName));
        Secrets = new PluginSecrets(new ProtectedAccountMemory(Path.Combine(dataDirectory, PluginSecrets.FileName), new DpapiSecretProtector(DpapiSecretProtector.PluginSecrets)));
        Runner = new PluginRunner(new PluginRunnerParts(Store, Trust, tileTrust, Secrets, RulesNow, () => _choices, this, program is null ? null : folder => new PluginProcess(program, folder), dataDirectory, AppLog.Default, TimeProvider.System));
        bar.LayoutChanged += OnLayoutChanged;
        bar.LayoutReplaced += OnLayoutChanged;
        bar.SettingsChanged += OnLookChanged;
        bar.LocalChanged += OnChoicesChanged;
        bar.PropertyChanged += OnBarChanged;
    }

    public PluginStore Store { get; }

    public PluginTrust Trust { get; }

    public PluginSecrets Secrets { get; }

    public PluginRunner Runner { get; }

    public bool IsAdministrator { get; }

    public string Language => _look.Language;

    public PluginTheme Theme => _look.Theme;

    public int PictureSize => _look.PictureSize;

    public IReadOnlyList<BarItem> Items => _items;

    /// <summary>The bar's exe; <see langword="null"/> when it runs as <c>dotnet DesktopIconGrid.dll</c>, whose process is no host.</summary>
    internal static string? HostProgram(string? processPath) => Path.GetFileNameWithoutExtension(processPath)?.Equals("dotnet", StringComparison.OrdinalIgnoreCase) == false ? processPath : null;

    /// <summary>Once the bar shows.</summary>
    public void Begin()
    {
        FollowLayout();
        ForgetSecrets(); // of a tile removed just before the last end
        _ = Task.Run(() =>
        {
            Store.CleanUp(); // before any host starts
            Runner.Begin();
        });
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
        Runner.Dispose();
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

    /// <summary>Where files from elsewhere arrive now: Downloads too, which takes the receive folder's place when that fails.</summary>
    private PluginFolderRules RulesNow() => new(new PluginDrives(), [.. new[] { _sync.Settings.SyncFolder, ReceiveFolder.Expand(_sync.Settings.ReceiveFolder), InboxService.DownloadsPath() }.OfType<string>()]);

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
        _choices = ChoicesNow();
        Runner.Refresh();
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
