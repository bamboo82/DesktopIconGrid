namespace DesktopIconGrid.Plugin;

/// <summary>Makes the tiles of one kind and says what can be set for them.</summary>
public interface ITileFactory
{
    /// <summary>
    /// The form of the tile's Properties, at most 40 fields; empty for none. Asked for after the start and again after
    /// <see cref="IPluginHost.LookChanged"/>, so texts may follow <see cref="IPluginHost.Language"/>.
    /// </summary>
    IReadOnlyList<FormField> Form => [];

    /// <summary>A tile of this kind is on the bar. It is shown as starting until its first <see cref="ITileSite.Show"/>.</summary>
    /// <param name="site">The tile's place on the bar, until <see cref="IDisposable.Dispose"/> is called.</param>
    ITile Create(ITileSite site);
}

/// <summary>A plugin's tile. <see cref="IDisposable.Dispose"/> is called when it leaves the bar. There is no double click: a click acts at once.</summary>
public interface ITile : IDisposable
{
    /// <summary>The user changed the settings, a secret or the tile's name; <see cref="ITileSite.Settings"/> and <see cref="ITileSite.Name"/> have the new ones.</summary>
    void SettingsChanged()
    {
    }

    /// <summary>A click, or Enter.</summary>
    /// <param name="keys">What was held down with it.</param>
    void Clicked(ClickKeys keys)
    {
    }

    /// <summary>The mouse wheel was turned over the tile. Only for a kind whose <c>takes</c> in <c>plugin.json</c> has <c>wheel</c>; over others the bar scrolls.</summary>
    /// <param name="steps">Up is positive.</param>
    void Wheel(int steps)
    {
    }

    /// <summary>Files or folders were dropped or pasted on the tile. Only for a kind whose <c>takes</c> has <c>files</c>.</summary>
    /// <param name="paths">Their full paths.</param>
    void Dropped(IReadOnlyList<string> paths)
    {
    }

    /// <summary>A text was dropped or pasted on the tile, one from a web page or an editor. Only for a kind whose <c>takes</c> has <c>text</c>.</summary>
    /// <param name="text">At most 32768 characters, as the bar sends a text to another PC; a longer one is not told.</param>
    void DroppedText(string text)
    {
    }

    /// <summary>A line of the tile's own menu lines (<see cref="ITileSite.SetMenu"/>) was chosen.</summary>
    /// <param name="id">The line's <see cref="MenuEntry.Id"/>.</param>
    void MenuChosen(string id)
    {
    }
}

/// <summary>The keys held down with a click.</summary>
[Flags]
public enum ClickKeys
{
    /// <summary>A plain click.</summary>
    None = 0,

    /// <summary>Ctrl.</summary>
    Ctrl = 1,

    /// <summary>Shift.</summary>
    Shift = 2,

    /// <summary>Alt.</summary>
    Alt = 4,
}

/// <summary>A tile's place on the bar. May be used from any thread; after the tile was disposed, what is shown is dropped.</summary>
public interface ITileSite
{
    /// <summary>The tile's own id, the same after a restart.</summary>
    Guid Id { get; }

    /// <summary>
    /// The name the user gave the tile on the bar, for a tooltip, say; <see cref="ITile.SettingsChanged"/> tells of a new one. It is no
    /// part of what the user approves for a kind that acts, so what the tile does must not follow it.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// The side in pixels a picture is drawn at on this bar now: the icon size times the screen's scale, 256 at most. A larger
    /// picture is scaled down. It changes with <see cref="IPluginHost.LookChanged"/>.
    /// </summary>
    int PictureSize { get; }

    /// <summary>
    /// The settings by the names of the form's fields, whatever their capitals. Always texts: a number as <c>1.5</c>, a tick as
    /// <c>true</c> or <c>false</c>, a colour as <c>#RRGGBB</c>. One that was never set is not in it; a secret never is.
    /// They travel with the bar to the user's other PCs, and only the user changes them.
    /// </summary>
    IReadOnlyDictionary<string, string> Settings { get; }

    /// <summary>What the user typed into a <see cref="SecretField"/> on this PC, or <see langword="null"/>. Ask when it is needed and do not keep it longer.
    /// It goes with the <see cref="Settings"/> of the moment it is asked for: when the user changes them meanwhile it is
    /// <see langword="null"/>, and <see cref="ITile.SettingsChanged"/> follows. Read the settings on the same thread just before, and use those.
    /// It is <see langword="null"/> too while the settings are not those the user confirmed it with on this PC, as when they arrived from another
    /// one: a password typed for one server is not given with another's address. The tile's Properties tell the user, and
    /// <see cref="ITile.SettingsChanged"/> follows when they confirm.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <exception cref="InvalidOperationException">It was asked more than 120 times in a minute.</exception>
    Task<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Shows a face in place of the one before. At most 4 a second are shown; of more, the last one is. One that is over a limit
    /// is not shown, and the plugin's log says why.
    /// </summary>
    void Show(TileFace face);

    /// <summary>The tile's own lines in its menu, in place of the ones before; at most 10.</summary>
    void SetMenu(IReadOnlyList<MenuEntry> entries);
}

/// <summary>A line in a tile's menu.</summary>
/// <param name="Id">Small letters, digits and hyphens, at most 32; different for each line.</param>
/// <param name="Text">One line, at most 60 characters.</param>
/// <param name="IsTicked">With a tick before it.</param>
/// <param name="IsEnabled">False shows it in grey, and it cannot be chosen.</param>
public sealed record MenuEntry(string Id, string Text, bool IsTicked = false, bool IsEnabled = true);
