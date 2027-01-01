using DesktopIconGrid.Core.Drives;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>
/// What was typed into the secret fields of plugins' tiles on this PC, by the rules of the drives' passwords (plan 52, whose
/// <see cref="ProtectedAccountMemory"/> keeps the file): protected for this Windows user on this PC, never synced, imported or
/// shown again, and in no layout, log line or exception text. Another PC or Windows user reads none of it, and that is "type it
/// again", no error. Each belongs to one field of one tile, and only that plugin's host is given it, when it asks.
/// </summary>
public sealed class PluginSecrets(IAccountMemory memory)
{
    public const string FileName = "plugin-secrets.json";

    /// <summary>The most characters of one.</summary>
    public const int MaxLength = 1000;

    /// <summary>Keeps it in place of the field's earlier one; an empty one forgets it. False when it could not be kept.</summary>
    public bool Keep(string plugin, Guid tile, string field, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length == 0 ? memory.Forget(Target(plugin, tile, field)) : value.Length <= MaxLength && memory.Remember(Target(plugin, tile, field), string.Empty, value);
    }

    public string? Find(string plugin, Guid tile, string field) => memory.Find(Target(plugin, tile, field))?.Password;

    /// <summary>Which of a tile's fields have one, also one that cannot be read here.</summary>
    public IReadOnlyList<string> FieldsOf(string plugin, Guid tile) =>
        [.. memory.List().Select(entry => entry.Target).Where(target => target.StartsWith(Target(plugin, tile, string.Empty), StringComparison.Ordinal)).Select(target => target[(target.LastIndexOf('/') + 1)..])];

    /// <summary>A removed plugin's go with it. False when one is still there.</summary>
    public bool ForgetPlugin(string plugin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plugin);
        var gone = true;
        foreach (var (target, _) in memory.List().Where(entry => entry.Target.StartsWith(plugin + "/", StringComparison.Ordinal)))
        {
            gone &= memory.Forget(target);
        }

        return gone;
    }

    /// <summary>Those of tiles that are on the bar no more go. False when one is still there.</summary>
    public bool ForgetAllBut(IReadOnlySet<Guid> tiles)
    {
        ArgumentNullException.ThrowIfNull(tiles);
        var gone = true;
        foreach (var (target, _) in memory.List().Where(entry => entry.Target.Split('/') is [_, var tile, _] && Guid.TryParseExact(tile, "N", out var id) && !tiles.Contains(id)).ToList())
        {
            gone &= memory.Forget(target);
        }

        return gone;
    }

    /// <summary>In small letters, as the memory compares; an id has no <c>/</c>, so no plugin's start is another's.</summary>
    private static string Target(string plugin, Guid tile, string field) => PluginManifest.IsId(plugin) ? $"{plugin}/{tile:N}/{field.ToLowerInvariant()}" : throw new ArgumentException("no plugin id", nameof(plugin));
}
