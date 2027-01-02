using System.Globalization;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.SpecialIcons;

/// <summary>The plugins' lines in the menus (0.21.0 plan 56): the bar's 加入特殊圖示 and the tray's.</summary>
internal static class PluginMenu
{
    /// <summary>
    /// 加入插件 ▸ with the kinds that can be added, each plugin's under its name, and those that wait for their approval; then 管理插件….
    /// Without a plugin only that.
    /// </summary>
    /// <param name="add">Adds a tile of the kind.</param>
    /// <param name="manage">Opens the window 插件, at a plugin when an id is given.</param>
    public static IReadOnlyList<TrayMenuEntry> Entries(SpecialIconRegistry icons, Action<ISpecialIconHandler> add, Action<string?> manage)
    {
        ArgumentNullException.ThrowIfNull(icons);
        var culture = CultureInfo.CurrentUICulture;
        var plugins = new List<(string Name, TrayMenuEntry Entry)>();
        foreach (var plugin in icons.PluginKinds.OfType<PluginKindHandler>().GroupBy(kind => kind.Offer.Manifest.Id))
        {
            var kinds = plugin.Select(kind => new TrayMenuEntry(kind.DisplayName, () => add(kind), ToolTip: kind.Description)).ToList();
            var name = plugin.First().Offer.Manifest.Name.For(culture);
            plugins.Add((name, kinds is [var only] ? only with { Text = name } : new TrayMenuEntry(name, Children: kinds)));
        }

        foreach (var manifest in icons.PluginsWaiting)
        {
            var name = manifest.Name.For(culture);
            plugins.Add((name, new TrayMenuEntry(string.Format(Strings.Plugins_MenuWaiting, name), () => manage(manifest.Id), IsDimmed: true)));
        }

        var all = new TrayMenuEntry(Strings.Plugins_Manage, () => manage(null));
        return plugins.Count == 0
            ? [all]
            : [new TrayMenuEntry(Strings.Plugins_Add, Children: [.. plugins.OrderBy(plugin => plugin.Name, StringComparer.Create(culture, ignoreCase: true)).Select(plugin => plugin.Entry)]), TrayMenuEntry.Separator, all];
    }
}
