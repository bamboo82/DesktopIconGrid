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

    /// <summary>
    /// How the names of the bar's own settings of such a tile begin, which no field of a form can have. A plugin is not given them,
    /// so they decide nothing and are no part of an approval.
    /// </summary>
    public const string BarPrefix = "bar:";

    /// <summary>How the bar draws the tile's gauge.</summary>
    public const string GaugeStyleSetting = BarPrefix + "gauge";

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

    /// <summary>The settings as the plugin gets them: what has no value and what is the bar's own is not sent, and not hashed.</summary>
    public static IReadOnlyDictionary<string, string> Sent(IEnumerable<KeyValuePair<string, string>> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Where(setting => setting.Value is not null && !setting.Key.StartsWith(BarPrefix, StringComparison.OrdinalIgnoreCase)).ToDictionary(setting => setting.Key, setting => setting.Value, StringComparer.Ordinal);
    }

    public static bool Fits(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Sum(setting => (long)Encoding.UTF8.GetByteCount(setting.Key) + Encoding.UTF8.GetByteCount(setting.Value)) <= MaxSettingsBytes;
    }

    /// <summary>
    /// What <see cref="SpecialIcons.CommandTrust"/> approves of a tile whose kind acts: the plugin, the kind and every setting it is
    /// given, each text with its length so that none can run into the next. Looks and the name are no part of it. None for settings
    /// over the limit, wherever they came from: such a tile can be neither approved nor sent.
    /// </summary>
    /// <param name="buildFolder">
    /// Where the plugin runs from in 開發模式. It is part of the hash: a folder that says it is an installed plugin has nothing of what
    /// was approved for that one, nor the other way round (review 85 P4).
    /// </param>
    public string? HashOf(IEnumerable<KeyValuePair<string, string>> settings, string? buildFolder)
    {
        var sent = Sent(settings);
        if (!Fits(sent))
        {
            return null;
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Add(buildFolder is null ? "plugin-tile-1" : "plugin-tile-build-1");
        if (buildFolder is not null)
        {
            Add(PluginBuildFolder.Normal(buildFolder).ToUpperInvariant());
        }

        Add(Id);
        Add(Kind);
        foreach (var (name, value) in sent.OrderBy(setting => setting.Key, StringComparer.Ordinal))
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
