using System.Text.Json;

namespace DesktopIconGrid.Core.Models;

/// <summary>
/// An item whose <c>$type</c> this version does not know (the layout was written by a newer build), or that cannot be read.
/// It keeps its original JSON so saving the layout again writes it back unchanged; the bar shows it
/// as a placeholder that can be moved or removed but not opened or edited.
/// </summary>
public sealed class UnknownItem : LauncherItem
{
    /// <summary>The unrecognised <c>$type</c> value (empty when the discriminator was missing).</summary>
    public string TypeDiscriminator { get; set; } = string.Empty;

    /// <summary>
    /// It is no item of a newer version but one that cannot be read: a member of the wrong kind, half a character, no object at
    /// all (0.21.0). It is kept and written back like the others; only what the bar says of it differs.
    /// </summary>
    public bool IsUnreadable { get; init; }

    /// <summary>The complete original JSON, an object except for one that <see cref="IsUnreadable"/>.</summary>
    public JsonElement Raw { get; set; }

    protected override LauncherItem CloneCore()
    {
        var copy = (UnknownItem)MemberwiseClone();
        copy.Raw = Raw.ValueKind == JsonValueKind.Undefined ? Raw : Raw.Clone();
        return copy;
    }
}
