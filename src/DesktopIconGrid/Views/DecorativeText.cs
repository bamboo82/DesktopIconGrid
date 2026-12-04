using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace DesktopIconGrid.Views;

/// <summary>
/// Text that is a picture only, such as a glyph beside a name (0.18.0 plan 42 WP2): nothing in the automation tree, so
/// a screen reader says the row's name and not the glyph's private-use character. WPF has no AccessibilityView to say so.
/// </summary>
public sealed class DecorativeText : TextBlock
{
    protected override AutomationPeer? OnCreateAutomationPeer() => null;
}
