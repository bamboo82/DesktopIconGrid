using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        RadioGroups.OwnBy(this); // its round-button groups its own, before it has data (0.17.0 WP5)
        DialogTheme.Apply(this);
        DialogTheme.BaseListBoxRows(NeighborList, (Style)NeighborList.Resources["NeighborRowStyle"]); // the look's own row, selection and all
        NeighborMapGrid.LayoutUpdated += (_, _) => JoinNeighborLines();
        WorkAreaFit.Attach(this);
        PaintCustomThemeBlock();
        DataContextChanged += (sender, e) =>
        {
            if (e.OldValue is SettingsViewModel before)
            {
                before.PropertyChanged -= OnViewModelPropertyChanged;
            }

            if (ViewModel is { } viewModel)
            {
                viewModel.ConfirmInstall ??= AskToInstallFont;
                viewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
        };
        Closed += (_, _) =>
        {
            if (ViewModel is { } viewModel)
            {
                viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }
        };
        Closed += (_, _) => ViewModel?.CancelInstall(); // Cancel, and Save too: a download does not outlive the window

        // The picture's row follows a fetch of it through sync while the window is open (0.15.0 WP5b).
        PictureTransfers.StateChanged += OnPictureTransfer;
        Closed += (_, _) => PictureTransfers.StateChanged -= OnPictureTransfer;
        Loaded += (_, _) =>
        {
            if (Start == SettingsStart.PcName)
            {
                ShowPcName();
            }
        };
    }

    /// <summary>Where the window opens (0.19.0 plan 48): This PC's name tile opens it on the name.</summary>
    public SettingsStart Start { get; init; }

    /// <summary>
    /// 傳送到電腦/同步 with this PC's name focused and its text selected, so typing replaces it (0.19.0 plan 48 P7): where a click
    /// on This PC's name tile leads.
    /// </summary>
    internal void ShowPcName()
    {
        Tabs.SelectedIndex = PageList.ToList().IndexOf(SendToPage);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            PcNameBox.BringIntoView();
            PcNameBox.Focus();
            Keyboard.Focus(PcNameBox);
            PcNameBox.SelectAll();
        });
    }

    /// <summary>
    /// The question before the font is downloaded (0.12.0 WP5): the app's own confirmation window, whose default is
    /// Cancel, with where it comes from, what it must be, and where it goes.
    /// </summary>
    private bool AskToInstallFont()
    {
        var source = Core.Fonts.TaipeiSans.Light;
        var details = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Strings.FontInstall_Details,
            source.Url,
            source.FileName,
            source.Size,
            source.Sha256,
            ChineseFontService.UserFontsDirectory);
        return new CommandApprovalWindow(Strings.FontInstall_Title, Strings.FontInstall_Text, details, Strings.FontInstall_Install, Strings.FontInstall_DetailsName) { Owner = this }.ShowDialog() == true;
    }

    /// <summary>The author's page, where the font can be installed by hand.</summary>
    private void ManualInstall_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            Core.Launching.ProcessLauncher.Start(new System.Diagnostics.ProcessStartInfo(viewModel.ManualInstallPage.AbsoluteUri) { UseShellExecute = true });
        }
    }

    private SettingsViewModel? ViewModel => DataContext as SettingsViewModel;

    /// <summary>
    /// The custom theme's block on 外觀 (0.16.0 WP3): its 1-unit line is the hover border, and its faint fill half the hover
    /// fill, that the theme rules give a surface of the dialog's own lightness (<see cref="ThemeCatalog.CreateCustom"/>):
    /// on a light dialog a grey line and fill, on a dark one a light line and fill. The theme being edited, or the bar's,
    /// may have a hover border the dialog's background hides (the default custom colour's is 31 % white, gone on a light
    /// dialog), and the block must read as one. High Contrast keeps the system's colours: its text colour for the line, no
    /// fill.
    /// </summary>
    private void PaintCustomThemeBlock()
    {
        if (SystemParameters.HighContrast)
        {
            CustomThemeBlock.SetResourceReference(Border.BorderBrushProperty, SystemColors.WindowTextBrushKey);
            CustomThemeBlock.Background = null;
            return;
        }

        var surface = ThemeCatalog.CreateCustom(DialogTheme.IsDark ? "#000000" : "#FFFFFF");
        CustomThemeBlock.BorderBrush = ThemeManager.ToBrush(surface.HoverBorder);
        var fill = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(surface.Hover);
        fill.A = (byte)(fill.A / 2);
        CustomThemeBlock.Background = new System.Windows.Media.SolidColorBrush(fill);
    }

    /// <summary>
    /// Choosing 自訂 in the theme box shows the custom theme's block at once and scrolls it into view once it is laid out
    /// (0.16.0 WP3); another theme hides it at once. Opening Settings on the custom theme scrolls nothing.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.IsCustomTheme) && ViewModel is { IsCustomTheme: true })
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => CustomThemeBlock.BringIntoView());
        }
    }

    /// <summary>The five pages, in the order of the tabs.</summary>
    internal IReadOnlyList<ScrollViewer> PageList => [.. Pages.Children.OfType<ScrollViewer>()];

    /// <summary>The page of the chosen tab, which scrolls when the screen is too short for it.</summary>
    internal ScrollViewer Body => PageList[Math.Max(0, Tabs.SelectedIndex)];

    /// <summary>Shows the chosen tab's page; the others stay in the layout, hidden, so the page area keeps its height.</summary>
    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, Tabs))
        {
            return;
        }

        var pages = PageList;
        for (var i = 0; i < pages.Count; i++)
        {
            pages[i].Visibility = i == Tabs.SelectedIndex ? Visibility.Visible : Visibility.Hidden;
        }

        if (Tabs.SelectedIndex >= 0 && Tabs.SelectedIndex < pages.Count && ReferenceEquals(pages[Tabs.SelectedIndex], VoicePage))
        {
            ViewModel?.ReadMicrophonesOnce(); // the devices are read only once the Voice tab is shown (0.17.0 WP3)
        }
    }

    /// <summary>The box reads Windows' recording devices again as it opens: one plugged in meanwhile is there (0.17.0 WP3).</summary>
    private void MicrophoneBox_DropDownOpened(object? sender, EventArgs e) => ViewModel?.ReadMicrophones();

    /// <summary>
    /// Ctrl+Tab and Ctrl+Shift+Tab change the tab from anywhere in the window and put the focus on the first control of
    /// the new page. (The arrow keys on the tab strip change it too and leave the focus there, so they can go on.)
    /// </summary>
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || (Keyboard.Modifiers & ModifierKeys.Control) == 0 || (Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            return;
        }

        var count = Tabs.Items.Count;
        var step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? count - 1 : 1;
        Tabs.SelectedIndex = (Math.Max(0, Tabs.SelectedIndex) + step) % count;
        e.Handled = true;
        var page = Body;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
    }

    /// <summary>
    /// The custom colour from the colour picker (0.15.0 WP4): the swatch beside the theme follows the new colour while the
    /// picker is open, and Cancel puts back what the box had.
    /// </summary>
    private void PickBackground_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var before = viewModel.BackgroundColor;
        var chosen = ColourPickerWindow.Pick(this, viewModel.IsColorValid ? before : null, colour => viewModel.BackgroundColor = colour, viewModel.Presets);
        viewModel.BackgroundColor = chosen ?? before;
    }

    /// <summary>The hover colour from the colour picker (0.15.0 WP4b); the theme's preview follows it, and Cancel puts back what the box had.</summary>
    private void PickHover_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var before = viewModel.HoverColorText;
        var chosen = ColourPickerWindow.Pick(this, viewModel.IsHoverColorValid ? before : null, colour => viewModel.HoverColorText = colour, viewModel.Presets);
        viewModel.HoverColorText = chosen ?? before;
    }

    /// <summary>The focus border colour from the colour picker (0.15.0 WP4b), as the hover colour.</summary>
    private void PickFocus_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var before = viewModel.FocusColorText;
        var chosen = ColourPickerWindow.Pick(this, viewModel.IsFocusColorValid ? before : null, colour => viewModel.FocusColorText = colour, viewModel.Presets);
        viewModel.FocusColorText = chosen ?? before;
    }

    /// <summary>
    /// A background picture from a file (0.15.0 WP5): decoded by Windows and written anew into the data folder's
    /// backgrounds; the setting changes at Save.
    /// </summary>
    private void OnPictureTransfer(object? sender, string storedName) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (ViewModel is { Picture: { } picture } viewModel && string.Equals(picture.File, storedName, StringComparison.OrdinalIgnoreCase))
            {
                viewModel.RefreshPicture();
            }
        });

    private void ChoosePicture_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Strings.Settings_ChoosePicture.TrimEnd('…'),
            Filter = $"{Strings.Picture_FileFilter}|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.tif;*.tiff",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var picture = BackgroundPictures.Decode(BackgroundPictures.ReadFile(dialog.FileName));
            var (name, average) = BackgroundPictures.Store(picture, AppPaths.BackgroundsDirectory);
            viewModel.UsePicture(name, average);
        }
        catch (PictureTooLargeException ex)
        {
            // Refused by its length before it is read or decoded (review 41: 50 MB), with the "too large" text.
            Core.Diagnostics.AppLog.Default.Info("Theme", $"Background picture from {dialog.FileName}: {ex.Message}");
            MessageBox.Show(this, string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Picture_TooLarge, ex.LimitMegabytes),
                Strings.Settings_Picture.TrimEnd('：', ':'), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Core.Diagnostics.AppLog.Default.Info("Theme", $"Background picture from {dialog.FileName}: {ex.Message}");
            MessageBox.Show(this, Strings.Picture_FileUnreadable, Strings.Settings_Picture.TrimEnd('：', ':'), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>A background picture from a web address (0.15.0 WP5): fetched when that window's OK is pressed, once.</summary>
    private void PictureFromWeb_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel || PictureAddressWindow.Show(this, App.SharedHttp) is not { } picture)
        {
            return;
        }

        try
        {
            var (name, average) = BackgroundPictures.Store(picture, AppPaths.BackgroundsDirectory);
            viewModel.UsePicture(name, average);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Core.Diagnostics.AppLog.Default.Warning("Theme", $"The background picture could not be stored: {ex.Message}");
            MessageBox.Show(this, ex.Message, Strings.Settings_Picture.TrimEnd('：', ':'), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RemovePicture_Click(object sender, RoutedEventArgs e) => ViewModel?.RemovePicture();

    /// <summary>
    /// 調整位置… (0.15.0 WP6): where the picture lies on the bar, at the bar's real proportions, and how far it is zoomed;
    /// Settings' pending picture changes at that window's OK, the bar at Save.
    /// </summary>
    private void AdjustPicture_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { Picture: { } image } viewModel)
        {
            return;
        }

        if (BackgroundPictures.Load(AppPaths.BackgroundsDirectory, image) is not { } picture)
        {
            MessageBox.Show(this, Strings.Position_Missing, Strings.Position_Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var bar = (Owner as MainWindow)?.PictureAreaSize() ?? new Size(600, 80);
        if (PicturePositionWindow.Adjust(this, picture, bar, image, viewModel.PictureStripLook()) is { } adjusted)
        {
            viewModel.Picture = adjusted;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        // A size typed into the icon size box and not yet read: Enter presses Save without leaving the box (0.15.0 WP8).
        System.Windows.Data.BindingOperations.GetBindingExpression(IconSizeBox, System.Windows.Controls.ComboBox.TextProperty)?.UpdateSource();
        if (ViewModel is { } checking && !checking.TryCheckReceiveFolder())
        {
            Tabs.SelectedIndex = PageList.ToList().IndexOf(SendToPage); // the receive folder cannot be used: the reason is beside it
            return;
        }

        if (ViewModel is { } viewModel && !PlanDataMove(viewModel))
        {
            return; // a folder that cannot be used (said under the choice), or Cancel: the window stays open
        }

        DialogResult = true;
    }

    /// <summary>The receive folder from the folder picker (0.14.0 WP5); checked at Save.</summary>
    private void BrowseReceiveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Strings.Settings_ReceiveFolderPickTitle,
            Multiselect = false,
            InitialDirectory = DialogService.LocalFolderToOpen(Core.Sync.ReceiveFolder.Expand(viewModel.ReceiveFolderText)),
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            viewModel.ReceiveFolderText = dialog.FolderName;
        }
    }

    private void ResetReceiveFolder_Click(object sender, RoutedEventArgs e) => ViewModel?.ResetReceiveFolder();

    private void OpenReceiveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel && Core.Sync.ReceiveFolder.Expand(viewModel.ReceiveFolderText) is { } folder && System.IO.Directory.Exists(folder))
        {
            Core.Launching.ProcessLauncher.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true }).Process?.Dispose();
        }
    }

    /// <summary>The names table over this one, for voice launch's phrases (0.17.0 plan 41 WP6).</summary>
    private void Plugins_Click(object sender, RoutedEventArgs e) => ViewModel?.OpenPlugins?.Invoke();

    private void EditVoicePhrases_Click(object sender, RoutedEventArgs e) => ViewModel?.OpenNames?.Invoke();

    /// <summary>The Sync window over this one; then the tab says how sync is set up now (0.14.0 WP5).</summary>
    private void OpenSync_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { OpenSync: { } open } viewModel && open() is { } now)
        {
            viewModel.RefreshFromSync(now);
        }

        if (ViewModel?.NeighborMap is { } map)
        {
            _ = map.RefreshAsync(); // the place may be new: the map shows it, or the hint again (0.18.0 plan 42 WP2)
        }
    }

    /// <summary>↻ beside Neighbors: reads the cards again; the group waits while it does.</summary>
    private async void RefreshNeighbors_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.NeighborMap is { } map)
        {
            await map.RefreshAsync();
        }
    }

    /// <summary>
    /// The line from this PC's card joins the trunk at the card's middle, wherever layout put the card (the list's middle,
    /// or the top once the map scrolls). Setting the same value again draws nothing, so this is cheap on every layout pass.
    /// </summary>
    private void JoinNeighborLines()
    {
        if (!ThisPcCard.IsVisible || !NeighborLines.IsVisible)
        {
            return;
        }

        var join = ThisPcCard.TranslatePoint(new Point(0, ThisPcCard.ActualHeight / 2), NeighborLines).Y;
        if (Math.Abs(NeighborLines.JoinY - join) > 0.01)
        {
            NeighborLines.JoinY = join;
        }
    }

    /// <summary>
    /// The row menu (right-click, Shift+F10, the Menu key) only on a row; Add greyed, with why, when the PC has its icon
    /// already; Copy address only when it has one.
    /// </summary>
    private void NeighborMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (ViewModel?.NeighborMap?.SelectedRow is not { } row)
        {
            e.Handled = true;
            return;
        }

        CopyNeighborAddressItem.IsEnabled = row.FirstAddress is not null;
        var map = ViewModel!.NeighborMap!;
        AddNeighborIconItem.IsEnabled = map.CanAddIcon(row);
        AddNeighborIconItem.ToolTip = !AddNeighborIconItem.IsEnabled && map.HasIcon?.Invoke(row.Id) == true ? Strings.Neighbors_AlreadyOnBar : null;
        CheckNeighborItem.IsEnabled = map.CanCheck; // the row's PC alone (0.19.0 plan 47 W3)
        CheckNeighborItem.ToolTip = map.DirectIsOn ? null : Strings.Neighbors_DirectOffHint;
        RetryNeighborItem.IsEnabled = map.CanRetry;
        RetryNeighborItem.ToolTip = map.DirectIsOn ? null : Strings.Neighbors_DirectOffHint;
        NeighborLogItem.IsEnabled = map.CanOpenLog;
    }

    /// <summary>檢查連線 under the map: the selected PC, or every PC listed; then the connection log on its lines (plan 47 W3.2).</summary>
    private async void CheckConnection_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.NeighborMap is { } map)
        {
            await map.CheckAsync();
        }
    }

    /// <summary>立即重試 under the map: the selected PC, or every PC listed (plan 47 W3.1).</summary>
    private void RetryNow_Click(object sender, RoutedEventArgs e) => ViewModel?.NeighborMap?.RetryNow();

    /// <summary>連線記錄… under the map: every PC's lines (plan 47 W2.1).</summary>
    private void ConnectionLog_Click(object sender, RoutedEventArgs e) => ViewModel?.NeighborMap?.OpenConnectionLog();

    private async void CheckNeighbor_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.NeighborMap is { SelectedRow: { } row } map)
        {
            await map.CheckAsync(row);
        }
    }

    private void RetryNeighbor_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.NeighborMap is { SelectedRow: { } row } map)
        {
            map.RetryNow(row);
        }
    }

    /// <summary>連線記錄… in a row's menu: that PC's lines (W2.1).</summary>
    private void NeighborLog_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.NeighborMap is { SelectedRow: { } row } map)
        {
            map.OpenConnectionLog(row);
        }
    }

    /// <summary>The offline word's tooltip as it is when it opens: the next try moves on while the dialog is open (W2.3).</summary>
    private void NeighborState_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NeighborRow row } element)
        {
            if (row.StateToolTip is { } text)
            {
                element.ToolTip = text;
            }
            else
            {
                e.Handled = true; // online now, or the connection went off
            }
        }
    }

    /// <summary><em>Add to the bar as a Computer icon</em> (0.18.0 plan 42 WP3): on the bar at once, as the names table's Save is.</summary>
    private void AddNeighborIcon_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.NeighborMap is { SelectedRow: { } row } map)
        {
            map.AddIconFor(row);
        }
    }

    private void CopyNeighborAddress_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.NeighborMap?.SelectedRow is { FirstAddress: { } address })
        {
            try
            {
                Clipboard.SetText(address);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                // another program holds the clipboard: nothing is copied, as anywhere else in the program
            }
        }
    }

    /// <summary>
    /// <em>Remove from Neighbors</em>: asked first (Cancel is the default), then the PC's card is deleted from the sync
    /// place at once, as the names table's Save acts at once; Settings' Save and Cancel do not undo it. Its Computer icon
    /// stays (WP3).
    /// </summary>
    private async void ForgetNeighbor_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel?.NeighborMap is not { SelectedRow: { } row } map)
        {
            return;
        }

        var answer = ChoiceWindow.Ask(
            this,
            Strings.Neighbors_Title,
            string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Neighbors_ForgetQuestion, row.Name),
            [Strings.Common_Remove, Strings.Common_Cancel],
            defaultButton: 1,
            cancelButton: 1);
        if (answer == 0)
        {
            await map.RemoveAsync(row);
        }
    }

    /// <summary>
    /// A new place for the data (0.13.0 WP1): checked (it can be made and written), then, when there is a bar to copy and
    /// the folder is another, the one question: copy the data there (Copy), only change the place (Don't copy, the
    /// default), or Cancel, which changes nothing and leaves the dialog open. The bar carries it out after the dialog.
    /// </summary>
    private bool PlanDataMove(SettingsViewModel viewModel)
    {
        if (!viewModel.TryPlanDataMove(Core.Storage.DataLocation.CanUse, out var move))
        {
            Tabs.SelectedIndex = PageList.ToList().IndexOf(PortablePage); // where the reason is said
            return false;
        }

        if (move is null || !viewModel.OffersCopy(move))
        {
            viewModel.PlannedMove = move;
            return true;
        }

        var answer = ChoiceWindow.Ask(
            this,
            Strings.Data_Title,
            string.Format(Strings.Data_CopyQuestion, viewModel.DataNow, move.Folder),
            [Strings.Data_Copy, Strings.Data_DontCopy, Strings.Common_Cancel],
            defaultButton: 1,
            cancelButton: 2);
        if (answer == 2)
        {
            return false;
        }

        viewModel.PlannedMove = move with { Copy = answer == 0 };
        return true;
    }

    /// <summary>A folder for the data; one under the program's folder is written as it is from there (<c>.</c>, <c>data</c>).</summary>
    private void BrowseData_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Strings.Settings_DataPickTitle,
            Multiselect = false,
            InitialDirectory = DialogService.LocalFolderToOpen(viewModel.DataFolderFull),
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            viewModel.DataFolder = Core.Storage.DataLocation.AsTyped(dialog.FolderName, viewModel.ProgramDirectory);
        }
    }

    /// <summary>The data folder in use now, in File Explorer.</summary>
    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { DataNow.Length: > 0 } viewModel)
        {
            Core.Launching.ProcessLauncher.Start(new System.Diagnostics.ProcessStartInfo(viewModel.DataNow) { UseShellExecute = true }).Process?.Dispose();
        }
    }

    /// <summary>
    /// This PC's bar into the portable copy (0.13.0 WP1), asked as at the start; Import closes the dialog (nothing else of it
    /// is kept: the bar is replaced) and the bar restarts to bring it in.
    /// </summary>
    private void ImportThisPc_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var answer = ChoiceWindow.Ask(
            this,
            Strings.Data_Title,
            string.Format(Strings.Data_ImportQuestion, viewModel.ThisPcDirectory),
            [Strings.Data_Import, Strings.Common_Cancel],
            defaultButton: 1,
            cancelButton: 1);
        if (answer == 0)
        {
            viewModel.ImportThisPcRequested = true;
            DialogResult = true;
        }
    }

    private void ClearHotkey_Click(object sender, RoutedEventArgs e) => SetHotkey(HotkeyBox, string.Empty);

    private void ClearPointerHotkey_Click(object sender, RoutedEventArgs e) => SetHotkey(PointerHotkeyBox, string.Empty);

    private void ClearHoldHotkey_Click(object sender, RoutedEventArgs e) => SetHotkey(HoldHotkeyBox, string.Empty);

    private void ClearVoiceHotkey_Click(object sender, RoutedEventArgs e) => SetHotkey(VoiceHotkeyBox, string.Empty);

    // ----- the window's place at the pointer (0.16.0 WP2) ------------------------------------------------------------

    /// <summary>A click on the picture puts the point there (snapped to a dot near it) and holds the mouse for a drag.</summary>
    private void PointerAnchor_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        PointerAnchorPicture.Focus();
        PointerAnchorPicture.CaptureMouse();
        var at = e.GetPosition(PointerAnchorCanvas);
        viewModel.MoveAnchorTo(at.X, at.Y);
        e.Handled = true;
    }

    private void PointerAnchor_MouseMove(object sender, MouseEventArgs e)
    {
        if (PointerAnchorPicture.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed && ViewModel is { } viewModel)
        {
            var at = e.GetPosition(PointerAnchorCanvas);
            viewModel.MoveAnchorTo(at.X, at.Y);
        }
    }

    private void PointerAnchor_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => PointerAnchorPicture.ReleaseMouseCapture();

    /// <summary>The arrows move the point by 1 %, with Ctrl from dot to dot; Home puts it in the window's centre.</summary>
    private void PointerAnchor_KeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var dotToDot = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Left:
                viewModel.NudgeAnchor(-1, 0, dotToDot);
                break;
            case Key.Right:
                viewModel.NudgeAnchor(1, 0, dotToDot);
                break;
            case Key.Up:
                viewModel.NudgeAnchor(0, -1, dotToDot);
                break;
            case Key.Down:
                viewModel.NudgeAnchor(0, 1, dotToDot);
                break;
            case Key.Home:
                viewModel.CentreAnchor();
                break;
            default:
                return;
        }

        e.Handled = true; // the page does not scroll, and the focus stays on the picture
    }

    private void ResetPointerAnchor_Click(object sender, RoutedEventArgs e) => ViewModel?.ResetPointerAnchor();

    /// <summary>Stores a captured combination in the hotkey that <paramref name="box"/> shows, and hides that box's warning.</summary>
    private void SetHotkey(TextBox box, string text)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        if (viewModel.WindowKeyUsing(text) is { } action)
        {
            var warning = WarningOf(box);
            warning.Text = string.Format(Strings.Settings_HotkeyUsedInBar, text, action);
            warning.Visibility = Visibility.Visible;
            return; // RegisterHotKey would take it from the bar's window everywhere
        }

        if (ReferenceEquals(box, VoiceHotkeyBox))
        {
            viewModel.VoiceHotkey = text;
        }
        else if (ReferenceEquals(box, PointerHotkeyBox))
        {
            viewModel.ShowAtPointerHotkey = text;
        }
        else if (ReferenceEquals(box, HoldHotkeyBox))
        {
            viewModel.HoldAtPointerHotkey = text;
        }
        else
        {
            viewModel.ToggleHotkey = text;
        }

        WarningOf(box).Visibility = Visibility.Collapsed;
    }

    private TextBlock WarningOf(TextBox box) =>
        ReferenceEquals(box, VoiceHotkeyBox) ? VoiceHotkeyWarning
        : ReferenceEquals(box, PointerHotkeyBox) ? PointerHotkeyHint
        : ReferenceEquals(box, HoldHotkeyBox) ? HoldHotkeyHint
        : HotkeyHint;

    /// <summary>
    /// Captures a key of the bar's window in its box: Backspace turns it off, Tab and Escape keep their usual work, and a
    /// combination the window cannot use, or another key already has, is said under the list instead.
    /// </summary>
    private void WindowKeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: WindowKeyRow row } || ViewModel is not { } viewModel)
        {
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab or Key.Escape || HotkeyGesture.IsModifierKey(key))
        {
            e.Handled = key is not (Key.Tab or Key.Escape);
            return; // keyboard navigation and Cancel keep working; wait for the non-modifier key
        }

        e.Handled = true;
        string? refusal;
        if (key == Key.Back)
        {
            refusal = viewModel.SetWindowKey(row, string.Empty);
        }
        else
        {
            var gesture = new HotkeyGesture(HotkeyGesture.HeldModifiers(), key);
            refusal = gesture.IsAllowedInWindow ? viewModel.SetWindowKey(row, gesture.ToString()) : Strings.Settings_WindowKeyNotAllowed;
        }

        WindowKeyWarning.Text = refusal ?? string.Empty;
        WindowKeyWarning.Visibility = refusal is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void WindowKeyDefault_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WindowKeyRow row } && ViewModel is { } viewModel)
        {
            var refusal = viewModel.SetWindowKey(row, row.DefaultText);
            WindowKeyWarning.Text = refusal ?? string.Empty;
            WindowKeyWarning.Visibility = refusal is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>Captures the pressed combination instead of typing into the box (either hotkey box).</summary>
    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box)
        {
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab)
        {
            return; // keep keyboard navigation working
        }

        e.Handled = true;
        if (HotkeyGesture.IsModifierKey(key))
        {
            return; // wait for the non-modifier key
        }

        if (key == Key.Escape || key == Key.Back || key == Key.Delete)
        {
            SetHotkey(box, string.Empty);
            return;
        }

        var gesture = new HotkeyGesture(HotkeyGesture.HeldModifiers(), key);
        if (!gesture.HasUsableModifier)
        {
            var warning = WarningOf(box);
            warning.Text = Strings.Settings_HotkeyNeedsModifier;
            warning.Visibility = Visibility.Visible;
            return;
        }

        SetHotkey(box, gesture.ToString());
    }
}
