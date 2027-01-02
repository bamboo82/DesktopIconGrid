using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Imports;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.App.Tests;

/// <summary>Stands in for the dialogs: records what the bar asked or told, and answers as a test says.</summary>
internal sealed class RecordingDialogs : IDialogService
{
    public bool ConfirmAnswer { get; set; } = true;

    public List<string> Confirmations { get; } = [];

    public List<string> Notices { get; } = [];

    public List<string> Modals { get; } = [];

    /// <summary>What "the user" does in Properties before OK; <see langword="null"/> cancels.</summary>
    public Action<LauncherItem>? PropertiesEdit { get; set; }

    public bool ShowItemProperties(LauncherItem item, bool isNew, int iconSize)
    {
        if (PropertiesEdit is not { } edit)
        {
            return false;
        }

        edit(item);
        return true;
    }

    /// <summary>What "the user" saves in Settings; <see langword="null"/> cancels.</summary>
    public Func<LauncherSettings, LocalSettings, SettingsResult?> SettingsAnswer { get; set; } = (_, _) => null;

    public SettingsResult? ShowSettings(LauncherSettings current, LocalSettings local, LauncherViewModel? names = null, SettingsStart start = SettingsStart.Default)
    {
        NamesForSettings = names;
        SettingsStarts.Add(start);
        return SettingsAnswer(current, local);
    }

    /// <summary>Where each Settings asked for opened (0.19.0 plan 48).</summary>
    public List<SettingsStart> SettingsStarts { get; } = [];

    /// <summary>The bar whose names table Settings' Voice tab would open (0.17.0 plan 41 WP6).</summary>
    public LauncherViewModel? NamesForSettings { get; private set; }

    /// <summary>The text of the last question asked.</summary>
    public string? LastMessage { get; private set; }

    public List<(string Folder, bool NewestFirst)> Stacks { get; } = [];

    /// <summary>What the last stack was given to open a dropped file with a program.</summary>
    public Func<string, IReadOnlyList<string>, DesktopIconGrid.Core.Launching.LaunchResult>? StackOpenWith { get; private set; }

    public void ShowFolderStack(string name, string folder, bool newestFirst, Func<string, IReadOnlyList<string>, DesktopIconGrid.Core.Launching.LaunchResult>? openWith = null)
    {
        Stacks.Add((folder, newestFirst));
        StackOpenWith = openWith;
    }

    public bool ApprovalAnswer { get; set; }

    public List<string> ApprovalsShown { get; } = [];

    public bool ConfirmApproval(string title, string intro, string details, string approveText)
    {
        ApprovalsShown.Add(details);
        return ApprovalAnswer;
    }

    public bool ConfirmDefaultNo(string title, string message) => Confirm(title, message);

    public bool Confirm(string title, string message)
    {
        Confirmations.Add(title);
        LastMessage = message;
        return ConfirmAnswer;
    }

    public void ShowError(string title, string message) => Modals.Add(title);

    public void ShowInfo(string title, string message) => Modals.Add(title);

    public void Notify(string title, string message) => Show(Notice.Warning(title, message));

    /// <summary>The notices that report no failure; they are in <see cref="Notices"/> too.</summary>
    public List<string> Informed { get; } = [];

    /// <summary>Every notice as it was shown, with its kind and target.</summary>
    public List<Notice> Shown { get; } = [];

    public void Inform(string title, string message) => Show(Notice.Information(title, message));

    public void Show(Notice notice)
    {
        Shown.Add(notice);
        Notices.Add(notice.Title);
        if (notice.Kind == NoticeKind.Information)
        {
            Informed.Add(notice.Title);
        }
    }

    public void ShowSync()
    {
    }

    public void ShowLog(LogViewerViewModel viewModel)
    {
    }

    public void ShowNameTable(LauncherViewModel launcher)
    {
    }

    public void ShowAppLog()
    {
    }

    public string? TextAnswer { get; set; }

    /// <summary>The text the last question offered to start from.</summary>
    public string? OfferedText { get; private set; }

    /// <summary>How many times a text was asked for.</summary>
    public int TextQuestions { get; private set; }

    public string? AskText(string title, string prompt, string? initialValue)
    {
        TextQuestions++;
        OfferedText = initialValue;
        return TextAnswer;
    }

    /// <summary>What the caption window answers (0.15.0 WP7b); <see langword="null"/> is Cancel.</summary>
    public CaptionAnswer? CaptionAnswer { get; set; }

    /// <summary>The caption and look the caption window was opened with, and how often.</summary>
    public (string? Caption, TextLook? Look) OfferedCaption { get; private set; }

    public int CaptionQuestions { get; private set; }

    public CaptionAnswer? EditCaption(string? caption, TextLook? look, TextLookDefaults defaults)
    {
        CaptionQuestions++;
        OfferedCaption = (caption, look);
        return CaptionAnswer;
    }

    /// <summary>What the text look window answers (0.15.0 WP7b); <see langword="null"/> is Cancel.</summary>
    public LookAnswer? LookAnswer { get; set; }

    /// <summary>The widget's name, sample, look and defaults the text look window was opened with.</summary>
    public (string Name, string Sample, TextLook? Look, TextLookDefaults Defaults)? OfferedLook { get; private set; }

    /// <summary>The name's look and defaults it was opened with, and whether the widget is the clock (0.16.0 WP4).</summary>
    public (TextLook? NameLook, TextLookDefaults NameDefaults, bool IsClock)? OfferedNameLook { get; private set; }

    /// <summary>The value part's own word the window was opened with: 電腦名稱 for This PC's name (0.19.0 plan 48).</summary>
    public string? OfferedValuePart { get; private set; }

    public LookAnswer? EditTextLook(WidgetLookRequest request)
    {
        OfferedLook = (request.Name, request.Sample, request.Look, request.Defaults);
        OfferedNameLook = (request.NameLook, request.NameDefaults, request.IsClock);
        OfferedValuePart = request.ValuePart;
        return LookAnswer;
    }

    /// <summary>What a folder picker answers.</summary>
    public string? Folder { get; set; }

    /// <summary>Where the folder picker was last asked to open.</summary>
    public string? LastPickStart { get; private set; }

    public string? PickFolder(string title, string? initialFolder)
    {
        LastPickStart = initialFolder;
        return Folder;
    }

    /// <summary>The questions asked with named buttons, and the answers given to them in turn; none left answers with the default.</summary>
    public List<string> Choices { get; } = [];

    public Queue<int> ChoiceAnswers { get; } = new();

    /// <summary>The buttons of the last question asked with named buttons.</summary>
    public IReadOnlyList<string> LastButtons { get; private set; } = [];

    public int Choose(string title, string message, IReadOnlyList<string> buttons, int defaultButton, int? cancelButton)
    {
        Choices.Add(message);
        LastButtons = buttons;
        LastMessage = message;
        return ChoiceAnswers.Count > 0 ? ChoiceAnswers.Dequeue() : defaultButton;
    }

    public List<string> RepairRequests { get; } = [];

    public RepairResult? RepairAnswer { get; set; }

    public RepairResult? ShowRepair(ShortcutItem shortcut)
    {
        RepairRequests.Add(shortcut.Name);
        return RepairAnswer;
    }

    public IReadOnlyList<InstalledApp> AddAppAnswer { get; set; } = [];

    public IReadOnlySet<string>? OnBarSeen { get; private set; }

    public IReadOnlyList<InstalledApp> ShowAddApp(IReadOnlySet<string> locationsOnBar)
    {
        OnBarSeen = locationsOnBar;
        return AddAppAnswer;
    }

    public DesktopIconGrid.Core.Storage.LayoutHistoryEntry? HistoryAnswer { get; set; }

    public IReadOnlyList<DesktopIconGrid.Core.Storage.LayoutHistoryEntry>? HistoryOffered { get; private set; }

    public DesktopIconGrid.Core.Storage.LayoutHistoryEntry? ShowLayoutHistory(Func<IReadOnlyList<DesktopIconGrid.Core.Storage.LayoutHistoryEntry>> list)
    {
        HistoryOffered = list();
        return HistoryAnswer;
    }

    public ViewModels.ImportRequest? ImportAnswer { get; set; }

    public bool? ImportCanGroupSeen { get; private set; }

    public ViewModels.ImportRequest? ShowImport(IReadOnlyList<ShortcutItem> onBar, bool canGroup)
    {
        ImportCanGroupSeen = canGroup;
        return ImportAnswer;
    }
}

/// <summary>Records every launch and answers with <see cref="Result"/> (a failure unless a test says otherwise).</summary>
internal sealed class RecordingLauncher : ILaunchService
{
    public List<(string Location, bool AsAdministrator)> Launches { get; } = [];

    public LaunchResult Result { get; set; } = LaunchResult.Failure("nope");

    public LaunchResult Launch(ShortcutItem shortcut, bool asAdministrator = false)
    {
        Launches.Add((shortcut.Location, asAdministrator));
        return Result;
    }

    public List<(string Location, IReadOnlyList<string> Paths)> OpenedWith { get; } = [];

    /// <summary>What a drop answers (a failure unless a test says otherwise).</summary>
    public LaunchResult WithResult { get; set; } = LaunchResult.Failure("nope");

    public LaunchResult LaunchWith(ShortcutItem shortcut, IReadOnlyList<string> paths)
    {
        OpenedWith.Add((shortcut.Location, paths));
        return WithResult;
    }
}

internal sealed class NoIcons : IIconProvider
{
    public ImageSource? GetIcon(string source, int pixelSize) => null;

    public ImageSource? GetItemIcon(LauncherItem item, int pixelSize) => null;

    public ImageSource? GetFolderIcon(int pixelSize) => null;

    public bool CanResolve(string? source) => false;

    public void ClearCache()
    {
    }
}

/// <summary>Stands in for the window switcher: records what it was asked and answers as told.</summary>
internal sealed class FakeSwitcher : IWindowSwitcher
{
    /// <summary>True: a window is brought forward; false: there is none. <see cref="Kind"/> overrides it.</summary>
    public bool Answer { get; set; } = true;

    /// <summary>What the switch does, when set (a minimise of the program in front).</summary>
    public SwitchKind? Kind { get; set; }

    public int Calls { get; private set; }

    public IReadOnlySet<int>? LastProcessIds { get; private set; }

    public string? LastPackageFamily { get; private set; }

    public SwitchKind TrySwitch(IReadOnlySet<int> processIds, string? packageFamily = null)
    {
        Calls++;
        LastProcessIds = processIds;
        LastPackageFamily = packageFamily;
        return Kind ?? (Answer ? SwitchKind.Activate : SwitchKind.Launch);
    }

    /// <summary>The windows on the screen, topmost first.</summary>
    public List<WindowInfo> Shown { get; } = [];

    /// <summary>
    /// Windows that show at this many looks from now (a program that takes a moment to start); a new one comes to the top.
    /// A workspace start looks once before it starts anything, so a window meant to open for a started member needs 2 or more.
    /// </summary>
    public List<(WindowInfo Window, int Looks)> Coming { get; } = [];

    /// <summary>Where each window is: what <see cref="Capture"/> answers.</summary>
    public Dictionary<IntPtr, DesktopIconGrid.Core.Launching.SavedWindow> Positions { get; } = [];

    public List<(IntPtr Window, DesktopIconGrid.Core.Launching.SavedWindow Target)> Placed { get; } = [];

    /// <summary>How many times the windows were looked at.</summary>
    public int Looks { get; private set; }

    /// <summary>Called with the number of each look before it is answered, so a test can change the screen at a given look.</summary>
    public Action<int>? OnLook { get; set; }

    public IReadOnlyList<WindowInfo> Windows(bool withAppIds = false)
    {
        Looks++;
        OnLook?.Invoke(Looks);
        var still = new List<(WindowInfo Window, int Looks)>();
        foreach (var (window, looks) in Coming)
        {
            if (looks <= 1)
            {
                Shown.Insert(0, window);
            }
            else
            {
                still.Add((window, looks - 1));
            }
        }

        Coming.Clear();
        Coming.AddRange(still);
        return Shown.ToList();
    }

    public DesktopIconGrid.Core.Launching.SavedWindow? Capture(IntPtr window) =>
        Shown.Any(shown => shown.Handle == window) ? Positions.GetValueOrDefault(window) : null;

    public bool Place(IntPtr window, DesktopIconGrid.Core.Launching.SavedWindow target)
    {
        if (!Shown.Any(shown => shown.Handle == window))
        {
            return false;
        }

        Placed.Add((window, target));
        Positions[window] = target;
        return true;
    }

    /// <summary>A program's main window (<paramref name="bare"/>: no title bar and no border, like a splash screen).</summary>
    public static WindowInfo Window(int handle, int processId, bool bare = false) =>
        new(new IntPtr(handle), processId, "Main", IsVisible: true, IsCloaked: false, HasOwner: false, IsToolWindow: false, IsAppWindow: false, IsMinimized: false, IsBare: bare);
}

/// <summary>
/// A launcher bar on the fakes above, for tests that need a view model, or a window built on one. Nothing counts as
/// missing unless <c>isMissing</c> says so: the real check would find made-up paths missing on a CI machine.
/// </summary>
internal sealed class TestBar : IDisposable
{
    public TestBar(
        string directory,
        LauncherModel model,
        ILaunchService? launcher = null,
        IWindowSwitcher? windows = null,
        Func<ShortcutItem, bool>? isMissing = null,
        IEnumerable<ISpecialIconHandler>? handlers = null,
        DesktopIconGrid.Core.SpecialIcons.CommandTrust? trust = null,
        LayoutStorage? storage = null,
        ISpecialIconHandler? forPlugins = null)
    {
        Model = model;
        Tracker = new ProcessTracker(Dispatcher.CurrentDispatcher, Path.Combine(directory, "logs"));
        ViewModel = new LauncherViewModel(
            model,
            storage ?? new LayoutStorage(Path.Combine(directory, "layout.json")),
            new NoIcons(),
            Dialogs,
            launcher ?? new RecordingLauncher(),
            Tracker,
            new SpecialIconRegistry(handlers ?? []) { ForPlugins = forPlugins },
            action => action(),
            windows,
            isMissing ?? (_ => false),
            trust: trust);
    }

    public LauncherModel Model { get; }

    public LauncherViewModel ViewModel { get; }

    public RecordingDialogs Dialogs { get; } = new();

    public ProcessTracker Tracker { get; }

    public void Dispose() => Tracker.Dispose();
}
