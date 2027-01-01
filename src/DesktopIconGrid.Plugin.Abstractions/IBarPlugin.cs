using System.Globalization;

namespace DesktopIconGrid.Plugin;

/// <summary>The version of this contract, which <c>plugin.json</c> names as <c>api</c>.</summary>
public static class PluginApi
{
    /// <summary>The <c>api</c> this contract is. It goes up when something here changes or is added; a bar runs plugins of its own and of earlier ones.</summary>
    public const int Version = 1;
}

/// <summary>
/// A plugin: the class <c>plugin.json</c> names as <c>type</c>, public and with a constructor without parameters.
/// <para>
/// <b>It runs with the user's own rights in a process of its own, and the bar does not limit what it does outside this contract.</b>
/// </para>
/// <b>Everything in this contract is called on one thread</b>, one call after another, and an <c>await</c> goes on there.
/// A call that takes long holds up the others; one that takes longer than 10 seconds ends the process, and the bar starts it again.
/// What a call throws is written to the plugin's log, and the plugin runs on. What is thrown on a thread of the plugin's own ends
/// the process.
/// <para>
/// <b>Never wait with <c>.Result</c> or <c>.Wait()</c>; use <c>await</c>.</b> What is awaited goes on on the one thread, so a wait there for
/// a method of the plugin's own that awaits something never ends. The bar ends the process then.
/// </para>
/// <para>
/// <b>Everything the plugin starts ends with it</b>, a browser too. For a page, a file or a folder that should stay open there is
/// <see cref="IPluginHost.OpenAsync"/>.
/// </para>
/// </summary>
public interface IBarPlugin
{
    /// <summary>Called once, before anything else. When it throws, the plugin has not started.</summary>
    /// <param name="host">The bar, for as long as the plugin runs.</param>
    void Start(IPluginHost host);

    /// <summary>The maker of one kind of tile. Called once for each kind of <c>plugin.json</c>, after <see cref="Start"/>.</summary>
    /// <param name="kind">The <c>kind</c> as <c>plugin.json</c> has it.</param>
    ITileFactory GetTiles(string kind);

    /// <summary>
    /// The bar closes, or the plugin is updated, disabled or removed. The tiles were disposed before. The process ends when this
    /// returns, after 2 seconds at the latest, and sooner when the bar closes; it may also end without this call.
    /// </summary>
    void Stop();
}

/// <summary>What the bar does for a plugin. May be used from any thread.</summary>
public interface IPluginHost
{
    /// <summary>A folder of the plugin's own on this PC, which is there. An update leaves it as it is; it is not synced.</summary>
    string DataFolder { get; }

    /// <summary>The bar's language. The threads of the plugin have it as their <see cref="CultureInfo.CurrentUICulture"/>.</summary>
    CultureInfo Language { get; }

    /// <summary>The bar's colours now, for a picture the plugin draws itself. The bar draws everything else in them by itself.</summary>
    BarTheme Theme { get; }

    /// <summary><see cref="Language"/>, <see cref="Theme"/> or <see cref="ITileSite.PictureSize"/> changed. The forms are asked for again after it.</summary>
    event EventHandler? LookChanged;

    /// <summary>The bar's items.</summary>
    IBar Bar { get; }

    /// <summary>Writes a line to the plugin's log, which the bar's log window shows. At most 20 a second and 3000 an hour are kept.</summary>
    void Log(string text);

    /// <summary>As <see cref="Log"/>, marked as a problem.</summary>
    /// <param name="text">What went wrong.</param>
    /// <param name="exception">Written below the text.</param>
    void LogProblem(string text, Exception? exception = null);

    /// <summary>Shows a notice of the bar. <c>plugin.json</c> must have <c>notices</c> in <c>uses</c>. At most 5 a minute are shown.</summary>
    /// <param name="title">One line, at most 60 characters.</param>
    /// <param name="text">At most 200 characters in 4 lines.</param>
    /// <exception cref="InvalidOperationException"><c>uses</c> does not have <c>notices</c>.</exception>
    void Notify(string title, string text);

    /// <summary>
    /// Has the bar open a page, a file or a folder as a double click in Explorer does, so that it stays when the plugin ends. At most 10 a
    /// minute, and not while a dialog of the bar is open. The plugin's log says what was opened.
    /// </summary>
    /// <param name="target">An http or https address, or the full path of a file or folder that is there; at most 2048 characters.</param>
    /// <param name="cancellationToken">Ends the wait, not the opening.</param>
    /// <returns>False when it was not opened.</returns>
    /// <exception cref="ArgumentException">It is neither an address nor a full path.</exception>
    Task<bool> OpenAsync(string target, CancellationToken cancellationToken = default);
}

/// <summary>The items of the bar.</summary>
public interface IBar
{
    /// <summary>
    /// The items of the bar and of its groups, names only. <c>plugin.json</c> must have <c>bar-read</c> in <c>uses</c>. At most 30 times a minute.
    /// </summary>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <exception cref="InvalidOperationException"><c>uses</c> does not have <c>bar-read</c>, or it was asked too often.</exception>
    Task<IReadOnlyList<BarEntry>> GetItemsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a shortcut of the bar as a click on it does. <c>plugin.json</c> must have <c>bar-launch</c> in <c>uses</c>.
    /// At most 10 a minute are started.
    /// </summary>
    /// <param name="item">The <see cref="BarEntry.Id"/> of a shortcut.</param>
    /// <param name="cancellationToken">Ends the wait, not the start.</param>
    /// <returns>False when there is no such shortcut, or too many were started. What the start itself comes to is not told.</returns>
    /// <exception cref="InvalidOperationException"><c>uses</c> does not have <c>bar-launch</c>.</exception>
    Task<bool> LaunchAsync(Guid item, CancellationToken cancellationToken = default);
}

/// <summary>An item of the bar.</summary>
/// <param name="Id">Stays the same as long as the item is on the bar.</param>
/// <param name="Name">Its name on the bar.</param>
/// <param name="Kind">What it is.</param>
public sealed record BarEntry(Guid Id, string Name, BarEntryKind Kind);

/// <summary>What an item of the bar is.</summary>
public enum BarEntryKind
{
    /// <summary>A program, a file, a folder or a link. Only these can be started by <see cref="IBar.LaunchAsync"/>.</summary>
    Shortcut,

    /// <summary>A group of items.</summary>
    Group,

    /// <summary>A tile of the bar's own or of a plugin.</summary>
    Tile,
}

/// <summary>The bar's colours, each as <c>#RRGGBB</c>.</summary>
/// <param name="IsDark">The background is dark and the text light.</param>
/// <param name="Background">Behind the tiles; the bar may be see-through.</param>
/// <param name="Text">Names and captions.</param>
/// <param name="Accent">What stands out.</param>
public sealed record BarTheme(bool IsDark, string Background, string Text, string Accent);
