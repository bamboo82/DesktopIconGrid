using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace DesktopIconGrid.Views;

/// <summary>
/// Makes a window's round-button groups its own (0.17.0 WP5). WPF keeps one list of radio buttons per <c>GroupName</c> for
/// the whole UI thread and keeps two windows' buttons apart only by their visual root (<c>RadioButton.UpdateRadioButtonGroup</c>
/// with <c>KeyboardNavigation.GetVisualRoot</c>), which is null both for a window not shown yet and for a closed one. A
/// dialog given its model before it is shown therefore shares its groups with every earlier dialog of its kind that is
/// closed but not yet collected: checking the new window's button unchecks the old window's, whose two-way binding writes
/// into the old model, which checks the old window's other button, which unchecks the new one. Each group here gets a
/// name with a number of its window's own, so two windows' groups never meet.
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
