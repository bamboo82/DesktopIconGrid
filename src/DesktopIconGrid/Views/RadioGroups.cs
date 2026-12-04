using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace DesktopIconGrid.Views;

/// <summary>
/// Makes a window's round-button groups its own (0.17.0 WP5). WPF keeps one list of radio buttons per <c>GroupName</c> for
/// the whole UI thread and keeps two windows' buttons apart only by their visual root (<c>RadioButton.UpdateRadioButtonGroup</c>
/// with <c>KeyboardNavigation.GetVisualRoot</c>), which is null for a window not shown yet, for a closed one, and for a
/// button on a TabControl tab that is not open. A button checked with a null root therefore shares its group with the
/// buttons of that name in every closed window not yet collected: it unchecks the old window's, whose two-way binding
/// writes into the old model, which checks the old window's other button, which unchecks the new one. The program's
/// dialogs get their values inside Show, when the window is already their root (REVIEW_NOTES entry 178), so they are not
/// known to meet it; each group here gets a name with a number of its window's own all the same, so two windows' groups
/// never meet.
/// </summary>
internal static class RadioGroups
{
    private static int _windows;

    /// <summary>
    /// Gives every named group under <paramref name="root"/> (its logical tree, as XAML made it) a name of this window's
    /// own. Call it right after <c>InitializeComponent</c>, before the window gets its data.
    /// </summary>
    public static void OwnBy(DependencyObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var suffix = "#" + Interlocked.Increment(ref _windows).ToString(CultureInfo.InvariantCulture);
        foreach (var button in Buttons(root))
        {
            if (!string.IsNullOrEmpty(button.GroupName))
            {
                button.GroupName += suffix;
            }
        }
    }

    private static IEnumerable<RadioButton> Buttons(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is RadioButton button)
            {
                yield return button;
            }

            foreach (var below in Buttons(child))
            {
                yield return below;
            }
        }
    }
}
