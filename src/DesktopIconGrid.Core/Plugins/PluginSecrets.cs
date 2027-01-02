using DesktopIconGrid.Core.Drives;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>
/// What was typed into the secret fields of plugins' tiles on this PC, by the rules of the drives' passwords (plan 52, whose
/// <see cref="ProtectedAccountMemory"/> keeps the file): protected for this Windows user on this PC, never synced, imported or
/// shown again, and in no layout, log line or exception text. Another PC or Windows user reads none of it, and that is "type it
/// again", no error. Each belongs to one field of one tile, and only that plugin's host is given it, when it asks.
/// <para>
/// With each goes the hash of the tile's settings (<see cref="PluginTile.HashOf"/>) that an OK on this PC confirmed it with: it is given only
/// while the tile has just those. Settings that come from elsewhere, another server's address among them, do not get the password that
/// was typed for the ones here, also not for a kind whose settings need no approval (review 92).
/// </para>
/// </summary>
public sealed class PluginSecrets(IAccountMemory memory)
{
    public const string FileName = "plugin-secrets.json";

    /// <summary>The most characters of one.</summary>
    public const int MaxLength = 1000;

    /// <summary>Keeps it in place of the field's earlier one; an empty one forgets it. False when it could not be kept.</summary>
    /// <param name="settings">The hash of the settings it was typed with.</param>
    public bool Keep(string plugin, Guid tile, string field, string value, string settings)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings);
        return value.Length == 0 ? memory.Forget(Target(plugin, tile, field)) : value.Length <= MaxLength && memory.Remember(Target(plugin, tile, field), settings, value);
    }

    /// <summary>What is kept for the field, when it was confirmed with the settings that have this hash.</summary>
    public string? Find(string plugin, Guid tile, string field, string settings) => memory.Find(Target(plugin, tile, field)) is { } kept && kept.User == settings ? kept.Password : null;

    /// <summary>Whether something is kept for the tile that it is not given with these settings.</summary>
    public bool IsHeld(string plugin, Guid tile, string settings) => Held(plugin, tile, settings).Count > 0;

    /// <summary>The user saw these settings on this PC and wants them: what is kept for the tile goes with them from now on. False when it could not be written.</summary>
    public bool Confirm(string plugin, Guid tile, string settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settings);
        var isDone = true;
        foreach (var (target, password) in Held(plugin, tile, settings))
        {
            isDone &= memory.Remember(target, settings, password);
        }

        return isDone;
    }

    private List<(string Target, string Password)> Held(string plugin, Guid tile, string settings) =>
    [
        .. memory.List().Where(entry => entry.User != settings && entry.Target.StartsWith(Target(plugin, tile, string.Empty), StringComparison.Ordinal))
            .Select(entry => (entry.Target, memory.Find(entry.Target)?.Password)).Where(entry => entry.Password is not null).Select(entry => (entry.Target, entry.Password!)),
    ];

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
