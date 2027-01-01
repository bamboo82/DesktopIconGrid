using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>The bar's layout as plugins have to do with it.</summary>
public static class PluginBarItems
{
    /// <summary>What a plugin that reads the bar is told: an id, a name and what it is. Never a path, an argument or a setting.</summary>
    public static IReadOnlyList<BarItem> Of(LauncherModel model) => [.. All(model).Select(item => item switch
    {
        ShortcutItem => new BarItem(item.Id, item.Name, "shortcut"),
        GroupItem => new BarItem(item.Id, item.Name, "group"),
        SpecialIconItem => new BarItem(item.Id, item.Name, "special"),
        _ => null,
    }).OfType<BarItem>()];

    /// <summary>The tiles of plugins on the bar, in its groups too.</summary>
    public static IReadOnlyList<PluginBarTile> TilesOf(LauncherModel model) =>
        [.. All(model).OfType<SpecialIconItem>().Where(item => PluginTile.Parse(item.Kind) is not null).Select(item => new PluginBarTile(item.Id, item.Kind, item.Name, new Dictionary<string, string>(item.Settings)))];

    private static IEnumerable<LauncherItem> All(LauncherModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.Items.SelectMany(item => item is GroupItem group ? group.Items.Prepend(item) : [item]);
    }
}
