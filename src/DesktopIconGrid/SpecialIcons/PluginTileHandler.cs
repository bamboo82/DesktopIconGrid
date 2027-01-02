using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.SpecialIcons;

/// <summary>A kind of tile an approved plugin has, of which one can be added.</summary>
/// <param name="BuildFolder">Where the plugin runs from in 開發模式.</param>
public sealed record PluginOffer(PluginManifest Manifest, PluginTileKind Kind, string? BuildFolder)
{
    public PluginTile Tile => new(Manifest.Id, Kind.Kind);
}

/// <summary>
/// Every plugin's tile on the bar (0.21.0 plan 56): the one place that knows what each shows, and hands on what the user does with it. A
/// tile follows its plugin by itself, from the puzzle piece to the face and back, so nothing is made anew when a plugin comes, goes or
/// is started again. What a tile keeps (name, place, looks, settings) is the layout's, and nothing here changes it.
/// <para>
/// What plugins show arrives on threads of their own, as often as they like. It is only noted there which tiles changed; the bar's thread
/// draws them together, when it has nothing else to do.
/// </para>
/// </summary>
internal sealed class PluginTileHandler(Func<Window?> ownerProvider, Dispatcher dispatcher) : ISpecialIconHandler
{
    private readonly Dictionary<Guid, List<PluginTileSession>> _sessions = [];
    private readonly ConcurrentDictionary<Guid, bool> _changed = new();
    private PluginHosts? _hosts;
    private int _isDrawing;

    /// <summary>Opens the log on one plugin's lines.</summary>
    public Action<string>? ShowLog { get; init; }

    /// <summary>Asks whether arrived settings may be used: title, introduction, everything the approval covers, the button's text. Cancel is the default.</summary>
    public required Func<string, string, string, string, bool> AskApproval { get; init; }

    /// <summary>A notice: its title and its text.</summary>
    public required Action<string, string> Notify { get; init; }

    /// <summary>Shows a tile's Properties; tests answer in its place.</summary>
    internal Func<PluginTileViewModel, bool>? ShowWindow { get; init; }

    public string Kind => PluginTile.Prefix;

    public string DisplayName => Strings.Special_UnknownName;

    public string Description => Strings.Special_UnknownDesc;

    public bool IsOffered => false;

    public bool HasTextLook => true;

    public bool TakesEveryClick => true;

    public bool HasActionsFirst => true;

    /// <summary>The bar's plugins, once it is made.</summary>
    public void Use(PluginHosts hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        _hosts = hosts;
        hosts.Runner.TileChanged += OnTileChanged;
        Draw(_sessions.Keys);
    }

    /// <summary>
    /// The window 插件 at one plugin. It comes with the next part of plan 56, and this is the one place to open it from; until then only
    /// the log says that it was asked for.
    /// </summary>
    public void OpenPlugins(string id) => AppLog.Default.Info("Plugins", $"The plugins window was asked for, at {id}");

    public SpecialIconItem CreateItem() => new() { Name = DisplayName };

    public GaugeState? CreateState(SpecialIconItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var session = new PluginTileSession(item);
        if (!_sessions.TryGetValue(item.Id, out var sessions))
        {
            _sessions[item.Id] = sessions = [];
        }

        sessions.Add(session);
        session.State.Detached += (_, _) =>
        {
            sessions.Remove(session);
            if (sessions.Count == 0 && _sessions.GetValueOrDefault(item.Id) == sessions)
            {
                _sessions.Remove(item.Id);
            }
        };
        session.Show(ViewOf(item.Id));
        return session.State;
    }

    public string? GetToolTip(SpecialIconItem item)
    {
        var view = ViewOf(item.Id);
        var name = NameOf(item, view);
        return view?.State switch
        {
            null or PluginTileState.Starting => Strings.Plugin_Starting,
            PluginTileState.NotInstalled => string.Format(Strings.Plugin_NotHere, name),
            PluginTileState.WaitsForPlugin => string.Format(Strings.Plugin_Waiting, name),
            PluginTileState.WaitsForSettings => Strings.Plugin_WaitingSettings,
            PluginTileState.NoSuchKind => string.Format(Strings.Plugin_NoSuchKind, name),
            PluginTileState.TooLong => Strings.Plugin_TooLong,
            PluginTileState.Disabled => string.Format(Strings.Plugin_Disabled, name),
            PluginTileState.Paused => Strings.Plugin_Paused,
            PluginTileState.Administrator => Strings.Plugin_Administrator,
            PluginTileState.NoHost => Strings.Plugin_NoHost,
            PluginTileState.Changed => string.Format(Strings.Plugin_Changed, name),
            PluginTileState.Stopped => string.Format(Strings.Plugin_Stopped, name),
            _ => view.Face is null ? Strings.Plugin_Starting : FaceToolTip(item, view.Face) ?? name,
        } + (view is { State: PluginTileState.Running, BuildFolder: not null } ? $"\n{Strings.Plugin_Development}" : string.Empty);
    }

    public string? OriginalName(SpecialIconItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var view = ViewOf(item.Id);
        return PluginTile.Parse(item.Kind) is { } kind && KindOf(view?.Manifest, kind) is { } known ? known.Name.For(CultureInfo.CurrentUICulture) : NameOf(item, view);
    }

    public LaunchResult Activate(SpecialIconItem item, ActivationModifiers modifiers)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_hosts is null || PluginTile.Parse(item.Kind) is not { } kind || ViewOf(item.Id) is not { } view)
        {
            return LaunchResult.Cancelled;
        }

        switch (view.State)
        {
            case PluginTileState.Running:
                _hosts.Runner.Click(item.Id, modifiers.HasFlag(ActivationModifiers.Control), modifiers.HasFlag(ActivationModifiers.Shift), modifiers.HasFlag(ActivationModifiers.Alt));
                return LaunchResult.Started;
            case PluginTileState.Starting:
                return LaunchResult.Cancelled;
            case PluginTileState.WaitsForSettings:
                return Approve(item, kind, view);
            case PluginTileState.Stopped or PluginTileState.Changed:
                ShowLog?.Invoke(kind.Id);
                return LaunchResult.Cancelled;
            default:
                OpenPlugins(kind.Id);
                return LaunchResult.Cancelled;
        }
    }

    public bool AcceptsFileDrops(SpecialIconItem item) => IsRunning(item);

    public Task<LaunchResult> DropFilesAsync(SpecialIconItem item, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(paths);
        return Task.FromResult(_hosts?.Runner.Drop(item.Id, paths) == true ? LaunchResult.Started : LaunchResult.Cancelled);
    }

    public bool AcceptsTextDrops(SpecialIconItem item) => IsRunning(item);

    public LaunchResult DropText(SpecialIconItem item, string text)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(text);
        return text.Length > BarDropText.MaxLength ? LaunchResult.Failure(string.Format(Strings.Plugin_DroppedTooLong, BarDropText.MaxLength))
            : _hosts?.Runner.DropText(item.Id, text) == true ? LaunchResult.Started : LaunchResult.Cancelled;
    }

    public bool AcceptsPaste(SpecialIconItem item) => IsRunning(item);

    /// <summary>Copied files as dropped ones, a copied text as a dropped one: the user gave it to this tile by name, as it has the focus.</summary>
    public Task<LaunchResult> PasteAsync(SpecialIconItem item)
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                return DropFilesAsync(item, [.. Clipboard.GetFileDropList().OfType<string>()]);
            }

            if (Clipboard.ContainsText() && Clipboard.GetText() is { Length: > 0 } text)
            {
                return Task.FromResult(DropText(item, text));
            }
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Another program holds the clipboard.
        }

        return Task.FromResult(LaunchResult.Failure(Strings.Bucket_NothingToPaste));
    }

    public bool Wheel(SpecialIconItem item, int notches)
    {
        ArgumentNullException.ThrowIfNull(item);
        return notches == 0 ? IsRunning(item) : _hosts?.Runner.Wheel(item.Id, notches) == true;
    }

    public IReadOnlyList<SpecialIconAction> GetActions(SpecialIconItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return ViewOf(item.Id) is { State: PluginTileState.Running } view
            ? [.. view.Menu.Select(line => new SpecialIconAction(line.Text, () => _hosts!.Runner.ChooseMenuLine(item.Id, line.Id), line.IsEnabled, line.IsTicked))]
            : [];
    }

    /// <summary>
    /// The tile's Properties: its plugin's form while that runs. Settings typed here are approved here, as a command tile's are: of a new
    /// tile, or of one that was approved already. One that came from elsewhere and waits still waits after it.
    /// </summary>
    public bool ShowProperties(SpecialIconItem item, bool isNew)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_hosts is not { } hosts || PluginTile.Parse(item.Kind) is not { } kind)
        {
            return false;
        }

        var view = ViewOf(item.Id);
        var wasApproved = IsApproved(kind, item.Settings, view?.BuildFolder);
        IReadOnlyList<PluginField>? form = view is { State: PluginTileState.Running or PluginTileState.WaitsForSettings or PluginTileState.TooLong } ? hosts.Runner.FormOf(kind) : null;
        if (form is { Count: 0 } && view!.State != PluginTileState.Running)
        {
            form = null; // no other tile of the plugin's runs, so its form is not known
        }

        var viewModel = new PluginTileViewModel(
            item,
            OriginalName(item) ?? kind.Kind,
            form,
            hosts.Secrets.FieldsOf(kind.Id, item.Id),
            hasGauge: view?.Face?.Gauge is not null || item.Settings.ContainsKey(PluginTile.GaugeStyleSetting));
        if (!(ShowWindow?.Invoke(viewModel) ?? new PluginTileWindow { DataContext = viewModel, Owner = ownerProvider() }.ShowDialog() == true))
        {
            return false;
        }

        viewModel.Apply(item);

        // While the window was open the plugin may have been removed, or come from elsewhere. An approval or a password for what is gone
        // would wait there for whatever takes its name next.
        var now = ViewOf(item.Id);
        if (now?.Manifest is null || now.BuildFolder != view?.BuildFolder || now.State is PluginTileState.NotInstalled or PluginTileState.WaitsForPlugin)
        {
            return true;
        }

        if (wasApproved)
        {
            ApproveNow(item.Name, kind, now.Manifest, item.Settings, now.BuildFolder);
        }

        var isSecretChanged = false;
        foreach (var (field, label, value) in viewModel.Secrets)
        {
            isSecretChanged = true;
            if (!hosts.Secrets.Keep(kind.Id, item.Id, field, value))
            {
                Notify(item.Name, string.Format(Strings.Plugin_SecretNotKept, label));
            }
        }

        if (isSecretChanged)
        {
            hosts.Runner.SecretsChanged(item.Id);
        }

        return true;
    }

    /// <summary>A new tile of a kind that is offered. Nothing is asked first: its form is there only once its plugin runs.</summary>
    internal bool AddTile(PluginOffer offer, SpecialIconItem item)
    {
        if (_hosts is not { } hosts || !hosts.Offers.Any(other => other.Tile == offer.Tile && other.BuildFolder == offer.BuildFolder))
        {
            return false; // it went while the menu was open
        }

        ApproveNow(item.Name, offer.Tile, offer.Manifest, item.Settings, offer.BuildFolder);
        return true;
    }

    private bool IsRunning(SpecialIconItem item) => ViewOf(item.Id)?.State == PluginTileState.Running;

    /// <summary><see langword="null"/> as long as nothing is known of it: the bar is starting, or the tile has just come.</summary>
    private PluginTileView? ViewOf(Guid tile) => _hosts is { } hosts && hosts.Runner.Knows(tile) ? hosts.Runner.ViewOf(tile) : null;

    private static PluginTileKind? KindOf(PluginManifest? manifest, PluginTile kind) => manifest?.Tiles.FirstOrDefault(tile => tile.Kind == kind.Kind);

    /// <summary>The plugin's name; its id where nothing here says the name.</summary>
    private static string NameOf(SpecialIconItem item, PluginTileView? view) => view?.Manifest?.Name.For(CultureInfo.CurrentUICulture) ?? PluginTile.Parse(item.Kind)?.Id ?? item.Kind;

    /// <summary>The bar puts the tile's name above it, so a plugin that does too has it only once.</summary>
    private static string? FaceToolTip(SpecialIconItem item, PluginFace face)
    {
        var text = face.ToolTip?.Trim();
        text = text?.StartsWith(item.Name + "\n", StringComparison.Ordinal) == true ? text[(item.Name.Length + 1)..] : text == item.Name ? null : text;
        return string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>Whether the settings as they are decide nothing, or what they decide is approved here.</summary>
    private bool IsApproved(PluginTile kind, IReadOnlyDictionary<string, string> settings, string? buildFolder) =>
        kind.HashOf(settings, buildFolder) is { } hash && _hosts!.TileTrust.IsApproved(hash);

    /// <summary>Only for a kind that acts: another's settings decide nothing, and wait for nobody.</summary>
    private void ApproveNow(string name, PluginTile kind, PluginManifest manifest, IReadOnlyDictionary<string, string> settings, string? buildFolder)
    {
        if (KindOf(manifest, kind) is not { Acts: true } || kind.HashOf(settings, buildFolder) is not { } hash || _hosts!.TileTrust.IsApproved(hash))
        {
            return;
        }

        AppLog.Default.Info("Plugins", $"The settings of \"{name}\" ({kind}) are approved on this PC");
        if (!_hosts.TileTrust.ApprovePluginTile(hash, kind.Id))
        {
            AppLog.Default.Warning("Plugins", $"The approval of \"{name}\" holds until the app ends: it could not be saved");
        }
    }

    /// <summary>Asks about settings that came with the bar. What is approved is what was shown, whatever arrives while the window is open.</summary>
    private LaunchResult Approve(SpecialIconItem item, PluginTile kind, PluginTileView view)
    {
        var settings = PluginTile.Sent(item.Settings);
        if (view.Manifest is not { } manifest)
        {
            return LaunchResult.Cancelled;
        }

        if (settings.Any(setting => !ShowableText.Is(setting.Key) || !ShowableText.Is(setting.Value)))
        {
            return LaunchResult.Failure(Strings.Plugin_CannotBeShown);
        }

        if (!AskApproval(Strings.Plugin_ApproveTitle, string.Format(Strings.Plugin_ApproveIntro, item.Name), Describe(manifest, kind, view.BuildFolder, settings), Strings.Plugin_ApproveButton))
        {
            return LaunchResult.Cancelled;
        }

        if (ViewOf(item.Id) is { State: not (PluginTileState.NotInstalled or PluginTileState.WaitsForPlugin) } now && now.BuildFolder == view.BuildFolder)
        {
            ApproveNow(item.Name, kind, manifest, settings, view.BuildFolder);
        }

        return LaunchResult.Cancelled; // nothing was started: the click was for the window
    }

    /// <summary>Everything the approval covers (<see cref="PluginTile.HashOf"/>): the plugin, the kind, the build folder, and each setting on a line of its own.</summary>
    internal static string Describe(PluginManifest manifest, PluginTile kind, string? buildFolder, IReadOnlyDictionary<string, string> settings)
    {
        var culture = CultureInfo.CurrentUICulture;
        List<string> lines =
        [
            string.Format(Strings.Plugin_ApprovePlugin, manifest.Name.For(culture), kind.Id),
            string.Format(Strings.Plugin_ApproveKind, KindOf(manifest, kind)?.Name.For(culture) ?? kind.Kind, kind.Kind),
        ];
        if (buildFolder is not null)
        {
            lines.Add(string.Format(Strings.Plugin_ApproveFolder, ShowableText.Mend(buildFolder, "\uFFFD")));
        }

        lines.Add(string.Empty);
        lines.AddRange(settings.Count == 0 ? [Strings.Plugin_ApproveNone] : settings.OrderBy(setting => setting.Key, StringComparer.Ordinal).Select(setting => $"{setting.Key} = \"{setting.Value}\""));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>On any thread.</summary>
    private void OnTileChanged(Guid tile)
    {
        _changed[tile] = true;
        if (Interlocked.Exchange(ref _isDrawing, 1) == 0)
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                Volatile.Write(ref _isDrawing, 0); // one that changes from now on is drawn the next time
                Draw(_changed.Keys.Where(key => _changed.TryRemove(key, out _)));
            });
        }
    }

    private void Draw(IEnumerable<Guid> tiles)
    {
        foreach (var tile in tiles.ToList())
        {
            if (_sessions.TryGetValue(tile, out var sessions))
            {
                var view = ViewOf(tile);
                sessions.ToList().ForEach(session => session.Show(view));
            }
        }
    }
}

/// <summary>An offered kind of a plugin's, for the menu that adds a tile; the tile itself is <see cref="PluginTileHandler"/>'s.</summary>
internal sealed class PluginKindHandler(PluginTileHandler tiles, PluginOffer offer) : ISpecialIconHandler
{
    public PluginOffer Offer => offer;

    public string Kind => offer.Tile.ToString();

    public string DisplayName => offer.Kind.Name.For(CultureInfo.CurrentUICulture);

    public string Description => (offer.Kind.Description ?? offer.Manifest.Description)?.For(CultureInfo.CurrentUICulture) ?? offer.Manifest.Name.For(CultureInfo.CurrentUICulture);

    public SpecialIconItem CreateItem() => new() { Name = DisplayName, Kind = Kind };

    public GaugeState? CreateState(SpecialIconItem item) => tiles.CreateState(item);

    public LaunchResult Activate(SpecialIconItem item, ActivationModifiers modifiers) => tiles.Activate(item, modifiers);

    public bool ShowProperties(SpecialIconItem item, bool isNew) => isNew ? tiles.AddTile(offer, item) : tiles.ShowProperties(item, isNew);
}

/// <summary>The live part of one plugin's tile: what its gauge and its look show.</summary>
internal sealed class PluginTileSession
{
    private readonly SpecialIconItem _item;
    private readonly PluginTileLook _look = new();
    private PluginTileView? _shown;
    private bool _isShown;

    public PluginTileSession(SpecialIconItem item)
    {
        _item = item;
        State = new GaugeState(string.Empty, GaugeStyle.Number, warningAt: 101, criticalAt: 101, string.Empty) { Plugin = _look, IsVisible = false };
    }

    public GaugeState State { get; }

    public void Show(PluginTileView? view)
    {
        if (State.IsDetached || (_isShown && view == _shown))
        {
            return;
        }

        (_shown, _isShown) = (view, true);
        var isDevelopment = view?.BuildFolder is not null;
        if (view is { State: PluginTileState.Running, Face: { } face })
        {
            Show(face, isDevelopment);
            return;
        }

        var mark = view?.State switch
        {
            PluginTileState.WaitsForPlugin or PluginTileState.WaitsForSettings => PluginMark.Waits,
            PluginTileState.Stopped or PluginTileState.Changed => PluginMark.Stopped,
            _ => PluginMark.None,
        };
        _look.ShowPuzzle(isGrey: view?.State is not (null or PluginTileState.Starting or PluginTileState.Running), mark, isDevelopment: false);
        State.IsVisible = false;
        State.Update(null, string.Empty); // the tooltip follows
    }

    private void Show(PluginFace face, bool isDevelopment)
    {
        _look.ShowFace(face, isDevelopment);
        var hasGauge = face.Gauge is not null;
        State.Style = hasGauge ? StyleOf(_item) : GaugeStyle.Number;
        State.Caption = hasGauge && State.Style == GaugeStyle.Bar ? _look.Caption ?? string.Empty : string.Empty; // the others' is the look's
        State.Level = face.Tone switch
        {
            PluginTone.Good => CommandLevel.Ok,
            PluginTone.Warning => CommandLevel.Warning,
            PluginTone.Critical => CommandLevel.Failed,
            _ => CommandLevel.Unknown,
        };
        State.LabelText = !hasGauge ? PluginFaceText.Lines(face.Text ?? string.Empty)
            : string.IsNullOrWhiteSpace(face.Text) ? null // the percentage
            : face.Text.Trim().Replace('\n', ' ');
        State.IsVisible = hasGauge || (!_look.HasPicture && !_look.HasGlyph);
        State.Update(face.Gauge * 100, string.Empty);
    }

    /// <summary>A ring, as the CPU's, unless the tile's Properties say another.</summary>
    internal static GaugeStyle StyleOf(SpecialIconItem item) =>
        Enum.TryParse<GaugeStyle>(item.Settings.GetValueOrDefault(PluginTile.GaugeStyleSetting), ignoreCase: true, out var style) && Enum.IsDefined(style) ? style : GaugeStyle.Ring;
}
