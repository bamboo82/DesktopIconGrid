using System.Reflection;
using System.Text.Json.Serialization;

namespace DesktopIconGrid.Core.Models;

/// <summary>
/// What a window changed in the settings it was handed, put onto settings that may have been replaced meanwhile (0.19.0
/// plan 46 WP1): a copy loaded while Settings was open keeps every setting the window did not change.
/// </summary>
public sealed partial class LauncherSettings
{
    /// <summary>
    /// Every setting that is stored: the public properties with a getter and a setter that JSON writes. Unknown JSON
    /// (<see cref="ExtensionData"/>) is no setting of the window's and is never taken from it.
    /// </summary>
    private static readonly PropertyInfo[] Stored = typeof(LauncherSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(property => property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0
            && property.Name != nameof(ExtensionData)
            && property.GetCustomAttribute<JsonIgnoreAttribute>() is not { Condition: JsonIgnoreCondition.Always })
        .ToArray();

    /// <summary>The names of the stored settings that differ between <paramref name="original"/> and these.</summary>
    public IReadOnlyList<string> ChangesSince(LauncherSettings original)
    {
        ArgumentNullException.ThrowIfNull(original);
        return Stored.Where(property => !Same(property.GetValue(original), property.GetValue(this))).Select(property => property.Name).ToList();
    }

    /// <summary>
    /// Puts onto these settings each stored setting that <paramref name="edited"/> changed against
    /// <paramref name="original"/> (what the window was handed); every other setting, and the unknown JSON, stays as it
    /// is here. Returns the names of the settings taken.
    /// </summary>
    public IReadOnlyList<string> ApplyChanges(LauncherSettings original, LauncherSettings edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        var changed = edited.ChangesSince(original);
        foreach (var property in Stored.Where(property => changed.Contains(property.Name)))
        {
            var value = property.GetValue(edited);
            property.SetValue(this, value is Dictionary<string, string> map ? new Dictionary<string, string>(map) : value);
        }

        Normalize();
        return changed;
    }

    private static bool Same(object? a, object? b) => (a, b) switch
    {
        (Dictionary<string, string> x, Dictionary<string, string> y) => x.Count == y.Count && x.All(pair => y.TryGetValue(pair.Key, out var other) && other == pair.Value),
        _ => Equals(a, b),
    };
}
