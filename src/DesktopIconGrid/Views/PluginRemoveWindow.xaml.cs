using System.Windows;
using DesktopIconGrid.Resources;

namespace DesktopIconGrid.Views;

/// <summary>Asks before a plugin is removed, and whether what it keeps goes too; 取消 is the default (0.21.0 plan 56).</summary>
public partial class PluginRemoveWindow : Window
{
    /// <param name="isFolder">Only its build folder is taken off the list.</param>
    /// <param name="sharesData">An installed one of the same id stays and uses its data, so they are not offered.</param>
    public PluginRemoveWindow(string name, bool isFolder, bool sharesData = false)
    {
        InitializeComponent();
        DialogTheme.Apply(this);
        WorkAreaFit.Attach(this);
        QuestionText.Text = string.Format(Strings.Plugins_RemoveQuestion, name);
        DataBox.Visibility = sharesData ? Visibility.Collapsed : Visibility.Visible;
        SharedText.Visibility = sharesData ? Visibility.Visible : Visibility.Collapsed;
        EffectText.Text = isFolder ? Strings.Plugins_RemoveFolderEffect : Strings.Plugins_RemoveEffect;
    }

    /// <returns>Whether its data go too; <see langword="null"/> for Cancel.</returns>
    public static bool? Ask(Window owner, string name, bool isFolder, bool sharesData)
    {
        var window = new PluginRemoveWindow(name, isFolder, sharesData) { Owner = owner };
        return window.ShowDialog() == true ? !sharesData && window.DataBox.IsChecked == true : null;
    }

    private void Remove_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
