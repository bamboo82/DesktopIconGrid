using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Infrastructure;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;

namespace DesktopIconGrid.ViewModels;

/// <summary>The dot before a plugin's state, which its words say too.</summary>
public enum PluginDot
{
    None,
    Good,
    Waits,
    Off,
    Bad,
}

/// <summary>What the first button of the details does.</summary>
public enum PluginStep
{
    None,
    Install,
    Update,
    InstallOlder,
    Approve,
}

public sealed record PluginFact(string Label, string Value);

/// <summary>A kind of tile an installed plugin has.</summary>
public sealed record PluginKindLine(PluginTile Tile, string Name, string? Description, string OnBar, bool CanAdd)
{
    public string AddName => $"{Strings.Plugins_AddTile}: {Name}";
}

/// <summary>A plugin, a package or a build folder as the window shows it now.</summary>
/// <param name="Id">The plugin's, where something is known of it.</param>
/// <param name="Path">The file or the build folder.</param>
public sealed record PluginRowData(
    bool IsInstalled, string Name, string Version, string State, PluginDot Dot, string? Badge, string? Id, string? Path, PluginStep Step, IReadOnlyList<PluginFact> Facts, IReadOnlyList<PluginKindLine> Kinds)
{
    public string? Description { get; init; }

    /// <summary>A line over the details that something is wrong.</summary>
    public string? Problem { get; init; }

    public KnownPlugin? Known { get; init; }

    public string? BuildFolder { get; init; }

    public bool IsDisabled { get; init; }

    public bool CanRestart { get; init; }

    public string? Hash { get; init; }

    public IReadOnlyList<PluginFileLine>? Files { get; init; }

    /// <summary>The package's own picture, of an approved plugin only.</summary>
    public ImageSource? Icon { get; init; }

    public bool HasIcon => Icon is not null;

    /// <summary>In place of the picture, on a colour made from the id.</summary>
    public string Letter => Name.Length == 0 ? "?" : StringInfo.GetNextTextElement(Name).ToUpper(CultureInfo.CurrentCulture);

    public Brush LetterBrush { get; init; } = PluginsViewModel.BrushOf(null);

    public bool HasBadge => Badge is not null;

    public bool HasVersion => Version.Length > 0;

    public bool HasDescription => Description is not null;

    public bool HasProblem => Problem is not null;

    public bool HasKinds => Kinds.Count > 0;

    /// <summary>A build folder's plugin is installed too, and that one uses the same data and passwords.</summary>
    public bool SharesData { get; init; }

    public bool HasFiles => Files is { Count: > 0 };

    public string FilesHeader => string.Format(CultureInfo.CurrentCulture, Strings.Plugins_FilesHeader, Files?.Count ?? 0);

    public string FilesText => string.Join(Environment.NewLine, (Files ?? []).Select(file => $"{ShowableText.Mend(file.Path, "\uFFFD")}  {PluginsViewModel.SizeText(file.Size)}"));

    public string Group => IsInstalled ? Strings.Plugins_Installed : Strings.Plugins_Available;

    /// <summary>What a screen reader says for the row.</summary>
    public string Spoken => string.Join(", ", new[] { Name, Version, Badge, State }.Where(part => !string.IsNullOrEmpty(part)));
}

/// <summary>A row that stays the same while what it shows changes, so that the keyboard does not lose its place.</summary>
public sealed class PluginListRow(string key, PluginRowData data) : ObservableObject
{
    private PluginRowData _data = data;

    public string Key { get; } = key;

    public string Group { get; } = data.Group;

    public PluginRowData Data
    {
        get => _data;
        set => SetProperty(ref _data, value);
    }

    public override string ToString() => Data.Spoken;
}

/// <summary>The window 插件 (0.21.0 plan 56): what is installed, what can be, and what can be done with the chosen one.</summary>
internal sealed class PluginsViewModel : ObservableObject
{
    private readonly PluginDesk _desk;
    private readonly Dictionary<string, (string Hash, ImageSource? Icon)> _icons = [];
    private readonly System.Windows.Threading.Dispatcher _dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    private PluginLook _look = new([], [], [], [], [], [], new Dictionary<string, PluginPlaceDetails>());
    private PluginListRow? _selected;
    private string _status = string.Empty;
    private bool _isFailure;
    private bool _isBusy;
    private bool _isLooked;
    private bool _isClosed;
    private int _looks;
    private string? _wanted;
    private string? _wantedFile;
    private string _seen = string.Empty;

    public PluginsViewModel(PluginDesk desk)
    {
        _desk = desk ?? throw new ArgumentNullException(nameof(desk));
        RowsView = new ListCollectionView(Rows);
        RowsView.GroupDescriptions!.Add(new PropertyGroupDescription(nameof(PluginListRow.Group)) { GroupNames = { Strings.Plugins_Installed, Strings.Plugins_Available } }); // in this order, whichever comes first
        desk.Hosts.OffersChanged += OnOffersChanged;
        desk.Hosts.Trust.Changed += OnTrustChanged;
        desk.Bar.LocalChanged += OnChanged;
        desk.Bar.LayoutReplaced += OnBarChanged;
        desk.Bar.LayoutChanged += OnBarChanged;
    }

    /// <summary>Shows the approval window.</summary>
    public required Func<PluginToApprove, bool> AskApproval { get; init; }

    /// <summary>A question whose default is No: its title and its text.</summary>
    public required Func<string, string, bool> Confirm { get; init; }

    /// <summary>Asks about a removal: what is removed, and whether only its build folder, and whether an installed one keeps the data; the answer is whether its data go too, or nothing for Cancel.</summary>
    public required Func<string, bool, bool, bool?> AskRemove { get; init; }

    /// <summary>Gets the name to propose; <see langword="null"/> cancels.</summary>
    public required Func<string, string?> AskExportFile { get; init; }

    public Action<string> ShowLog { get; init; } = _ => { };

    public ObservableCollection<PluginListRow> Rows { get; } = [];

    public ListCollectionView RowsView { get; }

    public PluginListRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                RaiseDetails();
            }
        }
    }

    public PluginRowData? Data => Selected?.Data;

    public bool HasSelection => Data is not null;

    public bool ShowsNothing => !HasSelection;

    public string NothingText => _isLooked ? Strings.Plugins_None : Strings.Plugins_Looking;

    /// <summary>Why no plugin runs now.</summary>
    public string? Banner => _desk.Hosts.IsAdministrator ? Strings.Plugins_Administrator
        : !_desk.Hosts.HasProgram ? Strings.Plugin_NoHost
        : IsPaused ? Strings.Plugin_Paused : null;

    public bool HasBanner => Banner is not null;

    public bool IsPaused
    {
        get => _desk.Bar.Local.PluginsPaused is true;
        set
        {
            if (value != IsPaused)
            {
                _desk.SetPaused(value);
            }
        }
    }

    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => Status.Length > 0;

    public bool IsFailure
    {
        get => _isFailure;
        private set => SetProperty(ref _isFailure, value);
    }

    public bool IsIdle => !_isBusy;

    public bool CanInstall => IsIdle && _desk.CanInstall;

    public string StepText => Data?.Step switch
    {
        PluginStep.Install => Strings.Plugins_Install,
        PluginStep.Update => Strings.Plugins_Update,
        PluginStep.InstallOlder => Strings.Plugins_InstallOlder,
        PluginStep.Approve => Strings.Plugins_Approve,
        _ => string.Empty,
    };

    public bool HasStep => Data is { Step: not PluginStep.None };

    /// <summary>停用 or 啟用: only of one that is approved.</summary>
    public bool HasSwitch => Data is { IsInstalled: true, Step: PluginStep.None, Id: not null };

    public string SwitchText => Data?.IsDisabled == true ? Strings.Plugins_Enable : Strings.Plugins_Disable;

    public bool CanRestart => Data?.CanRestart == true;

    public bool CanExport => Data is { IsInstalled: true, Id: not null } data && (data.Known is not null || data.BuildFolder is not null);

    public bool CanShowLog => Data is { IsInstalled: true, Id: not null };

    public bool CanRemove => Data is not null;

    public string RemoveText => Data is { IsInstalled: false } ? Strings.Plugins_RemoveFromList : Strings.Plugins_Remove;

    public void Close()
    {
        _isClosed = true;
        _desk.Hosts.OffersChanged -= OnOffersChanged;
        _desk.Hosts.Trust.Changed -= OnTrustChanged;
        _desk.Bar.LocalChanged -= OnChanged;
        _desk.Bar.LayoutReplaced -= OnBarChanged;
        _desk.Bar.LayoutChanged -= OnBarChanged;
    }

    /// <summary>Chooses the plugin with this id, as soon as it is found.</summary>
    public void Select(string id)
    {
        _wanted = id;
        if (_isLooked)
        {
            TakeWanted();
        }
    }

    /// <summary>Reads everything anew; the last question's answer counts.</summary>
    public async Task RefreshAsync()
    {
        var look = ++_looks;
        var found = await _desk.LookAsync();
        if (look != _looks || _isClosed)
        {
            return;
        }

        var icons = await Task.Run(() => IconsOf(found));
        if (look != _looks || _isClosed)
        {
            return;
        }

        foreach (var (key, icon) in icons)
        {
            _icons[key] = icon;
        }

        _look = found;
        _isLooked = true;
        Show();
        TakeWanted();
        OnPropertyChanged(nameof(NothingText));
    }

    /// <summary>Once a second: how the plugins run and how many tiles there are, which nothing else tells. Reads no file.</summary>
    public void Tick()
    {
        if (_isLooked && !_isClosed && SeenNow() != _seen)
        {
            Show();
        }
    }

    /// <summary>從檔案安裝…: one file goes on to its approval; several are listed.</summary>
    public async Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        var given = paths.Where(path => path.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!CanInstall || paths.Count == 0)
        {
            return;
        }

        if (given.Count == 0)
        {
            Say(string.Format(Strings.Plugins_NotAPluginFile, PluginPackage.Extension), isFailure: true);
            return;
        }

        if (given.Count > 1)
        {
            await ListAsync(given);
            return;
        }

        await DoAsync(async () =>
        {
            _desk.AddFiles(given);
            _wantedFile = given[0]; // for as long as it is listed: one that was refused is, with its reason
            var result = await _desk.InstallAsync(given[0], Ask, AskOlder);
            if (result.Done == PluginDone.AlreadyHere)
            {
                _desk.RemoveFile(given[0]);
                Select(result.Id!);
            }

            Tell(result, given[0]);
        });
    }

    /// <summary>Files dropped on the window are listed; what becomes of them is the button's.</summary>
    public async Task DropFilesAsync(IReadOnlyList<string> paths)
    {
        var given = paths.Where(path => path.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!CanInstall || given.Count == 0)
        {
            return;
        }

        await ListAsync(given);
    }

    /// <summary>Lists files and chooses the first. One that is installed already is not listed, and its plugin is chosen.</summary>
    private async Task ListAsync(List<string> paths)
    {
        Say(string.Empty);
        _desk.AddFiles(paths);
        await RefreshAsync();
        if (Rows.FirstOrDefault(row => row.Key == FileKey(paths[0])) is { } row)
        {
            Selected = row;
            return;
        }

        if (_look.Found.FirstOrDefault(found => found.FilePath == paths[0]) is not { Hash: { } hash } || _look.Known.FirstOrDefault(plugin => plugin.Hash == hash) is not { } here)
        {
            return;
        }

        _desk.RemoveFile(paths[0]);
        SelectNow(here.Place.Id);
        if (here.IsApproved)
        {
            Say(Strings.Plugins_AlreadyHere);
        }
    }

    /// <summary>從建置資料夾載入…</summary>
    public Task OpenFolderAsync(string folder) => DoAsync(async () => Tell(await _desk.ApproveFolderAsync(folder, Ask), folder));

    /// <summary>The first button: install, update or approve the chosen one.</summary>
    public Task StepAsync() => DoAsync(async () =>
    {
        if (Data is not { Step: not PluginStep.None } data || !_desk.CanInstall)
        {
            return;
        }

        Tell(data switch
        {
            { Known: { } known } => await _desk.ApproveInstalledAsync(known, Ask, AskOlder),
            { BuildFolder: { } folder } => await _desk.ApproveFolderAsync(folder, Ask),
            _ => await _desk.InstallAsync(data.Path!, Ask, AskOlder),
        }, data.Path ?? data.Name);
    });

    public void Switch()
    {
        if (HasSwitch && IsIdle)
        {
            _desk.SetEnabled(Data!.Id!, Data.IsDisabled);
        }
    }

    public void Restart()
    {
        if (CanRestart)
        {
            _desk.Hosts.Runner.TryAgain(Data!.Id!);
        }
    }

    public void OpenLog()
    {
        if (CanShowLog)
        {
            ShowLog(Data!.Id!);
        }
    }

    public Task ExportAsync() => DoAsync(async () =>
    {
        if (!CanExport)
        {
            return;
        }

        var data = Data!;
        string? target = null;
        var result = await _desk.ExportAsync(data.Known, data.BuildFolder, (name, _) => _isClosed ? null : target = AskExportFile(name));
        if (result.Done == PluginDone.Done)
        {
            Say(string.Format(Strings.Plugins_Exported, target, GroupsOf(result.Detail!)));
            return;
        }

        Tell(result, data.Name);
    });

    /// <summary>移除…: a file of the list goes at once, as nothing of it is here; an installed one after the question.</summary>
    public Task RemoveAsync() => DoAsync(async () =>
    {
        if (Data is not { } data)
        {
            return;
        }

        var at = Rows.IndexOf(Selected!);
        if (!data.IsInstalled)
        {
            if (data.BuildFolder is { } folder)
            {
                if (!await _desk.RemoveFolderAsync(folder))
                {
                    Tell(new PluginResult(PluginDone.StillApproved), data.Name);
                    return;
                }
            }
            else if (data.Path is { } path)
            {
                _desk.RemoveFile(path);
            }
        }
        else if (AskRemove(data.Name, data.BuildFolder is not null, data.SharesData) is not { } withData)
        {
            return;
        }
        else
        {
            var result = await _desk.RemoveAsync(data.Id!, data.BuildFolder, withData);
            Tell(result with { Id = null }, data.Name);
            if (!result.IsDone)
            {
                return;
            }
        }

        await RefreshAsync();
        if (Selected is null && Rows.Count > 0)
        {
            Selected = Rows[Math.Clamp(at, 0, Rows.Count - 1)]; // the next one, for the keyboard
        }
    });

    /// <summary>加到列上.</summary>
    public void AddTile(PluginKindLine kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (_desk.Bar.SpecialIcons.PluginKinds.OfType<PluginKindHandler>().FirstOrDefault(handler => handler.Offer.Tile == kind.Tile) is { } handler)
        {
            _desk.Bar.AddSpecialIcon(handler, _desk.Bar.RootItems, int.MaxValue);
            Show();
        }
    }

    /// <summary>A hash as people compare it: in groups of 4.</summary>
    internal static string GroupsOf(string hash) => string.Join(' ', hash.Chunk(4).Select(group => new string(group)));

    internal static string SizeText(long bytes) => bytes < 1024 ? string.Format(CultureInfo.CurrentCulture, "{0} B", bytes) : SystemMonitor.FormatBytes(bytes);

    /// <summary>「會用到列的」 in words: what its kinds take of the user's, and what it asks of the bar.</summary>
    internal static string UsesText(PluginManifest manifest)
    {
        var takes = manifest.Tiles.Aggregate(PluginTakes.None, (all, kind) => all | kind.Takes);
        List<string> words =
        [
            .. manifest.Uses.Order().Select(use => use switch
            {
                PluginUse.BarRead => Strings.Plugins_UsesRead,
                PluginUse.BarLaunch => Strings.Plugins_UsesLaunch,
                _ => Strings.Plugins_UsesNotices,
            }),
        ];
        void Add(PluginTakes what, string word)
        {
            if (takes.HasFlag(what))
            {
                words.Add(word);
            }
        }

        Add(PluginTakes.Wheel, Strings.Plugins_TakesWheel);
        Add(PluginTakes.Files, Strings.Plugins_TakesFiles);
        Add(PluginTakes.Text, Strings.Plugins_TakesText);
        return words.Count == 0 ? Strings.Plugins_UsesNothing : string.Join(Strings.Plugins_ListSeparator, words);
    }

    internal static string ProblemText(PluginProblem problem, PluginFolderProblem? folder = null, bool isFile = true) => problem switch
    {
        PluginProblem.OnlineOnly => Strings.Plugins_ProblemOnlineOnly,
        PluginProblem.TooLarge or PluginProblem.TooManyEntries => Strings.Plugins_ProblemTooLarge,
        PluginProblem.NoZip or PluginProblem.BadPath or PluginProblem.NameIsNotContent => Strings.Plugins_ProblemBroken,
        PluginProblem.NoManifest => Strings.Plugins_ProblemNoManifest,
        PluginProblem.BadManifest => Strings.Plugins_ProblemBadManifest,
        PluginProblem.NeedsNewerBar => Strings.Plugins_ProblemNewerBar,
        PluginProblem.NoAssembly => isFile ? Strings.Plugins_ProblemNoAssemblyFile : Strings.Plugins_ProblemNoAssembly,
        PluginProblem.PlaceTaken => Strings.Plugins_ProblemPlaceTaken,
        PluginProblem.Changed => Strings.Plugins_ProblemChanged,
        PluginProblem.ChangedMeanwhile => Strings.Plugins_ProblemChangedMeanwhile,
        PluginProblem.KeptChanged => Strings.Plugins_ProblemKeptChanged,
        PluginProblem.FolderNotAllowed => folder switch
        {
            PluginFolderProblem.FilesArrive => Strings.Plugins_FolderFilesArrive,
            PluginFolderProblem.BarData => Strings.Plugins_FolderBarData,
            PluginFolderProblem.Link => Strings.Plugins_FolderLink,
            PluginFolderProblem.NotReadable => Strings.Plugins_ProblemNotReadable,
            _ => Strings.Plugins_FolderNotFixed,
        },
        _ => Strings.Plugins_ProblemNotReadable,
    };

    /// <summary>A quiet colour that is the same for a plugin on every PC; its letter is white on it.</summary>
    internal static Brush BrushOf(string? id)
    {
        Color[] colors = [Color.FromRgb(0x3B, 0x6E, 0xA8), Color.FromRgb(0x2E, 0x7D, 0x5B), Color.FromRgb(0x8A, 0x5A, 0x2B), Color.FromRgb(0x7B, 0x4B, 0x94), Color.FromRgb(0xA8, 0x43, 0x4F), Color.FromRgb(0x4F, 0x62, 0x72)];
        var at = (id ?? string.Empty).Aggregate(17u, (sum, letter) => (sum * 31) + letter) % (uint)colors.Length;
        var brush = new SolidColorBrush(id is null ? Color.FromRgb(0x6A, 0x6A, 0x6A) : colors[at]);
        brush.Freeze();
        return brush;
    }

    private static string FileKey(string path) => "file:" + path.ToUpperInvariant();

    private bool Ask(PluginToApprove question) => !_isClosed && AskApproval(question);

    private bool AskOlder(PluginToApprove question) =>
        !_isClosed && Confirm(Strings.Plugins_ApproveTitle, string.Format(Strings.Plugins_OlderQuestion, question.Manifest.Name.For(CultureInfo.CurrentUICulture), question.Before, question.Manifest.Version));

    private async Task DoAsync(Func<Task> action)
    {
        if (_isBusy || _isClosed)
        {
            return;
        }

        SetBusy(true);
        Say(string.Empty);
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            AppLog.Default.Error("Plugins", "Something asked for in the window failed", ex);
            Say(ex.Message, isFailure: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(CanInstall));
    }

    private void Say(string text, bool isFailure = false)
    {
        IsFailure = isFailure;
        Status = text;
    }

    private void Tell(PluginResult result, string what)
    {
        what = Mended(what);
        if (result is { IsDone: true, Id: { } id })
        {
            Select(id);
        }

        var (text, isFailure) = result.Done switch
        {
            PluginDone.UntilExit => (Strings.Plugins_UntilExit, false),
            PluginDone.AlreadyHere => (Strings.Plugins_AlreadyHere, false),
            PluginDone.TooManyApprovals => (string.Format(Strings.Plugins_TooManyApprovals, PluginTrust.MaxEntries), true),
            PluginDone.TooManyFolders => (string.Format(Strings.Plugins_TooManyFolders, PluginBuildFolder.MaxFolders), true),
            PluginDone.InUse => (string.Format(Strings.Plugins_InUse, what), true),
            PluginDone.StillApproved => (string.Format(Strings.Plugins_StillApproved, what), true),
            PluginDone.DataLeft => (Strings.Plugins_DataLeft, true),
            PluginDone.Refused => ($"{what}\n{ProblemText(result.Problem ?? PluginProblem.NotReadable, result.Folder, what.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase))}", true),
            PluginDone.Failed => ($"{what}\n{result.Detail}", true),
            _ => (string.Empty, false),
        };
        Say(text, isFailure);
        _ = RefreshAsync();
    }

    private void OnTrustChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(() => _ = RefreshAsync()); // on whatever thread approved

    /// <summary>Which kinds can be added now.</summary>
    private void OnOffersChanged(object? sender, EventArgs e)
    {
        if (_isLooked && !_isClosed)
        {
            Show();
        }
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(Banner));
        OnPropertyChanged(nameof(HasBanner));
        _ = RefreshAsync();
    }

    private void OnBarChanged(object? sender, EventArgs e) => Tick();

    private void RaiseDetails()
    {
        foreach (var name in new[]
        {
            nameof(Data), nameof(HasSelection), nameof(ShowsNothing), nameof(StepText), nameof(HasStep), nameof(HasSwitch), nameof(SwitchText), nameof(CanRestart), nameof(CanExport), nameof(CanShowLog), nameof(CanRemove),
            nameof(RemoveText),
        })
        {
            OnPropertyChanged(name);
        }
    }

    private void TakeWanted()
    {
        if (_wantedFile is { } file && !_isBusy)
        {
            _wantedFile = null;
            if (_wanted is null && Rows.FirstOrDefault(row => row.Key == FileKey(file)) is { } row)
            {
                Selected = row;
            }
        }

        if (_wanted is { } wanted && SelectNow(wanted))
        {
            _wanted = null;
        }
        else if (_wanted is { } missing && !_isBusy)
        {
            _wanted = null;
            Say(string.Format(Strings.Plugin_NotHere, missing));
        }

        if (Selected is null && Rows.Count > 0)
        {
            Selected = RowsView.GetItemAt(0) as PluginListRow;
        }
    }

    private bool SelectNow(string id)
    {
        if ((Rows.FirstOrDefault(row => row.Data.Id == id && row.Data.IsInstalled) ?? Rows.FirstOrDefault(row => row.Data.Id == id)) is not { } row)
        {
            return false;
        }

        Selected = row;
        return true;
    }

    private Dictionary<PluginTile, int> CountTiles() =>
        PluginBarItems.TilesOf(_desk.Bar.Model).Select(tile => PluginTile.Parse(tile.Kind)).OfType<PluginTile>().GroupBy(kind => kind).ToDictionary(group => group.Key, group => group.Count());

    private string SeenNow() => string.Join('|', _desk.Hosts.Runner.Runs.OrderBy(run => run.Key, StringComparer.Ordinal).Select(run => $"{run.Key}={run.Value}"))
        + "#" + string.Join('|', CountTiles().OrderBy(kind => kind.Key.ToString(), StringComparer.Ordinal).Select(kind => $"{kind.Key}={kind.Value}"));

    /// <summary>Makes the rows from the last look and from how things are now.</summary>
    private void Show()
    {
        _seen = SeenNow();
        var hosts = _desk.Hosts;
        var situation = new PluginSituation(IsPaused || hosts.IsAdministrator || !hosts.HasProgram, (_desk.Bar.Local.DisabledPlugins ?? []).ToHashSet(StringComparer.Ordinal), hosts.Runner.Runs);
        var catalog = PluginCatalog.Make(_look.Known, _look.Folders, _look.Found, situation, new PluginArrivals(null));
        var tiles = CountTiles();
        var rows = new List<(string Key, PluginRowData Data)>();
        foreach (var entry in catalog.Installed.Where(entry => entry.BuildFolder is null || entry.State != PluginState.Waiting))
        {
            rows.Add(("here:" + entry.Manifest.Id, InstalledRow(entry, tiles)));
        }

        foreach (var place in _look.Broken.DistinctBy(place => place.Id).Where(place => !_look.Known.Any(plugin => plugin.Place.Id == place.Id)))
        {
            rows.Add(("here:" + place.Id, new PluginRowData(true, place.Id, place.Version.ToString(), Strings.Plugins_StateBroken, PluginDot.Bad, null, place.Id, place.Folder, PluginStep.None, [], [])
            {
                Problem = Strings.Plugins_ProblemChanged,
                LetterBrush = BrushOf(place.Id),
            }));
        }

        foreach (var entry in catalog.Installed.Where(entry => entry.BuildFolder is not null && entry.State == PluginState.Waiting))
        {
            rows.Add(("folder:" + entry.BuildFolder, ManifestRow(entry.Manifest, entry.BuildFolder!, Strings.Plugins_BadgeDevelopment, PluginStep.Approve) with { BuildFolder = entry.BuildFolder, State = Strings.Plugins_StateWaiting, Dot = PluginDot.Waits }));
        }

        foreach (var folder in _look.EmptyFolders)
        {
            rows.Add(("folder:" + folder, Unreadable(folder, Strings.Plugins_FolderEmpty) with { BuildFolder = folder, Badge = Strings.Plugins_BadgeDevelopment }));
        }

        foreach (var entry in catalog.Available)
        {
            var (badge, step) = entry.Relation switch
            {
                PluginRelation.Update => (Strings.Plugins_BadgeUpdate, PluginStep.Update),
                PluginRelation.Older => ((string?)null, PluginStep.InstallOlder),
                PluginRelation.New => (null, PluginStep.Install),
                _ => (null, PluginStep.Update),
            };
            rows.Add((FileKey(entry.Found.FilePath), ManifestRow(entry.Found.Manifest, entry.Found.FilePath, badge, step) with { Hash = entry.Found.Hash }));
        }

        foreach (var file in _look.Refused)
        {
            rows.Add((FileKey(file.FilePath), Unreadable(file.FilePath, ProblemText(file.Problem))));
        }

        rows = [.. rows.DistinctBy(row => row.Key)];
        var keys = rows.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (!keys.Contains(Rows[i].Key))
            {
                Rows.RemoveAt(i);
            }
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var at = -1;
            for (var j = i; j < Rows.Count && at < 0; j++)
            {
                at = Rows[j].Key == rows[i].Key ? j : -1;
            }

            if (at < 0)
            {
                Rows.Insert(i, new PluginListRow(rows[i].Key, rows[i].Data));
            }
            else
            {
                if (at != i)
                {
                    Rows.Move(at, i);
                }

                Rows[i].Data = rows[i].Data;
            }
        }

        if (_selected is not null && !Rows.Contains(_selected))
        {
            Selected = null;
        }

        RaiseDetails();
    }

    private PluginRowData InstalledRow(PluginEntry entry, Dictionary<PluginTile, int> tiles)
    {
        var manifest = entry.Manifest;
        var culture = CultureInfo.CurrentUICulture;
        var count = tiles.Where(tile => tile.Key.Id == manifest.Id).Sum(tile => tile.Value);
        var isBuilt = entry.BuildFolder is not null;
        var (state, dot) = entry.State switch
        {
            PluginState.Waiting => (Strings.Plugins_StateWaiting, PluginDot.Waits),
            PluginState.Disabled => (Strings.Plugins_StateDisabled, PluginDot.Off),
            PluginState.Paused => (Strings.Plugins_StatePaused, PluginDot.Off),
            PluginState.Changed => (Strings.Plugins_StateChanged, PluginDot.Bad),
            PluginState.Stopped => (Strings.Plugins_StateStopped, PluginDot.Bad),
            _ when count == 0 => (Strings.Plugins_StateNoTiles, PluginDot.Off), // nothing of it runs until there is one
            PluginState.Starting => (Strings.Plugins_StateStarting, PluginDot.Off),
            _ when isBuilt => (Strings.Plugins_StateRunningBuilt, PluginDot.Good),
            _ => (string.Format(Strings.Plugins_StateRunning, count), PluginDot.Good),
        };
        var details = _look.Places.GetValueOrDefault(entry.BuildFolder ?? entry.Installed!.Place.Folder);
        var facts = FactsOf(manifest);
        facts.Add(isBuilt ? new PluginFact(Strings.Plugins_FactFolder, Mended(entry.BuildFolder!)) : new PluginFact(Strings.Plugins_FactInstalled, details?.Made?.ToString("g", CultureInfo.CurrentCulture) ?? string.Empty));
        if (!isBuilt)
        {
            facts.Add(new PluginFact("SHA-256", GroupsOf(entry.Installed!.Hash)));
        }

        var lastLine = entry.State == PluginState.Stopped ? _desk.Hosts.Runner.LastLinesOf(manifest.Id).LastOrDefault(line => line.Length > 0) : null;
        return new PluginRowData(
            true, manifest.Name.For(culture), manifest.Version.ToString(), state, dot, isBuilt ? Strings.Plugins_BadgeDevelopment : null, manifest.Id, entry.BuildFolder ?? entry.Installed!.Place.Folder,
            entry.State == PluginState.Waiting ? PluginStep.Approve : PluginStep.None,
            facts,
            entry.State == PluginState.Waiting ? [] :
            [
                .. manifest.Tiles.Select(kind => (Kind: kind, Tile: new PluginTile(manifest.Id, kind.Kind))).Select(line => new PluginKindLine(
                    line.Tile, line.Kind.Name.For(culture), line.Kind.Description?.For(culture), string.Format(Strings.Plugins_OnBar, tiles.GetValueOrDefault(line.Tile)), _desk.Hosts.Offers.Any(offer => offer.Tile == line.Tile))),
            ])
        {
            Description = manifest.Description?.For(culture),
            Problem = entry.State switch
            {
                PluginState.Stopped => lastLine is null ? Strings.Plugins_StoppedNote : Mended(lastLine),
                PluginState.Changed => Strings.Plugins_ProblemChanged,
                _ => null,
            },
            Known = isBuilt ? null : entry.Installed,
            BuildFolder = entry.BuildFolder,
            SharesData = isBuilt && entry.Installed is not null,
            Files = details is null ? null : [.. details.Files.Select(file => new PluginFileLine(file.Path, file.Size, PluginFileChange.None))],
            IsDisabled = entry.State == PluginState.Disabled,
            CanRestart = entry.State is PluginState.Stopped or PluginState.Changed,
            Hash = isBuilt ? null : entry.Installed!.Hash,
            Icon = entry.State == PluginState.Waiting ? null : _icons.GetValueOrDefault(IconKey(entry.BuildFolder ?? entry.Installed!.Place.Folder)).Icon,
            LetterBrush = BrushOf(manifest.Id),
        };
    }

    private static PluginRowData ManifestRow(PluginManifest manifest, string path, string? badge, PluginStep step)
    {
        var facts = FactsOf(manifest);
        facts.Add(new PluginFact(Strings.Plugins_FactFrom, Mended(path)));
        return new PluginRowData(false, manifest.Name.For(CultureInfo.CurrentUICulture), manifest.Version.ToString(), Mended(path), PluginDot.None, badge, manifest.Id, path, step, facts, [])
        {
            Description = manifest.Description?.For(CultureInfo.CurrentUICulture),
            LetterBrush = BrushOf(manifest.Id),
        };
    }

    private static PluginRowData Unreadable(string path, string why) =>
        new(false, Mended(Path.GetFileName(path) is { Length: > 0 } name ? name : path), string.Empty, why, PluginDot.Bad, null, null, path, PluginStep.None, [new PluginFact(Strings.Plugins_FactFrom, Mended(path))], []) { Problem = why };

    private static List<PluginFact> FactsOf(PluginManifest manifest) =>
    [
        new(Strings.Plugins_FactAuthor, string.Format(Strings.Plugins_SaysItself, manifest.Author)),
        new(Strings.Plugins_FactId, manifest.Id),
        new(Strings.Plugins_FactUses, UsesText(manifest)),
    ];

    private static string Mended(string text) => ShowableText.Mend(text, "\uFFFD");

    private static string IconKey(string folder) => folder.ToUpperInvariant();

    /// <summary>The pictures of approved plugins: an installed one's only while it is the approved file. Read once for each content.</summary>
    private Dictionary<string, (string Hash, ImageSource? Icon)> IconsOf(PluginLook look)
    {
        var icons = new Dictionary<string, (string, ImageSource?)>();
        if (_desk.Hosts.IsAdministrator)
        {
            return icons; // no codec gets a stranger's bytes with more rights than the user's
        }

        var folders = look.Known.Where(plugin => plugin.IsApproved).Select(plugin => (plugin.Place.Folder, Hash: _desk.Hosts.Trust.ApprovalOf(plugin.Hash)?.Files.GetValueOrDefault(PluginPacker.IconName)))
            .Where(plugin => plugin.Hash is not null)
            .Concat(look.Folders.Where(folder => folder.IsApproved).Select(folder => (folder.Folder, Hash: (string?)null)));
        foreach (var (folder, hash) in folders)
        {
            icons[IconKey(folder)] = (hash ?? string.Empty, PluginIcon.Read(Path.Combine(folder, PluginPacker.IconName), hash));
        }

        return icons;
    }
}
