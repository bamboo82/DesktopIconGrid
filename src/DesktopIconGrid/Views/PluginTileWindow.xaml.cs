using System.Windows;
using System.Windows.Controls;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.Views;

/// <summary>The Properties of a plugin's tile (0.21.0 plan 56, <see cref="PluginTileViewModel"/>).</summary>
public partial class PluginTileWindow : Window
{
    public PluginTileWindow()
    {
        InitializeComponent();
        DialogTheme.Apply(this);
        var look = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        look.Tick += (_, _) =>
        {
            if (DataContext is not PluginTileViewModel { HasForm: false, LookForForm: { } lookForForm } || lookForForm())
            {
                look.Stop();
            }
        };
        Loaded += (_, _) => look.Start();
        Closed += (_, _) => look.Stop();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => (DataContext as PluginTileViewModel)?.Confirm();

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void TextLook_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is PluginTileViewModel viewModel
            && Services.TextLookWindows.Widget(this, viewModel.ItemId, viewModel.Name.Trim(), viewModel.TextLook, viewModel.NameLook, isClock: false) is { } answer)
        {
            answer.PutIn(viewModel);
        }
    }

    private void PickColour_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PluginColorRow row } && ColourPickerWindow.Pick(this, row.Shown, presets: SettingsViewModel.ColorPresets) is { } colour)
        {
            row.Text = colour;
        }
    }

    private void Secret_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox { DataContext: PluginSecretRow row } box)
        {
            row.Type(box.Password);
        }
    }

    private void Forget_Click(object sender, RoutedEventArgs e) => ((sender as FrameworkElement)?.DataContext as PluginSecretRow)?.Forget();
}
