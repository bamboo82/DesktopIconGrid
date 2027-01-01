using System.Security.Cryptography;
using System.Text;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>
/// The kind a plugin's tile has in the layout, <c>plugin:&lt;id&gt;/&lt;kind&gt;</c>: a special icon like the built-in ones, kept whole by
/// PCs without the plugin and by older versions.
/// </summary>
public sealed record PluginTile(string Id, string Kind)
{
    public const string Prefix = "plugin:";

    /// <summary>The most a tile's settings hold, names and texts together in UTF-8.</summary>
    public const int MaxSettingsBytes = 16 * 1024;

    /// <summary><see langword="null"/> for any other kind, and for one that is not written exactly so.</summary>
    public static PluginTile? Parse(string? itemKind)
    {
        if (itemKind?.StartsWith(Prefix, StringComparison.Ordinal) != true || itemKind.Split('/') is not [var front, var kind])
        {
            return null;
        }

        var id = front[Prefix.Length..];
        return PluginManifest.IsId(id) && PluginManifest.IsKind(kind) ? new PluginTile(id, kind) : null;
    }

    public override string ToString() => $"{Prefix}{Id}/{Kind}";

    /// <summary>The settings as the plugin gets them: what has no value is not sent, and not hashed.</summary>
    public static IReadOnlyDictionary<string, string> Sent(IEnumerable<KeyValuePair<string, string>> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Where(setting => setting.Value is not null).ToDictionary(setting => setting.Key, setting => setting.Value, StringComparer.Ordinal);
    }

    public static bool Fits(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Sum(setting => (long)Encoding.UTF8.GetByteCount(setting.Key) + Encoding.UTF8.GetByteCount(setting.Value)) <= MaxSettingsBytes;
    }

    /// <summary>
    /// What <see cref="SpecialIcons.CommandTrust"/> approves of a tile whose kind acts: the plugin, the kind and every setting it is
    /// given, each text with its length so that none can run into the next. Looks and the name are no part of it.
    /// </summary>
    public string HashOf(IEnumerable<KeyValuePair<string, string>> settings)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Add("plugin-tile-1");
        Add(Id);
        Add(Kind);
        foreach (var (name, value) in Sent(settings).OrderBy(setting => setting.Key, StringComparer.Ordinal))
        {
            Add(name);
            Add(value);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());

        void Add(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
    }
}
