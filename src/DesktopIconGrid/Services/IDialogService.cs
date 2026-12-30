using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Imports;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.Services;

public interface IDialogService
{
    /// <summary>
    /// Shows the Shortcut/Group Properties dialog. On Save the edits are written into <paramref name="item"/>.
    /// <paramref name="iconSize"/> is the bar's, which the Text icon window's preview is drawn at (0.12.0 A2).
    /// </summary>
    bool ShowItemProperties(LauncherItem item, bool isNew, int iconSize);

    /// <summary>
    /// The Settings dialog over copies of the bar's settings and this PC's own; what was saved, or <see langword="null"/>.
    /// <paramref name="start"/> says where it opens (This PC's name tile: on 傳送到電腦/同步 with the name selected).
    /// </summary>
    SettingsResult? ShowSettings(LauncherSettings current, DesktopIconGrid.Core.Storage.LocalSettings local, LauncherViewModel? names = null, SettingsStart start = SettingsStart.Default);

    bool Confirm(string title, string message);

    /// <summary>
    /// A Yes/No question whose default is No, for something that leaves this PC (pasted text): Enter right after the
    /// key that asked must not be a yes.
    /// </summary>
    bool ConfirmDefaultNo(string title, string message);

    /// <summary>
    /// Asks whether something that came with the bar may act on this PC (a health check), showing its full details in a
    /// wrapped, scrollable box; Cancel is the default.
    /// </summary>
    bool ConfirmApproval(string title, string intro, string details, string approveText);

    void ShowError(string title, string message);

    void ShowInfo(string title, string message);

    /// <summary>
    /// A notice that needs no decision and reports a failure or a problem: <see cref="Notice.Warning"/> (a click opens the
    /// log), shown without interrupting (tray balloon), and logged as a warning.
    /// </summary>
    void Notify(string title, string message);

    /// <summary>
    /// A notice that reports no failure (a file received, a timer's phase): <see cref="Notice.Information"/> (a click
    /// leads nowhere), logged as information (the release check of 0.11.0).
    /// </summary>
    void Inform(string title, string message);

    /// <summary>
    /// A notice from a caller that knows where a click on it should lead (0.12.0 WP1): shown without interrupting, and
    /// logged by its kind, a warning as a warning and information as information.
    /// </summary>
    void Show(Notice notice);

    /// <summary>Shows the Google Drive sync dialog.</summary>
    void ShowSync();

    /// <summary>Opens a non-modal window with a shortcut's captured output.</summary>
    void ShowLog(LogViewerViewModel viewModel);

    /// <summary>Shows the table of all item names and applies the edits.</summary>
    void ShowNameTable(LauncherViewModel launcher);

    /// <summary>Opens (or brings to the front) the application log viewer.</summary>
    void ShowAppLog();

    /// <summary>Asks for a line of text, starting from <paramref name="initialValue"/>; <see langword="null"/> on Cancel.</summary>
    string? AskText(string title, string prompt, string? initialValue);

    /// <summary>
    /// A row line's caption and its look in the text icon window's Caption mode (0.15.0 WP7b), starting from
    /// <paramref name="caption"/> and <paramref name="look"/>, with <paramref name="defaults"/>, the caption without a look;
    /// <see langword="null"/> on Cancel. An empty text is no caption.
    /// </summary>
    CaptionAnswer? EditCaption(string? caption, TextLook? look, TextLookDefaults defaults);

    /// <summary>
    /// A widget's 文字外觀… (0.15.0 WP7b): its value's look in the text icon window's Widget mode, with what the widget shows
    /// now and its text without a look; and since 0.16.0 (WP4) its name's, in a second part of the same window. Both are
    /// saved on OK; <see langword="null"/> on Cancel.
    /// </summary>
    LookAnswer? EditTextLook(WidgetLookRequest request);

    /// <summary>Asks for a folder, starting in <paramref name="initialFolder"/> when it exists; <see langword="null"/> on Cancel.</summary>
    string? PickFolder(string title, string? initialFolder);

    /// <summary>
    /// Asks <paramref name="message"/> with buttons named for what they do (0.13.0 WP1) and returns the one pressed, by its
    /// place in <paramref name="buttons"/>; closing the window answers with <paramref name="cancelButton"/>, or the default
    /// one when there is none.
    /// </summary>
    int Choose(string title, string message, IReadOnlyList<string> buttons, int defaultButton, int? cancelButton);

    /// <summary>The Repair dialog for a shortcut whose program is not on this PC; <see langword="null"/> on Cancel.</summary>
    RepairResult? ShowRepair(ShortcutItem shortcut);

    /// <summary>
    /// Opens a folder as a stack at the pointer (not modal; it closes itself when it loses the focus).
    /// <paramref name="openWith"/> opens files with a program of the stack (a file dropped onto it there).
    /// </summary>
    void ShowFolderStack(string name, string folder, bool newestFirst, Func<string, IReadOnlyList<string>, LaunchResult>? openWith = null);

    /// <summary>The Add apps dialog; the apps the user ticked (none on Cancel).</summary>
    IReadOnlyList<InstalledApp> ShowAddApp(IReadOnlySet<string> locationsOnBar);

    /// <summary>
    /// The Import dialog: what other programs keep on this PC, against the shortcuts on the bar (<paramref name="onBar"/>);
    /// <see langword="null"/> on Cancel. <paramref name="canGroup"/> offers a group per source.
    /// </summary>
    ViewModels.ImportRequest? ShowImport(IReadOnlyList<ShortcutItem> onBar, bool canGroup);

    /// <summary>
    /// Restore an earlier layout: the entry picked from what <paramref name="list"/> reads (off the window's thread: up to
    /// twenty files, maybe on a stick), or <see langword="null"/> on Cancel.
    /// </summary>
    Core.Storage.LayoutHistoryEntry? ShowLayoutHistory(Func<IReadOnlyList<Core.Storage.LayoutHistoryEntry>> list);
}

/// <summary>
/// What the Settings dialog saved: the bar's settings, which travel with it, and this PC's own, which do not; a new place
/// for the data (0.13.0 WP1), carried out once the dialog is closed, and whether this PC's bar is to be brought into the
/// portable copy instead (then nothing else of the dialog is kept).
/// </summary>
/// <param name="Original">
/// The bar's settings the window last showed (those it was handed, or a loaded copy's after the Sync window over it,
/// plan 46 WP1): what <paramref name="Settings"/> is compared with when the bar was replaced while it was open.
/// </param>
public sealed record SettingsResult(LauncherSettings Settings, DesktopIconGrid.Core.Storage.LocalSettings Local, DataMove? Move = null, bool ImportThisPc = false, ThisPcChoice? ThisPc = null, LauncherSettings? Original = null);

/// <summary>A new place for the data, chosen in Settings ▸ General and checked there (0.13.0 WP1).</summary>
/// <param name="Portable">The data goes where <c>portable.txt</c> says; false: to <c>%LocalAppData%</c>, and the file goes.</param>
/// <param name="MarkerText">What <c>portable.txt</c> is to say, as typed or as Browse made it (<c>.</c>, <c>data</c>, a full name).</param>
/// <param name="Folder">The new data folder, in full.</param>
/// <param name="Copy">The bar's data is copied there from the folder in use now.</param>
public sealed record DataMove(bool Portable, string MarkerText, string Folder, bool Copy);

/// <summary>Where Settings opens (0.19.0 plan 48).</summary>
public enum SettingsStart
{
    /// <summary>On its first tab, as before.</summary>
    Default,

    /// <summary>On 傳送到電腦/同步, with this PC's name focused and selected: a click on This PC's name tile.</summary>
    PcName,
}

/// <summary>A row line's caption as the Caption mode saved it (0.15.0 WP7b): its text, empty for none, and its look.</summary>
public sealed record CaptionAnswer(string Text, TextLook? Look);

/// <summary>
/// A widget's looks as 文字外觀… saved them: its value's (0.15.0 WP7b) and its name's (0.16.0 WP4), each
/// <see langword="null"/> when nothing differs from its own; and its name when it was changed there (0.20.1 plan 54),
/// <see langword="null"/> when it was not.
/// </summary>
public sealed record LookAnswer(TextLook? Look, TextLook? NameLook = null, string? Name = null)
{
    /// <summary>Puts the answer in a widget's own window, whose OK saves it with the rest.</summary>
    public void PutIn(ILookedWidget window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.TextLook = Look;
        window.NameLook = NameLook;
        if (Name is not null)
        {
            window.Name = Name;
        }
    }
}

/// <summary>What 文字外觀… in a widget's own window sets there: its name box and its two looks (0.20.1 plan 54).</summary>
public interface ILookedWidget
{
    string Name { get; set; }

    TextLook? TextLook { get; set; }

    TextLook? NameLook { get; set; }
}

/// <summary>
/// What 文字外觀… of a widget opens with (0.16.0 WP4): its name, what it shows now (<paramref name="Sample"/>), its value's
/// look and that text without one, its name's look and the name without one (the bar's name size and weight), and whether
/// it is the clock, whose value part is called 時間; <paramref name="ValuePart"/> names the value part otherwise (This PC's
/// name: 電腦名稱, 0.19.0 plan 48), <see langword="null"/> for 數值.
/// </summary>
public sealed record WidgetLookRequest(
    string Name, string Sample, TextLook? Look, TextLookDefaults Defaults, TextLook? NameLook, TextLookDefaults NameDefaults, bool IsClock, string? ValuePart = null);
