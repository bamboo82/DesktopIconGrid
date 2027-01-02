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

    /// <summary>Found somewhere and not given here as a file: what the first button installs.</summary>
    public FoundPlugin? Found { get; init; }

    /// <summary>A newer version of this installed one.</summary>
    public FoundPlugin? Update { get; init; }

    public bool HasUpdate => Update is not null;

    /// <summary>Its package in the sync place.</summary>
    public SharedPluginFile? Shared { get; init; }

    /// <summary>Where it waits, of one that another PC sent.</summary>
    public string? Received { get; init; }

    /// <summary>A searched folder, which is no plugin.</summary>
    public string? SearchedFolder { get; init; }

    public bool IsFolder => SearchedFolder is not null;

    /// <summary>A line over the details that is no problem.</summary>
    public string? Hint { get; init; }

    public bool HasHint => Hint is not null;

    public bool CanRemove { get; init; } = true;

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

    public string Group { get; init; } = IsInstalled ? Strings.Plugins_Installed : Strings.Plugins_Available;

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
    private bool _wantsInstalled;
    private string? _wantedPackage;
    private string _seen = string.Empty;

    public PluginsViewModel(PluginDesk desk)
    {
        _desk = desk ?? throw new ArgumentNullException(nameof(desk));
        RowsView = new ListCollectionView(Rows);
        RowsView.GroupDescriptions!.Add(new PropertyGroupDescription(nameof(PluginListRow.Group)) { GroupNames = { Strings.Plugins_Installed, Strings.Plugins_Missing, Strings.Plugins_Available, Strings.Plugins_Folders } }); // in this order, whichever comes first
        desk.Hosts.OffersChanged += OnOffersChanged;
        desk.Hosts.Trust.Changed += OnTrustChanged;
        desk.Bar.LocalChanged += OnChanged;
        desk.Bar.LayoutReplaced += OnBarChanged;
        desk.Bar.LayoutChanged += OnBarChanged;
        if (desk.Exchange is { } exchange)
        {
            exchange.Changed += OnExchangeChanged;
        }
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

    /// <summary>同步已安裝的插件檔.</summary>
    public bool IsSharing
    {
        get => _desk.Exchange?.IsSharing == true;
        set
        {
            if (_desk.Exchange is { } exchange)
            {
                exchange.IsSharing = value;
                OnPropertyChanged();
            }
        }
    }

    public bool ShowsSharing => _desk.Exchange is not null;

    public bool CanShare => _desk.Exchange?.CanShare == true;

    public string ShareTip => CanShare ? Strings.Plugins_ShareTip : Strings.Plugins_ShareNoPlace;

    public string? SharingProblem => IsSharing ? _desk.Exchange?.SharingProblem : null;

    /// <summary>How much of the place is used, under the tick.</summary>
    public string? SharedUsed => IsSharing && _desk.Exchange?.Shared is { State: PluginPlaceState.Looked } ? string.Format(Strings.Plugins_SharedUsed, SizeText(_desk.Exchange.SharedBytes), SharedPlugins.MaxTotalBytes >> 20) : null;

    public bool HasSharedUsed => SharedUsed is not null;

    public bool HasSharingProblem => SharingProblem is not null;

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

    public bool CanRemove => Data is { CanRemove: true };

    /// <summary>An installed one's package can be taken out of the sync place, and stays here.</summary>
    public bool CanDeleteShared => Data is { IsInstalled: true, Shared: not null };

    public bool CanSend => _desk.Exchange?.Peers is not null && Data is { IsInstalled: true, Known.IsApproved: true };

    public string RemoveText => Data switch
    {
        { IsInstalled: true } or null => Strings.Plugins_Remove,
        { SearchedFolder: not null } => Strings.Plugins_RemoveFolder,
        { Shared: not null } => Strings.Plugins_DeleteShared,
        { Received: not null } => Strings.Plugins_RemoveReceived,
        _ => Strings.Plugins_RemoveFromList,
    };

    public void Close()
    {
        _isClosed = true;
        _desk.Hosts.OffersChanged -= OnOffersChanged;
        _desk.Hosts.Trust.Changed -= OnTrustChanged;
        _desk.Bar.LocalChanged -= OnChanged;
        _desk.Bar.LayoutReplaced -= OnBarChanged;
        _desk.Bar.LayoutChanged -= OnBarChanged;
        if (_desk.Exchange is { } exchange)
        {
            exchange.Changed -= OnExchangeChanged;
        }
    }

    /// <summary>Chooses the plugin with this id, as soon as it is found.</summary>
    public void Select(string id)
    {
        (_wanted, _wantsInstalled) = (id, false);
        if (_isLooked)
        {
            TakeWanted();
        }
    }

    /// <summary>Chooses the package with this path, as soon as it is found.</summary>
    public void SelectFile(string path)
    {
        _wantedPackage = path;
        if (_isLooked)
        {
            TakeWanted();
        }
    }

    /// <summary>Looks into the other places too: when the window opens, with F5, and once in a while.</summary>
    public async Task SearchAsync()
    {
        if (_desk.Exchange is { } exchange && !_isClosed)
        {
            await exchange.LookAsync(withFolders: true, isSeen: true);
            await exchange.ShareAsync();
        }
    }

    /// <summary>搜尋資料夾….</summary>
    public async Task SearchFolderAsync(string folder)
    {
        if (!_desk.AddSearchedFolder(folder))
        {
            Say(string.Format(Strings.Plugins_TooManySearched, PluginScan.MaxFolders), isFailure: true);
            return;
        }

        Say(string.Empty);
        await RefreshAsync();
        Selected = Rows.FirstOrDefault(row => row.Key == SearchKey(folder)) ?? Selected;
        await SearchAsync();
    }

    /// <summary>The PCs the chosen plugin can go to now.</summary>
    public IReadOnlyList<PluginPeer> Peers() => _desk.Exchange?.Peers?.Now() ?? [];

    /// <summary>傳送到電腦. Goes on beside everything else, also with the window closed: then a notice says when it failed.</summary>
    public async Task SendAsync(PluginPeer peer)
    {
        ArgumentNullException.ThrowIfNull(peer);
        if (!CanSend || Data is not { Known: { } known } data)
        {
            return;
        }

        Say(string.Format(Strings.Plugins_Sending, data.Name, peer.Name));
        var problem = await _desk.SendAsync(known, peer);
        var text = problem is null ? string.Format(Strings.Plugins_Sent, data.Name, peer.Name) : string.Format(Strings.Plugins_NotSent, data.Name, peer.Name, problem);
        if (!_isClosed)
        {
            Say(text, isFailure: problem is not null);
        }
        else if (problem is not null)
        {
            _desk.Hosts.ShowNotice?.Invoke(Notice.Warning(peer.Name, text));
        }
    }

    /// <summary>檢視並更新….</summary>
    public Task UpdateAsync() => DoAsync(async () =>
    {
        if (Data?.Update is { } update && _desk.CanInstall)
        {
            Tell(await InstallAsync(update), update.FilePath);
        }
    });

    /// <summary>從同步位置刪除…, of an installed one.</summary>
    public Task DeleteSharedAsync() => DoAsync(async () =>
    {
        if (CanDeleteShared)
        {
            await DeleteSharedAsync(Data!);
        }
    });

    private async Task DeleteSharedAsync(PluginRowData data)
    {
        if (!_isClosed && Confirm(Strings.Plugins_Title, string.Format(Strings.Plugins_DeleteSharedQuestion, data.Name, data.Version)))
        {
            var problem = await _desk.Exchange!.DeleteSharedAsync(data.Shared!);
            Say(problem ?? Strings.Plugins_SharedDeleted, isFailure: problem is not null);
        }
    }

    private Task<PluginResult> InstallAsync(FoundPlugin found) => _look.Found.Contains(found)
        ? _desk.InstallAsync(found.FilePath, Ask, AskOlder)
        : _desk.InstallFoundAsync(found, question => Ask(question with { Note = NoteOf(found) }), AskOlder);

    private static string SourceOf(FoundPlugin found, string? pc) => found.Place.Kind switch
    {
        PluginPlaceKind.Sync => Strings.Plugins_FromSync,
        PluginPlaceKind.Received => string.Format(Strings.Plugins_FromPc, pc ?? "?"),
        _ => Mended(found.FilePath),
    };

    private string NoteOf(FoundPlugin found) => found.Place.Kind switch
    {
        PluginPlaceKind.Sync => Strings.Plugins_FromSyncNote,
        PluginPlaceKind.Received => string.Format(Strings.Plugins_FromPcNote, PcOf(found) ?? "?"),
        _ => string.Format(Strings.Plugins_FromFolderNote, Mended(found.Place.Folder)),
    };

    private string? PcOf(FoundPlugin found) => found.Hash is { } hash ? _desk.Exchange?.Inbox.Arrivals.Of(hash)?.Pc : null;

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
            { Found: { } found } => await InstallAsync(found),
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
        if (Data is not { CanRemove: true } data)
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
            else if (data.SearchedFolder is { } searched)
            {
                _desk.RemoveSearchedFolder(searched);
            }
            else if (data.Shared is not null)
            {
                await DeleteSharedAsync(data);
            }
            else if (data.Received is { } received)
            {
                if (data.Found is { } found && !Confirm(Strings.Plugins_Title, string.Format(Strings.Plugins_RemoveReceivedQuestion, data.Name, data.Version, PcOf(found) ?? "?")))
                {
                    return;
                }

                await _desk.Exchange!.RemoveReceivedAsync(received);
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

    private static string SearchKey(string folder) => "search:" + folder.ToUpperInvariant();

    private static string FileKey(string path) => "file:" + path.ToUpperInvariant();

    private bool Ask(PluginToApprove question) => !_isClosed && AskApproval(question);

    private bool AskOlder(PluginToApprove question) =>
        !_isClosed && Confirm(Strings.Plugins_ApproveTitle, string.Format(Strings.Plugins_OlderQuestion, question.Manifest.Name.For(CultureInfo.CurrentUICulture), question.Before, question.Manifest.Version));

    /// <summary>Something the window did failed in a way nobody thought of.</summary>
    internal void Fail(Exception ex)
    {
        AppLog.Default.Error("Plugins", "Something in the window failed", ex);
        if (!_isClosed)
        {
            Say(ex.Message, isFailure: true);
        }
    }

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
            (_wanted, _wantsInstalled) = (id, true); // with the next look, which has it: until then the list knows only its file
        }

        var (text, isFailure) = result.Done switch
        {
            PluginDone.UntilExit => (Strings.Plugins_UntilExit, false),
            PluginDone.AlreadyHere => (Strings.Plugins_AlreadyHere, false),
            PluginDone.TooManyApprovals => (string.Format(Strings.Plugins_TooManyApprovals, PluginTrust.MaxEntries), true),
            PluginDone.TooManyFolders => (string.Format(Strings.Plugins_TooManyFolders, PluginBuildFolder.MaxFolders), true),
            PluginDone.InUse => (string.Format(Strings.Plugins_InUse, what), true),
            PluginDone.StillApproved => (string.Format(Strings.Plugins_StillApproved, what), true),
            PluginDone.OldApprovalStays => (string.Format(Strings.Plugins_OldApprovalStays, Mended(result.Detail ?? what)), true),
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

    private void OnExchangeChanged(object? sender, EventArgs e)
    {
        foreach (var name in new[] { nameof(IsSharing), nameof(CanShare), nameof(ShareTip), nameof(SharingProblem), nameof(HasSharingProblem), nameof(SharedUsed), nameof(HasSharedUsed) })
        {
            OnPropertyChanged(name);
        }

        if (_isLooked && !_isClosed)
        {
            Show();
            TakeWanted();
        }
    }

    private void RaiseDetails()
    {
        foreach (var name in new[]
        {
            nameof(Data), nameof(HasSelection), nameof(ShowsNothing), nameof(StepText), nameof(HasStep), nameof(HasSwitch), nameof(SwitchText), nameof(CanRestart), nameof(CanExport), nameof(CanShowLog), nameof(CanRemove),
            nameof(RemoveText), nameof(CanSend), nameof(CanDeleteShared),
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

        if (_wantedPackage is { } package)
        {
            if (Rows.FirstOrDefault(row => row.Key == FileKey(package)) is { } row)
            {
                _wantedPackage = null;
                Selected = row;
            }
            else if (_desk.Exchange?.IsLooking != true)
            {
                _wantedPackage = null; // installed or gone meanwhile
            }
        }

        if (_wanted is { } wanted && SelectNow(wanted, _wantsInstalled))
        {
            _wanted = null;
        }
        else if (_wanted is { } missing && !_isBusy && !_wantsInstalled)
        {
            _wanted = null;
            Say(string.Format(Strings.Plugin_NotHere, missing));
        }

        if (Selected is null && Rows.Count > 0)
        {
            Selected = RowsView.Cast<PluginListRow>().FirstOrDefault(row => row.Group != Strings.Plugins_Folders); // a folder is no plugin to begin with
        }
    }

    private bool SelectNow(string id, bool isInstalled = false)
    {
        if ((Rows.FirstOrDefault(row => row.Data.Id == id && row.Data.IsInstalled) ?? Rows.FirstOrDefault(row => row.Data.Id == id && !isInstalled)) is not { } row)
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
        var exchange = _desk.Exchange;
        var catalog = PluginCatalog.Make(_look.Known, _look.Folders, _look.Found.Concat(exchange?.Found ?? []), situation, exchange?.Inbox.Arrivals ?? new PluginArrivals(null));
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

        AddMissing(rows, catalog); // before the files: a tile's plugin is asked for by its id, and this is its line
        foreach (var entry in catalog.Available)
        {
            var (badge, step) = entry.Relation switch
            {
                PluginRelation.Update => (Strings.Plugins_BadgeUpdate, PluginStep.Update),
                PluginRelation.Older => ((string?)null, PluginStep.InstallOlder),
                PluginRelation.New => (null, PluginStep.Install),
                _ => (null, PluginStep.Update),
            };
            var row = ManifestRow(entry.Found.Manifest, entry.Found.FilePath, badge, step) with { Hash = entry.Found.Hash };
            if (!_look.Found.Contains(entry.Found))
            {
                row = row with
                {
                    Found = entry.Found,
                    State = SourceOf(entry.Found, entry.FromPc),
                    Facts = [.. row.Facts, new PluginFact(Strings.Plugins_FactNote, NoteOf(entry.Found))],
                    Shared = entry.Found.Shared,
                    Received = entry.Found.Place.Kind == PluginPlaceKind.Received ? entry.Found.FilePath : null,
                    CanRemove = entry.Found.Place.Kind != PluginPlaceKind.Folder,
                };
            }

            rows.Add((FileKey(entry.Found.FilePath), row));
        }

        foreach (var file in _look.Refused)
        {
            rows.Add((FileKey(file.FilePath), Unreadable(file.FilePath, ProblemText(file.Problem))));
        }

        foreach (var file in exchange?.Refused ?? [])
        {
            rows.Add((FileKey(file.FilePath), Unreadable(file.FilePath, ProblemText(file.Problem)) with { Shared = file.Shared, Received = file.Place.Kind == PluginPlaceKind.Received ? file.FilePath : null, CanRemove = file.Place.Kind != PluginPlaceKind.Folder }));
        }

        AddSearched(rows);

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

    /// <summary>The plugins whose tiles came with the bar, from another PC, and which are not here.</summary>
    private void AddMissing(List<(string Key, PluginRowData Data)> rows, PluginCatalog catalog)
    {
        var here = rows.Where(row => row.Data.IsInstalled).Select(row => row.Data.Id).Concat(_look.Folders.Select(folder => folder.Manifest.Id)).ToHashSet(StringComparer.Ordinal);
        foreach (var tiles in PluginBarItems.TilesOf(_desk.Bar.Model).Select(tile => (Tile: tile, Kind: PluginTile.Parse(tile.Kind))).Where(tile => tile.Kind is not null && !here.Contains(tile.Kind.Id)).GroupBy(tile => tile.Kind!.Id).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var offered = catalog.Available.FirstOrDefault(entry => entry.Found.Manifest.Id == tiles.Key); // the newest stands first
            var names = string.Join(Strings.Plugins_ListSeparator, tiles.Select(tile => Mended(tile.Tile.Name)).Distinct(StringComparer.CurrentCulture).Take(10));
            rows.Add(("missing:" + tiles.Key, new PluginRowData(
                false, offered?.Found.Manifest.Name.For(CultureInfo.CurrentUICulture) ?? names, offered?.Found.Manifest.Version.ToString() ?? string.Empty, string.Format(Strings.Plugins_StateMissing, tiles.Count()), PluginDot.Off, null,
                tiles.Key, offered?.Found.FilePath, offered is null ? PluginStep.None : PluginStep.Install,
                [new PluginFact(Strings.Plugins_FactId, tiles.Key), new PluginFact(Strings.Plugins_FactIcons, names)], [])
            {
                Group = Strings.Plugins_Missing,
                Found = offered?.Found,
                Hint = offered is null ? Strings.Plugins_MissingNowhere : string.Format(Strings.Plugins_MissingOffered, SourceOf(offered.Found, offered.FromPc)),
                CanRemove = false,
                LetterBrush = BrushOf(tiles.Key),
            }));
        }
    }

    private void AddSearched(List<(string Key, PluginRowData Data)> rows)
    {
        if (_desk.Exchange is not { } exchange)
        {
            return;
        }

        if (exchange.IsSharing)
        {
            rows.Add(("search:", Row(exchange.Shared, Strings.Plugins_SyncPlace, exchange.Shared?.Place.Folder) with { CanRemove = false }));
        }

        rows.AddRange((_desk.Bar.Local.PluginFolders ?? []).Select(folder => (SearchKey(folder), Row(exchange.FolderAt(folder), Mended(folder), folder) with { SearchedFolder = folder })));

        static PluginRowData Row(PluginPlaceResult? result, string name, string? folder)
        {
            var (state, dot) = result switch
            {
                null => (Strings.Plugins_FolderLooking, PluginDot.Off),
                { State: PluginPlaceState.NoAnswer } => (Strings.Plugins_FolderNoAnswer, PluginDot.Bad),
                { State: PluginPlaceState.TooSlow } => (Strings.Plugins_FolderTooSlow, PluginDot.Bad),
                { State: not PluginPlaceState.Looked } => (Strings.Plugins_FolderNotReadable, PluginDot.Bad),
                { Found.Count: 0 } => (Strings.Plugins_FolderNothing, PluginDot.None),
                _ => (string.Format(result.IsCut ? Strings.Plugins_FolderCut : Strings.Plugins_FolderFound, result.Found.Count), PluginDot.None),
            };
            return new PluginRowData(false, name, string.Empty, state, dot, null, null, folder, PluginStep.None, folder is null ? [] : [new PluginFact(Strings.Plugins_FactFrom, Mended(folder))], []) { Group = Strings.Plugins_Folders };
        }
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
        var update = entry.State == PluginState.Waiting ? null : entry.Update;
        var details = _look.Places.GetValueOrDefault(entry.BuildFolder ?? entry.Installed!.Place.Folder);
        var facts = FactsOf(manifest);
        facts.Add(isBuilt ? new PluginFact(Strings.Plugins_FactFolder, Mended(entry.BuildFolder!)) : new PluginFact(Strings.Plugins_FactInstalled, details?.Made?.ToString("g", CultureInfo.CurrentCulture) ?? string.Empty));
        if (!isBuilt)
        {
            facts.Add(new PluginFact("SHA-256", GroupsOf(entry.Installed!.Hash)));
        }

        var lastLine = entry.State == PluginState.Stopped ? _desk.Hosts.Runner.LastLinesOf(manifest.Id).LastOrDefault(line => line.Length > 0) : null;
        return new PluginRowData(
            true, manifest.Name.For(culture), manifest.Version.ToString(), state, dot, isBuilt ? Strings.Plugins_BadgeDevelopment : update is not null ? Strings.Plugins_BadgeUpdate : null, manifest.Id, entry.BuildFolder ?? entry.Installed!.Place.Folder,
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
            Update = update,
            Hint = update is null ? null : string.Format(Strings.Plugins_UpdateFound, update.Manifest.Version, SourceOf(update, PcOf(update))),
            Shared = isBuilt ? null : _desk.Exchange?.SharedOf(entry.Installed!.Hash),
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
