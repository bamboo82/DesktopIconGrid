using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// The Settings and Sync dialogs on a screen too short for them (the screen pass: Settings was 1,089 px tall in
/// Chinese, with Save below the edge of a 1080p screen) and with labels too long for a line.
/// </summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class DialogFitTests(WpfThread wpf)
{
    private static IEnumerable<T> LogicalDescendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match)
            {
                yield return match;
            }

            foreach (var deeper in LogicalDescendants<T>(child))
            {
                yield return deeper;
            }
        }
    }

    /// <summary>Shows <paramref name="window"/> on a "screen" <paramref name="height"/> units tall and checks that its buttons are in sight and its body scrolls.</summary>
    /// <summary>Whether neither the element nor anything around it is collapsed or hidden.</summary>
    private static bool IsShown(FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null; node = LogicalTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }
        }

        return true;
    }

    private static void FitsAShortScreen(Window window, ScrollViewer body, double height, params string[] buttons)
    {
        try
        {
            window.Show();
            Assert.True(window.MaxHeight <= SystemParameters.WorkArea.Height, $"taller than the work area: {window.MaxHeight}");
            window.MaxHeight = height;
            window.UpdateLayout();

            Assert.True(window.ActualHeight <= height + 0.5, $"{window.ActualHeight} units tall");
            // The bottom of the content in the window's units, where the buttons are measured: a dialog scaled for the text
            // size (0.13.0 WP4) has its content's ActualHeight before the scale. At 100 % it is that height.
            var root = (FrameworkElement)window.Content;
            var client = root.TranslatePoint(new Point(0, root.ActualHeight), window).Y;
            foreach (var label in buttons)
            {
                // The one in sight: Settings also has a Cancel for a font download, collapsed until one runs (0.12.0 WP5).
                var button = LogicalDescendants<Button>(window).Single(b => Equals(b.Content, label) && IsShown(b));
                var bottom = button.TranslatePoint(new Point(0, button.ActualHeight), window).Y;
                Assert.True(button.IsVisible && bottom <= client + 0.5, $"{label} ends at {bottom}, below the window's {client}");
            }

            Assert.True(body.ExtentHeight > body.ViewportHeight, $"nothing to scroll: {body.ExtentHeight} in {body.ViewportHeight}");
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Review 87 C7: the question at a start that was not clean can be long; its buttons stay in sight.</summary>
    [Fact]
    public void A_long_question_scrolls_with_its_buttons_in_sight()
    {
        wpf.Invoke(() =>
        {
            var window = new ChoiceWindow("Is this bar the right one?", string.Join('\n', Enumerable.Repeat(@"C:\Users\somebody\AppData\Local\DesktopIconGrid\layout.json.corrupt-20270102-030405", 60)), ["Yes", "No"], defaultButton: 1, cancelButton: 1);
            try
            {
                window.MaxHeight = 400;
                window.Show();
                window.MaxHeight = 400; // shorter than this screen
                window.UpdateLayout();
                Assert.True(window.Body.ExtentHeight > window.Body.ViewportHeight);
                var root = (FrameworkElement)window.Content;
                foreach (Button button in window.Buttons.Children)
                {
                    Assert.True(button.TranslatePoint(new Point(0, button.ActualHeight), root).Y <= root.ActualHeight + 0.5);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Settings_scroll_on_a_short_screen_with_Save_and_Cancel_in_sight()
    {
        wpf.Invoke(() =>
        {
            var window = new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings()) };
            window.Tabs.SelectedIndex = 2; // Keys, a page taller than this screen
            FitsAShortScreen(window, window.Body, 400, Strings.Common_Save, Strings.Common_Cancel);
        });
    }

    /// <summary>
    /// Review 27 B1: the voice rows had Grid.Row 14 and 15 in a grid of 14 rows, so WPF drew them on row 13, over the
    /// window keys. Every grid on every tab: each child inside the grid's rows and columns, and no two children on one cell.
    /// </summary>
    [Fact]
    public void Every_tab_of_Settings_gives_each_control_a_cell_of_its_own()
    {
        wpf.Invoke(() =>
        {
            var window = new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings()) };
            try
            {
                Assert.Equal(7, window.Tabs.Items.Count);
                Assert.Equal(7, window.PageList.Count);
                foreach (var page in window.PageList)
                {
                    var grids = (page.Content is Grid root ? [root] : Array.Empty<Grid>()).Concat(LogicalDescendants<Grid>(page)).Distinct().ToList();
                    Assert.NotEmpty(grids);
                    foreach (var grid in grids)
                    {
                        EachChildHasItsOwnCell(grid, (string)page.GetValue(System.Windows.Automation.AutomationProperties.NameProperty));
                    }
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void EachChildHasItsOwnCell(Grid grid, string tab)
    {
        var rows = Math.Max(1, grid.RowDefinitions.Count);
        var columns = Math.Max(1, grid.ColumnDefinitions.Count);
        var taken = new Dictionary<(int Row, int Column), UIElement>();
        foreach (UIElement child in grid.Children)
        {
            var row = Grid.GetRow(child);
            var column = Grid.GetColumn(child);
            Assert.True(row < rows, $"{tab}: {Describe(child)} is in row {row} of a grid with {rows}");
            Assert.True(column < columns, $"{tab}: {Describe(child)} is in column {column} of a grid with {columns}");
            for (var r = row; r < Math.Min(rows, row + Grid.GetRowSpan(child)); r++)
            {
                for (var c = column; c < Math.Min(columns, column + Grid.GetColumnSpan(child)); c++)
                {
                    Assert.True(taken.TryAdd((r, c), child), $"{tab}: {Describe(child)} and {Describe(taken.GetValueOrDefault((r, c))!)} share row {r}, column {c}");
                }
            }
        }
    }

    private static string Describe(UIElement element) => element switch
    {
        TextBlock text => $"\"{text.Text}\"",
        FrameworkElement { Name.Length: > 0 } named => named.Name,
        _ => element.GetType().Name,
    };

    [Theory]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_custom_themes_rows_are_one_block_under_the_theme_with_their_labels_in_its_label_column(string language, double scale)
    {
        // Review 41 U1 (the labels sat indented inside the value column), inside the block since 0.16.0 WP3: the block right
        // under 主題 across both columns; its six labels in the block's label column, which is as wide as the tab's (one shared
        // size group), each at one place, 13 units in from the tab's labels (the block's line and padding); the controls in its
        // value column, starting on one line; and the page fits.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var window = new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings { Theme = ThemeCatalog.CustomId }) };
            try
            {
                window.Show();
                Settle(window);
                var themeLabel = LogicalDescendants<TextBlock>(window).First(t => t.Text == Strings.Settings_Theme);
                var grid = Assert.IsType<Grid>(themeLabel.Parent);
                var what = $"{language} at {scale:P0}";
                Assert.Same(grid, window.CustomThemeBlock.Parent);
                Assert.Equal(Grid.GetRow(themeLabel) + 1, Grid.GetRow(window.CustomThemeBlock));
                Assert.Equal((0, 2), (Grid.GetColumn(window.CustomThemeBlock), Grid.GetColumnSpan(window.CustomThemeBlock)));
                Assert.True(window.CustomThemeBlock.IsVisible && window.CustomThemeTitle.IsVisible, $"{what}: the block is not shown");

                var inner = window.CustomThemeGrid;
                Assert.Equal(grid.ColumnDefinitions[0].ActualWidth, inner.ColumnDefinitions[0].ActualWidth, 1);
                var left = themeLabel.TranslatePoint(default, grid).X + window.CustomThemeBlock.BorderThickness.Left + window.CustomThemeBlock.Padding.Left;
                Assert.Equal(13, left - themeLabel.TranslatePoint(default, grid).X, 1);
                foreach (var label in new FrameworkElement[] { window.BackgroundColourLabel, window.HoverColourLabel, window.HoverStrengthLabel, window.FocusColourLabel, window.PictureLabel, window.PictureStrengthLabel })
                {
                    Assert.Same(inner, label.Parent); // a row of the block's own grid
                    Assert.Equal(0, Grid.GetColumn(label));
                    Assert.Equal(left, label.TranslatePoint(default, grid).X, 1);
                    Assert.True(label.IsVisible, $"{what}: {label.Name} is not shown");
                }

                var values = inner.Children.OfType<FrameworkElement>().Where(child => Grid.GetColumn(child) == 1).ToList();
                Assert.Equal(6, values.Count);
                var start = values[0].TranslatePoint(default, grid).X;
                Assert.All(values, value => Assert.Equal(start, value.TranslatePoint(default, grid).X, 1));
                FitsAcross(window.AppearancePage, what);

                // 自動 on the line of its box and button where they fit together, under them where they do not.
                foreach (var (box, automatic) in new[] { (window.HoverColourBox, window.HoverAutomaticBox), (window.FocusColourBox, window.FocusAutomaticBox) })
                {
                    var row = Assert.IsType<WrapPanel>(automatic.Parent);
                    var needed = row.Children.OfType<FrameworkElement>().Where(child => child.Visibility == Visibility.Visible).Sum(child => child.DesiredSize.Width);
                    var boxMiddle = box.TranslatePoint(new Point(0, box.ActualHeight / 2), grid).Y;
                    var automaticMiddle = automatic.TranslatePoint(new Point(0, automatic.ActualHeight / 2), grid).Y;
                    var fits = needed <= row.ActualWidth + 0.5;
                    Assert.True(fits == Math.Abs(boxMiddle - automaticMiddle) < 4,
                        $"{what}: {automatic.Name} at {automaticMiddle}, its box at {boxMiddle}; the row needs {needed} of {row.ActualWidth}");
                    if (scale == 1.0 && language != "en-US")
                    {
                        Assert.True(fits, $"{what}: the row needs {needed} of {row.ActualWidth}"); // the Chinese rows fit at 100 %
                    }
                }
            }
            finally
            {
                window.Close();
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    /// <summary>Every named control of the custom theme's six rows, and the block they are in (0.16.0 WP3).</summary>
    private static FrameworkElement[] CustomThemeRows(SettingsWindow window) =>
    [
        window.CustomThemeBlock, window.CustomThemeTitle,
        window.BackgroundColourLabel, window.BackgroundColourBox, window.PickBackgroundButton,
        window.HoverColourLabel, window.HoverColourBox, window.PickHoverButton, window.HoverAutomaticBox, window.HoverStrengthLabel,
        window.FocusColourLabel, window.FocusColourBox, window.PickFocusButton, window.FocusAutomaticBox,
        window.PictureLabel, window.PictureThumbnailBox, window.ChoosePictureButton, window.PictureFromWebButton, window.AdjustPictureButton,
        window.RemovePictureButton, window.PictureStrengthLabel,
    ];

    [Fact]
    public void A_built_in_theme_has_no_custom_theme_rows_and_choosing_Custom_shows_them_as_their_own_rules_enable_them()
    {
        // 0.16.0 WP3, the owner's request: the six rows are not there unless 主題 is 自訂 (before, they were greyed), so the tab is
        // shorter; with 自訂 they are, each enabled as its own rules say (自動, no picture), none greyed by the theme.
        wpf.Invoke(() =>
        {
            var viewModel = new SettingsViewModel(new LauncherSettings());
            var window = new SettingsWindow { DataContext = viewModel };
            try
            {
                window.Show();
                Settle(window);
                Assert.False(viewModel.IsCustomTheme);
                Assert.All(CustomThemeRows(window), element => Assert.False(element.IsVisible, $"{element.Name} is shown with a built-in theme"));
                Assert.Equal(Visibility.Collapsed, window.CustomThemeBlock.Visibility);
                var shorter = window.AppearancePage.ExtentHeight;

                viewModel.SelectedTheme = viewModel.Themes.Single(theme => theme.IsCustom);
                Settle(window);
                Assert.All(CustomThemeRows(window), element => Assert.True(element.IsVisible, $"{element.Name} is not shown with 自訂"));
                Assert.True(window.AppearancePage.ExtentHeight > shorter + 100, $"{window.AppearancePage.ExtentHeight} against {shorter}");
                Assert.True(window.CustomThemeBlock.IsEnabled && window.BackgroundColourBox.IsEnabled && window.PickBackgroundButton.IsEnabled);
                Assert.True(window.HoverAutomaticBox.IsEnabled && window.FocusAutomaticBox.IsEnabled && window.ChoosePictureButton.IsEnabled);
                Assert.True(viewModel.HoverAutomatic && viewModel.FocusAutomatic && !viewModel.HasPicture);
                Assert.False(window.HoverColourBox.IsEnabled || window.PickHoverButton.IsEnabled || window.FocusColourBox.IsEnabled);
                Assert.False(window.AdjustPictureButton.IsEnabled || window.RemovePictureButton.IsEnabled);

                viewModel.HoverAutomatic = false;
                viewModel.FocusAutomatic = false;
                Settle(window);
                Assert.True(window.HoverColourBox.IsEnabled && window.PickHoverButton.IsEnabled && window.FocusColourBox.IsEnabled && window.PickFocusButton.IsEnabled);

                viewModel.SelectedTheme = viewModel.Themes[0]; // back to a built-in theme: gone at once
                Settle(window);
                Assert.All(CustomThemeRows(window), element => Assert.False(element.IsVisible, $"{element.Name} is still shown"));
                Assert.Equal(shorter, window.AppearancePage.ExtentHeight, 1);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Leaving_the_custom_theme_and_coming_back_keeps_every_value_and_Save_with_another_theme_keeps_them_too()
    {
        // 0.16.0 WP3: as before, hiding the block forgets nothing.
        var picture = new BackgroundImage { File = new string('b', 32) + ".png", Strength = 70, Zoom = 150, FocusX = 0.25, FocusY = 0.75 };
        var viewModel = new SettingsViewModel(new LauncherSettings
        {
            Theme = ThemeCatalog.CustomId,
            BackgroundColor = "#336699",
            HoverColor = "#FF8800",
            HoverStrength = 40,
            FocusColor = "#00CC66",
            BackgroundImage = picture,
        });
        var builtIn = viewModel.Themes[0];
        Assert.False(builtIn.IsCustom);

        viewModel.SelectedTheme = builtIn;
        var saved = viewModel.ToSettings();
        Assert.Equal(builtIn.Id, saved.Theme);
        Assert.Equal(("#336699", "#FF8800", (int?)40, "#00CC66"), (saved.BackgroundColor, saved.HoverColor, saved.HoverStrength, saved.FocusColor));
        Assert.Equal(picture, saved.BackgroundImage); // so the picture's file is not pruned either

        viewModel.SelectedTheme = viewModel.Themes.Single(theme => theme.IsCustom);
        Assert.Equal("#336699", viewModel.BackgroundColor);
        Assert.Equal((false, "#FF8800", 40), (viewModel.HoverAutomatic, viewModel.HoverColorText, viewModel.HoverStrength));
        Assert.Equal((false, "#00CC66"), (viewModel.FocusAutomatic, viewModel.FocusColorText));
        Assert.Equal(picture, viewModel.Picture);
        Assert.Equal(picture, viewModel.ToSettings().BackgroundImage);
    }

    [Fact]
    public void Settings_show_one_page_at_a_time_in_the_height_of_the_tallest()
    {
        wpf.Invoke(() =>
        {
            var window = new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings()) };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.Equal(0, window.Tabs.SelectedIndex); // opens on Appearance
                var height = window.ActualHeight;

                window.Tabs.SelectedIndex = 4; // General, the shortest page
                window.UpdateLayout();
                Assert.Equal([false, false, false, false, true, false, false], window.PageList.Select(page => page.IsVisible));
                Assert.Equal(height, window.ActualHeight, 1); // the page area keeps the tallest page's height

                window.Tabs.SelectedIndex = 0;
                window.UpdateLayout();
                Assert.Same(window.PageList[0], window.Body);
                Assert.True(window.PageList[0].IsVisible);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("en-US", 0.9)]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hant", 0.9)]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("zh-Hans", 0.9)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_Send_to_PC_and_Portable_tabs_fit_and_the_seven_tabs_stay_in_one_row(string language, double scale)
    {
        // 0.14.0 WP4: the data location on a tab of its own, moved there from General unchanged, the last; WP5: Send to PC
        // before it, with a long Downloads folder and sync not set up (its hint shown).
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var viewModel = new SettingsViewModel(new LauncherSettings());
            viewModel.UseThisPc(new ThisPcSettings("BAMBOO-PC", true, null, @"C:\Users\somebody.with.a.long.name\Downloads", @"C:\Users\somebody\AppData\Local\DesktopIconGrid", null, SyncSetup.None));
            var window = new SettingsWindow { DataContext = viewModel };
            try
            {
                window.Show();
                var pages = window.PageList.ToList();
                var what = $"{language} at {scale:P0}";
                Assert.Equal([pages.Count - 2, pages.Count - 1], new[] { pages.IndexOf(window.SendToPage), pages.IndexOf(window.PortablePage) });
                Assert.True(window.PortablePage.IsAncestorOf(window.DataLocationBlock), "the data location is not on the Portable tab");
                Assert.False(window.GeneralPage.IsAncestorOf(window.DataLocationBlock));
                Assert.True(window.SendToPage.IsAncestorOf(window.ReceiveFolderBlock));

                window.Tabs.SelectedIndex = pages.IndexOf(window.SendToPage);
                Settle(window);
                TabsInOneRow(window, what);
                FitsAcross(window.SendToPage, what);

                window.Tabs.SelectedIndex = pages.IndexOf(window.PortablePage);
                Settle(window);
                FitsAcross(window.PortablePage, what);
            }
            finally
            {
                window.Close();
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    [Theory]
    [InlineData("en-US", 0.9)]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hant", 0.9)]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("zh-Hans", 0.9)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_Appearance_tab_with_the_bar_text_and_the_dialog_text_fits(string language, double scale)
    {
        // 0.14.0 WP2: the Chinese row, then two headed groups, each with a font, a size and a sample; both fonts named by a
        // family this PC lacks, so each list shows it as such.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var viewModel = new SettingsViewModel(new LauncherSettings { UiFont = "Gone Sans", TextScale = 150, DialogFont = "Gone Serif", DialogTextScale = 100 });
            var window = new SettingsWindow { DataContext = viewModel };
            try
            {
                window.Show();
                Settle(window);
                var what = $"{language} at {scale:P0}";
                Assert.Equal(0, window.Tabs.SelectedIndex);
                FitsAcross(window.AppearancePage, what);
                var order = new FrameworkElement[]
                {
                    window.ChineseFontLabel, window.BarTextHeading, window.UiFontList, window.TextSizeList, window.TextSample,
                    window.DialogTextHeading, window.DialogFontList, window.DialogTextSizeList, window.DialogTextSample,
                };
                var tops = order.Select(element => element.TranslatePoint(default, window.AppearancePage).Y).ToList();
                Assert.Equal(tops.Order(), tops);
                Assert.Contains("Gone Serif", viewModel.SelectedDialogFont.Name, StringComparison.Ordinal);
                Assert.NotEqual("Gone Serif", viewModel.SelectedDialogFont.Name); // said to be missing
                Assert.Equal(1.5 / scale, ((System.Windows.Media.ScaleTransform)window.TextSample.LayoutTransform).ScaleX, 3);
                Assert.Equal(1.0 / scale, ((System.Windows.Media.ScaleTransform)window.DialogTextSample.LayoutTransform).ScaleX, 3);
            }
            finally
            {
                window.Close();
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    [Fact]
    public void Settings_takes_the_dialogs_size_not_the_bars_and_each_sample_shows_its_own()
    {
        // 0.14.0 WP2: the bar at 150 % with the dialogs at 100 %, and the reverse, as App configures them.
        wpf.Invoke(() =>
        {
            foreach (var (bar, dialogs) in new (int?, int?)[] { (150, 100), (null, 150) })
            {
                var settings = new LauncherSettings { TextScale = bar, DialogTextScale = dialogs };
                Services.UiFonts.Configure(null, null, null, settings.DialogTextFactor);
                var window = new SettingsWindow { DataContext = new SettingsViewModel(settings) };
                try
                {
                    window.Show();
                    Settle(window);
                    var what = $"the bar at {bar ?? 100} %, the dialogs at {dialogs} %";
                    var scale = ((FrameworkElement)window.Content).LayoutTransform.Value.M11;
                    Assert.Equal(settings.DialogTextFactor, scale, 3);
                    Assert.Equal(settings.TextFactor, scale * ((System.Windows.Media.ScaleTransform)window.TextSample.LayoutTransform).ScaleX, 3);
                    Assert.Equal(settings.DialogTextFactor, scale * ((System.Windows.Media.ScaleTransform)window.DialogTextSample.LayoutTransform).ScaleX, 3);
                    FitsAcross(window.AppearancePage, what);
                }
                finally
                {
                    window.Close();
                    Services.UiFonts.Configure(null);
                }
            }
        });
    }

    [Theory]
    [InlineData("en-US", 0.9)]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hant", 0.9)]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("zh-Hans", 0.9)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_Keys_tab_with_the_windows_place_at_the_pointer_fits(string language, double scale)
    {
        // 0.16.0 WP2: the row under 按住時在指標處顯示, its label in the tab's label column: the picture, the two boxes, Reset,
        // the default's line and the hint; then a box gone wrong (its red line) and a point chosen (no default line).
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var viewModel = new SettingsViewModel(new LauncherSettings()); // no pointer key set: the row is enabled all the same
            var window = new SettingsWindow { DataContext = viewModel };
            try
            {
                window.Show();
                window.Tabs.SelectedIndex = window.PageList.ToList().IndexOf(window.KeysPage);
                Settle(window);
                var what = $"{language} at {scale:P0}";
                FitsAcross(window.KeysPage, what);

                var holdLabel = LogicalDescendants<TextBlock>(window.KeysPage).First(t => t.Text == Strings.Settings_HoldHotkey);
                var grid = Assert.IsType<Grid>(holdLabel.Parent);
                Assert.Same(grid, window.PointerAnchorLabel.Parent);
                Assert.Equal(Grid.GetRow(holdLabel) + 1, Grid.GetRow(window.PointerAnchorLabel)); // directly under it
                Assert.Equal(0, Grid.GetColumn(window.PointerAnchorLabel));
                Assert.Equal(holdLabel.TranslatePoint(default, grid).X, window.PointerAnchorLabel.TranslatePoint(default, grid).X, 1);
                Assert.True(window.PointerAnchorPicture.IsVisible && window.PointerAnchorPicture.IsEnabled, $"{what}: the picture is not there to use");
                Assert.True(window.PointerAnchorPicture.Focusable);
                Assert.True(window.PointerAnchorStatusLine.IsVisible, $"{what}: no line for the default");
                Assert.False(window.ResetPointerAnchorButton.IsEnabled);
                Assert.False(window.PointerAnchorInvalidLine.IsVisible);

                viewModel.PointerAnchorXText = "abc";
                Settle(window);
                Assert.True(window.PointerAnchorInvalidLine.IsVisible);
                FitsAcross(window.KeysPage, what + ", a box wrong");

                viewModel.PointerAnchor = new PointerAnchor(0, 100);
                Settle(window);
                Assert.False(window.PointerAnchorInvalidLine.IsVisible);
                Assert.False(window.PointerAnchorStatusLine.IsVisible);
                Assert.True(window.ResetPointerAnchorButton.IsEnabled);
                FitsAcross(window.KeysPage, what + ", a point chosen");
            }
            finally
            {
                window.Close();
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    [Theory]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_Window_tab_with_the_taskbar_choice_fits(string language, double scale)
    {
        // 0.17.0 WP1: 不在工作列與 Alt+Tab 中顯示工具列 right under 永遠在最上層, its hint under it indented as the start-up hint is.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var viewModel = new SettingsViewModel(new LauncherSettings());
            var window = new SettingsWindow { DataContext = viewModel };
            try
            {
                window.Show();
                window.Tabs.SelectedIndex = window.PageList.ToList().IndexOf(window.WindowPage);
                Settle(window);
                var what = $"{language} at {scale:P0}";
                FitsAcross(window.WindowPage, what);

                var box = window.HideFromTaskbarBox;
                var hint = window.HideFromTaskbarHint;
                var panel = Assert.IsType<StackPanel>(box.Parent);
                var onTop = panel.Children.OfType<CheckBox>().First();
                Assert.Equal(Strings.Menu_AlwaysOnTop, onTop.Content);
                Assert.Equal(panel.Children.IndexOf(onTop) + 1, panel.Children.IndexOf(box)); // right under 永遠在最上層
                Assert.Equal(panel.Children.IndexOf(box) + 1, panel.Children.IndexOf(hint));
                Assert.Equal(Strings.Settings_HideFromTaskbar, box.Content);
                Assert.Equal(Strings.Settings_HideFromTaskbarHint, hint.Text);
                Assert.True(box.IsVisible && hint.IsVisible, $"{what}: the choice or its hint is not shown");
                Assert.Equal(22, hint.TranslatePoint(default, panel).X - box.TranslatePoint(default, panel).X, 1);
                Assert.Equal(TextWrapping.Wrap, hint.TextWrapping);

                Assert.False(box.IsChecked == true); // off by default: the bar has a taskbar button
                box.IsChecked = true;
                Assert.True(viewModel.HideFromTaskbar);
            }
            finally
            {
                window.Close();
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    [Theory]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_Voice_tab_with_the_microphone_row_fits_and_a_long_name_is_cut_only_in_the_closed_box(string language, double scale)
    {
        // 0.17.0 WP3: 麥克風 under 語音語言 in the same label column, the box filling the field column; a device name of 70
        // characters ends with an ellipsis in the closed box and is whole in the drop-down; the line for the saved device
        // while it is not connected, then the line for no device at all.
        const string LongName = "Microphone Array (Realtek(R) Audio) on the docking station, front left";
        Assert.Equal(70, LongName.Length);
        var realtek = new DesktopIconGrid.Core.Voice.CaptureDevice("{0.0.1.00000000}.{aaaa}", "麥克風 (Realtek(R) Audio)");
        var docked = new DesktopIconGrid.Core.Voice.CaptureDevice("{0.0.1.00000000}.{dddd}", LongName);
        var devices = new SettingsMicrophoneTests.Devices { WindowsDefault = realtek, Connected = [realtek] };
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            var source = SettingsViewModel.CaptureDevicesSource;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            SettingsViewModel.CaptureDevicesSource = () => devices;
            var viewModel = new SettingsViewModel(new LauncherSettings(), new DesktopIconGrid.Core.Storage.LocalSettings { VoiceMicrophone = docked.Id, VoiceMicrophoneName = docked.Name });
            var window = new SettingsWindow { DataContext = viewModel };
            try
            {
                window.Show();
                Settle(window);
                Assert.Equal(0, devices.Reads); // nothing read before the tab is shown
                window.Tabs.SelectedIndex = window.PageList.ToList().IndexOf(window.VoicePage);
                Settle(window);
                Assert.Equal(1, devices.Reads);
                var what = $"{language} at {scale:P0}";

                // The saved one while it is not connected: selected, cut in the closed box, its line under the box.
                Assert.Equal(docked.Id, viewModel.SelectedMicrophone.Id);
                Assert.True(window.MicrophoneMissingText.IsVisible, $"{what}: no line for the microphone not connected");
                Assert.False(window.NoMicrophoneText.IsVisible);
                FitsAcross(window.VoicePage, what + ", not connected");
                CutInTheClosedBox(window.MicrophoneBox, what + ", not connected");

                // The row: under the language's, its label in the same column, the box filling the field column.
                var languageLabel = LogicalDescendants<TextBlock>(window.VoicePage).First(t => t.Text == Strings.Settings_VoiceLanguage);
                var microphoneLabel = LogicalDescendants<TextBlock>(window.VoicePage).First(t => t.Text == Strings.Settings_VoiceMicrophone);
                var grid = Assert.IsType<Grid>(languageLabel.Parent);
                Assert.Same(grid, microphoneLabel.Parent);
                Assert.Equal(Grid.GetRow(languageLabel) + 1, Grid.GetRow(microphoneLabel));
                Assert.Equal(languageLabel.TranslatePoint(default, grid).X, microphoneLabel.TranslatePoint(default, grid).X, 1);
                var field = Assert.IsType<StackPanel>(window.MicrophoneBox.Parent);
                Assert.Equal(field.ActualWidth, window.MicrophoneBox.ActualWidth, 1);
                Assert.True(window.MicrophoneBox.ActualWidth >= 260, $"{what}: the box is {window.MicrophoneBox.ActualWidth} wide");
                Assert.Equal(Strings.Settings_VoiceMicrophoneName, System.Windows.Automation.AutomationProperties.GetName(window.MicrophoneBox));

                // Plan 41 WP6: the names table's row under the microphone's, its label in the same column, the button at the
                // field's left and whole, the hint wrapped within the field; enabled whatever the devices.
                var phrasesLabel = LogicalDescendants<TextBlock>(window.VoicePage).First(t => t.Text == Strings.Settings_VoicePhrases);
                Assert.Same(grid, phrasesLabel.Parent);
                Assert.Equal(Grid.GetRow(microphoneLabel) + 1, Grid.GetRow(phrasesLabel));
                Assert.Equal(languageLabel.TranslatePoint(default, grid).X, phrasesLabel.TranslatePoint(default, grid).X, 1);
                var phrasesField = Assert.IsType<StackPanel>(window.VoicePhrasesButton.Parent);
                Assert.Equal(Grid.GetRow(phrasesLabel), Grid.GetRow(phrasesField));
                Assert.Equal(field.TranslatePoint(default, grid).X, window.VoicePhrasesButton.TranslatePoint(default, grid).X, 1);
                var buttonText = Visuals(window.VoicePhrasesButton).OfType<TextBlock>().Single(t => t.Text == Strings.Settings_VoicePhrasesEdit);
                Assert.True(buttonText.ActualWidth >= WholeWidth(buttonText) - 0.5, $"{what}: the button's text is cut: {buttonText.ActualWidth} of {WholeWidth(buttonText)}");
                Assert.True(window.VoicePhrasesButton.ActualWidth < phrasesField.ActualWidth, $"{what}: the button fills the field");
                Assert.True(window.VoicePhrasesHint.ActualWidth <= phrasesField.ActualWidth + 0.5, $"{what}: the hint is wider than its field");
                Assert.True(window.VoicePhrasesHint.TranslatePoint(default, grid).Y >= window.VoicePhrasesButton.TranslatePoint(new Point(0, window.VoicePhrasesButton.ActualHeight), grid).Y + 5.5, $"{what}: the hint is not under the button");
                Assert.Equal(Strings.Settings_VoicePhrasesEdit, System.Windows.Automation.AutomationProperties.GetName(window.VoicePhrasesButton));
                Assert.True(window.VoicePhrasesButton.IsEnabled);

                // Plugged in while Settings is open: the box reads the list as it opens, and the drop-down has the whole name.
                devices.Connected = [realtek, docked];
                window.MicrophoneBox.IsDropDownOpen = true;
                Settle(window);
                Assert.Equal(2, devices.Reads);
                Assert.Equal(docked.Id, viewModel.SelectedMicrophone.Id);
                Assert.False(window.MicrophoneMissingText.IsVisible);
                WholeInTheDropDown(window.MicrophoneBox, viewModel.SelectedMicrophone, what);
                window.MicrophoneBox.IsDropDownOpen = false;
                Settle(window);
                FitsAcross(window.VoicePage, what + ", connected");
                CutInTheClosedBox(window.MicrophoneBox, what + ", connected");

                // No recording device at all.
                devices.Connected = [];
                devices.WindowsDefault = null;
                viewModel.SelectedMicrophone = viewModel.Microphones[0];
                viewModel.ReadMicrophones();
                Settle(window);
                Assert.True(window.NoMicrophoneText.IsVisible, $"{what}: no line for no microphone");
                Assert.True(window.VoicePhrasesButton.IsEnabled, $"{what}: the names table's button is off without a microphone");
                Assert.False(window.MicrophoneMissingText.IsVisible);
                FitsAcross(window.VoicePage, what + ", none");
            }
            finally
            {
                window.Close();
                SettingsViewModel.CaptureDevicesSource = source;
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    /// <summary>The closed box shows its selection cut with an ellipsis, within the box: the box does not widen for a long name.</summary>
    private static void CutInTheClosedBox(ComboBox box, string what)
    {
        var shown = ((MicrophoneOption)box.SelectedItem).Shown;
        var text = Visuals(box).OfType<TextBlock>().Single(t => t.Text == shown);
        Assert.Equal(TextTrimming.CharacterEllipsis, text.TextTrimming);
        Assert.True(text.ActualWidth < WholeWidth(text) - 1, $"{what}: \"{shown}\" is not cut: {text.ActualWidth} of {WholeWidth(text)}");
        var right = text.TranslatePoint(new Point(text.ActualWidth, 0), box).X;
        Assert.True(right <= box.ActualWidth + 0.5, $"{what}: the name ends at {right}, past the box's {box.ActualWidth}");
    }

    /// <summary>The open drop-down shows <paramref name="item"/> whole: the list is as wide as its longest name.</summary>
    private static void WholeInTheDropDown(ComboBox box, object item, string what)
    {
        Assert.True(box.IsDropDownOpen, $"{what}: the drop-down did not open");
        var container = Assert.IsType<ComboBoxItem>(box.ItemContainerGenerator.ContainerFromItem(item));
        var shown = ((MicrophoneOption)item).Shown;
        var text = Visuals(container).OfType<TextBlock>().Single(t => t.Text == shown);
        Assert.True(text.ActualWidth >= WholeWidth(text) - 1, $"{what}: \"{shown}\" is {text.ActualWidth} wide in the drop-down, {WholeWidth(text)} whole");
    }

    /// <summary>How wide <paramref name="text"/>'s text is with nothing to cut it.</summary>
    private static double WholeWidth(TextBlock text)
    {
        var probe = new TextBlock
        {
            Text = text.Text,
            FontFamily = text.FontFamily,
            FontSize = text.FontSize,
            FontStyle = text.FontStyle,
            FontWeight = text.FontWeight,
            FontStretch = text.FontStretch,
            Language = text.Language, // the fallback font for （未連接）
        };
        System.Windows.Media.TextOptions.SetTextFormattingMode(probe, System.Windows.Media.TextOptions.GetTextFormattingMode(text));
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    /// <summary>Every tab of Settings on the strip's first row, none past its end.</summary>
    private static void TabsInOneRow(SettingsWindow window, string what)
    {
        var tabs = window.Tabs.Items.Cast<TabItem>().ToList();
        var top = tabs[0].TranslatePoint(default, window.Tabs).Y;
        foreach (var tab in tabs)
        {
            var at = tab.TranslatePoint(default, window.Tabs);
            Assert.True(Math.Abs(at.Y - top) < tabs[0].ActualHeight / 2, $"{what}: \"{tab.Header}\" is on another row ({at.Y}, the first at {top})");
            Assert.True(at.X + tab.ActualWidth <= window.Tabs.ActualWidth + 0.5, $"{what}: \"{tab.Header}\" ends at {at.X + tab.ActualWidth} of {window.Tabs.ActualWidth}");
        }
    }

    /// <summary>Every text, box and button shown on <paramref name="page"/> within its width, and none squeezed.</summary>
    private static void FitsAcross(ScrollViewer page, string what) => FitsAcross(page, page.ViewportWidth, what);

    private static void FitsAcross(FrameworkElement root, double width, string what)
    {
        var shown = LogicalDescendants<FrameworkElement>(root)
            .Where(element => element is TextBlock or Button or System.Windows.Controls.Primitives.ToggleButton or TextBox or ComboBox && IsShown(element))
            .ToList();
        Assert.NotEmpty(shown);
        foreach (var element in shown)
        {
            var right = element.TranslatePoint(new Point(element.ActualWidth, 0), root).X;
            Assert.True(right <= width + 0.5, $"{what}: {Describe(element)} ends at {right} of {width}");
            // The width it is drawn at, its own scale included (Settings' text samples, 0.14.0 WP2), as its desired size has it.
            var drawn = element.LayoutTransform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight)).Width;
            Assert.True(drawn + element.Margin.Left + element.Margin.Right >= element.DesiredSize.Width - 0.5, $"{what}: {Describe(element)} is squeezed");
        }
    }

    [Theory]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_drive_mapping_window_and_its_accounts_fit(string language, double scale)
    {
        // 0.20.0 plan 52 WP3: 440 wide; five rows in sight; every text and button whole with the account's fields shown.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            using var scene = new DriveScene();
            DriveMappingWindow? window = null;
            RememberedAccountsWindow? accounts = null;
            try
            {
                Assert.True(scene.Drives.Update(list => list with { Mappings = [DriveScene.Share('Y', "CG@10.66.1.168"), DriveScene.Folder('X'), DriveScene.Folder('W'), DriveScene.Folder('V'), DriveScene.Folder('U'), DriveScene.Folder('T')] }));
                scene.Accounts.Remember(@"\\10.66.1.168", "admin", "p");
                scene.Accounts.Remember(@"\\a-server-with-a-rather-long-name.example.internal", @"EXAMPLE\a-user-with-a-long-name-too", "p");
                scene.WithHelper(); // plan 53: its box, hint and a row's second line
                scene.Maker.Letters['Y'] = new(Core.Drives.DriveOwner.Network, scene.Drives.List.Find('Y')!.Path);

                window = new DriveMappingWindow(scene.Drives);
                window.Show();
                window.Select('Y');
                DriveScene.Settle(scene.Drives.RefreshAsync());
                DriveScene.Settle(scene.Drives.ForAdministrators!.RefreshAsync());
                DriveScene.Settle(scene.Drives.ForAdministrators.SetAsync(true));
                for (var tries = 0; tries < 200 && !window.ViewModel.Rows[0].HasElevatedState; tries++)
                {
                    DriveScene.Settle(Task.Delay(20));
                }

                Assert.True(window.ViewModel.Rows[0].HasElevatedState && window.ElevatedHint.IsVisible);
                window.ViewModel.User = "";
                DriveScene.Settle(scene.Drives.RefreshAsync());
                Settle(window);

                var what = $"{language} at {scale:P0}";
                Assert.InRange(window.ActualWidth, (440 * scale) - 0.5, (440 * scale) + 0.5);
                Assert.True(window.WindowsUserHint.IsVisible && window.RememberBox.IsVisible && window.StatusText.Visibility == Visibility.Collapsed);
                FitsAcross(window.Body, what);
                var rows = Visuals(window.DriveRows).OfType<ListBoxItem>().ToList();
                var bottom = window.DriveRows.ActualHeight;
                Assert.Equal(5, rows.Count(row => row.TranslatePoint(new Point(0, row.ActualHeight), window.DriveRows).Y <= bottom + 0.5));
                foreach (var state in Visuals(window.DriveRows).OfType<TextBlock>().Where(text => text.Name is "RowState" or "RowElevated" && text.IsVisible))
                {
                    Assert.True(state.ActualWidth >= WholeWidth(state) - 1, $"{what}: \"{state.Text}\" is cut");
                }

                Assert.True(window.RemoveButton.TranslatePoint(new Point(window.RemoveButton.ActualWidth, 0), window.ConnectButton).X <= 0.5, $"{what}: the buttons overlap");

                accounts = new RememberedAccountsWindow(scene.Accounts);
                accounts.Show();
                Settle(accounts);
                FitsAcross((FrameworkElement)accounts.Content, ((FrameworkElement)accounts.Content).ActualWidth, what); // the rows come from a template: below
                Assert.Equal(2, Visuals(accounts.AccountRows).OfType<Button>().Count(button => button.IsVisible));
                foreach (var button in Visuals(accounts.AccountRows).OfType<Button>())
                {
                    Assert.True(button.TranslatePoint(new Point(button.ActualWidth, 0), accounts.Body).X <= accounts.Body.ViewportWidth + 0.5, $"{what}: 移除 is cut");
                }
            }
            finally
            {
                accounts?.Close();
                window?.Close();
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    [Theory]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_Transfers_window_fits_its_rows_and_each_cross_is_in_sight(string language, double scale)
    {
        // 0.20.0 plan 45 WP3: 360 wide at 100 %; a long name and a long line cut with "…", never past the window or under ✕.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var clock = Transfers.Clock;
            var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
            Transfers.Clock = () => now;
            TransfersWindow? window = null;
            var transfers = new Transfers(Dispatcher.CurrentDispatcher, t => window = new TransfersWindow(t));
            try
            {
                var sending = transfers.BeginSending("laptop-id", "BAMBOO-LAPTOP-IN-THE-STUDY-UPSTAIRS", "A holiday video from the summer of 2026, the whole day, uncut.mp4", false, 1, 8L << 30, () => { });
                var transfer = new string('c', 32);
                transfers.Board.Take("desk-id", "書房裡那部桌上型電腦（樓上）", new Core.Sync.Direct.Arriving(transfer, "照片與影片 2026 年夏天全部的檔案", true, 5000, 0, 20L << 30, 0, Core.Sync.Direct.ArrivingState.Running, 1), now);
                now = now.AddSeconds(30);
                transfers.Sending(sending, 1L << 30, 0);
                transfers.Board.Take("desk-id", "書房裡那部桌上型電腦（樓上）", new Core.Sync.Direct.Arriving(transfer, "照片與影片 2026 年夏天全部的檔案", true, 5000, 1234, 20L << 30, 3L << 30, Core.Sync.Direct.ArrivingState.Running, 2), now);
                transfers.Refresh();
                Settle(window!);

                var what = $"{language} at {scale:P0}";
                var root = (FrameworkElement)window!.Content;
                Assert.InRange(window.ActualWidth, (360 * scale) - 0.5, (360 * scale) + 0.5);
                Assert.Equal(2, window.Shown.Count);
                Assert.All(window.Shown, row => Assert.Contains(" · ", row.Line, StringComparison.Ordinal));
                FitsAcross(root, root.ActualWidth, what);
                var crosses = Visuals(window).OfType<Button>().Where(button => button.IsVisible).ToList();
                Assert.Equal(3, crosses.Count); // the window's own and one each running row
                foreach (var cross in crosses)
                {
                    var right = cross.TranslatePoint(new Point(cross.ActualWidth, 0), root).X;
                    Assert.True(right <= root.ActualWidth + 0.5, $"{what}: a ✕ ends at {right} of {root.ActualWidth}");
                }

                foreach (var text in Visuals(window).OfType<TextBlock>().Where(text => text.IsVisible && text.TextTrimming != TextTrimming.None))
                {
                    var end = text.TranslatePoint(new Point(text.ActualWidth, 0), root).X;
                    var cross = crosses.FirstOrDefault(button => button.Tag is string && ReferenceEquals(Row(button), Row(text)));
                    if (cross is not null)
                    {
                        Assert.True(end <= cross.TranslatePoint(new Point(0, 0), root).X + 0.5, $"{what}: \"{text.Text}\" runs under its ✕");
                    }
                }
            }
            finally
            {
                transfers.Dispose();
                Transfers.Clock = clock;
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });

        static DependencyObject? Row(DependencyObject element)
        {
            var at = element;
            while (at is not null && at is not ContentPresenter)
            {
                at = System.Windows.Media.VisualTreeHelper.GetParent(at);
            }

            return at;
        }
    }

    [Theory]
    [InlineData("en-US", 0.9)]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hant", 0.9)]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("zh-Hans", 0.9)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_text_icon_window_with_the_picture_kept_fits_and_its_buttons_are_in_sight(string language, double scale)
    {
        // 0.14.0 WP6: the box and its five positions under the fields, the second hint, on both sides.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var viewModel = new TextIconViewModel(new TextIcon("2") { OverImage = true, Place = TextIcon.PlaceBottomRight }, "Notes", picture: null, canOverImage: true);
            var window = new TextIconWindow { DataContext = viewModel };
            try
            {
                window.Show();
                var root = (FrameworkElement)window.Content;
                foreach (var symbol in new[] { false, true })
                {
                    viewModel.IsSymbol = symbol;
                    Settle(window);
                    var what = $"{language} at {scale:P0}, {(symbol ? "symbol" : "text")}";
                    Assert.True(window.OverImageBox.IsChecked == true && viewModel.IsPlaceBottomRight, what);
                    Assert.Equal(Strings.TextIcon_HintOver, window.HintLine.Text);
                    Assert.True(window.HintLine.IsVisible, $"{what}: the hint is not shown");
                    FitsAcross(root, root.ActualWidth, what);
                    var client = root.TranslatePoint(new Point(0, root.ActualHeight), window).Y;
                    foreach (var label in new[] { Strings.Common_OK, Strings.Common_Cancel })
                    {
                        var button = LogicalDescendants<Button>(window).Single(b => Equals(b.Content, label));
                        var bottom = button.TranslatePoint(new Point(0, button.ActualHeight), window).Y;
                        Assert.True(button.IsVisible && bottom <= client + 0.5, $"{what}: {label} ends at {bottom}, below {client}");
                    }
                }
            }
            finally
            {
                window.Close();
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    [Theory]
    [InlineData("en-US", 1.0, "caption")]
    [InlineData("en-US", 1.5, "caption")]
    [InlineData("zh-Hant", 1.0, "caption")]
    [InlineData("zh-Hant", 1.5, "caption")]
    [InlineData("zh-Hans", 1.0, "caption")]
    [InlineData("zh-Hans", 1.5, "caption")]
    [InlineData("en-US", 1.0, "widget")]
    [InlineData("en-US", 1.5, "widget")]
    [InlineData("zh-Hant", 1.0, "widget")]
    [InlineData("zh-Hant", 1.5, "widget")]
    [InlineData("zh-Hans", 1.0, "widget")]
    [InlineData("zh-Hans", 1.5, "widget")]
    public void The_text_icon_window_for_a_caption_or_a_widget_fits_and_its_buttons_are_in_sight(string language, double scale, string mode)
    {
        // 0.15.0 WP7b: the same window in its Caption and Widget modes.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var defaults = new TextLookDefaults(11, FontWeights.SemiBold, new System.Windows.Media.FontFamily("Segoe UI"));
            var viewModel = mode == "caption"
                ? TextIconViewModel.ForCaption("工作 Projects", new TextLook { Color = "#FF0000", TileColor = "#2D4A6E" }, defaults)
                : TextIconViewModel.ForWidget("Clock", "14:05", new TextLook { Size = 30 }, defaults);
            var window = new TextIconWindow { DataContext = viewModel };
            try
            {
                window.Show();
                Settle(window);
                var root = (FrameworkElement)window.Content;
                var what = $"{language} at {scale:P0}, {mode}";
                FitsAcross(root, root.ActualWidth, what);
                var client = root.TranslatePoint(new Point(0, root.ActualHeight), window).Y;
                foreach (var label in new[] { Strings.Common_OK, Strings.Common_Cancel })
                {
                    var button = LogicalDescendants<Button>(window).Single(b => Equals(b.Content, label));
                    var bottom = button.TranslatePoint(new Point(0, button.ActualHeight), window).Y;
                    Assert.True(button.IsVisible && bottom <= client + 0.5, $"{what}: {label} ends at {bottom}, below {client}");
                }
            }
            finally
            {
                window.Close();
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    [Fact]
    public void Item_properties_scroll_on_a_short_screen_with_the_advanced_options_open()
    {
        // The review: 18 rows, no scroll bar, and eight more rows of hints once Advanced is open.
        wpf.Invoke(() =>
        {
            var window = new ItemPropertiesWindow
            {
                DataContext = new ItemPropertiesViewModel(new ShortcutItem { Name = "Tool", Location = @"C:\Tools\tool.exe" }, isNew: false, new NoIcons()),
            };
            window.Advanced.IsExpanded = true;
            FitsAShortScreen(window, window.Body, 400, Strings.Common_Save, Strings.Common_Cancel);
        });
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-Hant")]
    public void Settings_and_Properties_at_150_percent_fit_a_short_screen_with_their_buttons_in_sight(string language)
    {
        // 0.13.0 WP4: the whole dialog is scaled; on a screen too short for it the body scrolls and the buttons stay.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, 1.5);
            try
            {
                var settings = new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings()) };
                Assert.Equal(1.5, ((FrameworkElement)settings.Content).LayoutTransform.Value.M11);
                settings.Tabs.SelectedIndex = 2; // Keys, the tallest page
                FitsAShortScreen(settings, settings.Body, 600, Strings.Common_Save, Strings.Common_Cancel);

                var properties = new ItemPropertiesWindow
                {
                    DataContext = new ItemPropertiesViewModel(new ShortcutItem { Name = "Tool", Location = @"C:\Tools\tool.exe" }, isNew: false, new NoIcons()),
                };
                properties.Advanced.IsExpanded = true;
                FitsAShortScreen(properties, properties.Body, 600, Strings.Common_Save, Strings.Common_Cancel);
            }
            finally
            {
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("zh-Hant")]
    [InlineData("zh-Hans")]
    public void The_headings_of_the_Sync_window_fit_it_and_the_Google_one_says_what_it_is_for_in_a_line_that_wraps(string language)
    {
        // 0.12.2, review 29 N3: "Google 帳戶（用於 Google 雲端硬碟上的副本與 Google 雲端硬…" was cut at the window's edge.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            var window = new SyncWindow();
            try
            {
                window.Show();
                Settle(window);
                var content = (FrameworkElement)window.Content;
                // Four groups and the credentials; the account's line with a folder (0.16.1 WP2) has its own header, checked in
                // SyncWindowPlaceTests and below.
                var headed = LogicalDescendants<HeaderedContentControl>(window).Where(control => control is GroupBox or Expander && control.Header is string).ToList();
                Assert.Equal(5, headed.Count);
                foreach (var control in headed)
                {
                    var header = Assert.IsType<string>(control.Header);
                    var text = Visuals(control).OfType<TextBlock>().First(block => block.Text == header);
                    var right = text.TranslatePoint(new Point(text.ActualWidth, 0), content).X;
                    Assert.True(right <= content.ActualWidth + 0.5, $"{language}: \"{header}\" ends at {right} of {content.ActualWidth}");
                    Assert.True(text.ActualWidth >= text.DesiredSize.Width - 0.5, $"{language}: \"{header}\" is squeezed");
                }

                var account = headed.OfType<GroupBox>().Single(box => (string)box.Header == Strings.Sync_AccountForBuckets);
                Assert.True(Strings.Sync_AccountForBuckets.Length <= 14, Strings.Sync_AccountForBuckets); // a short heading
                var hint = (TextBlock)window.FindName("AccountHint");
                Assert.Equal(Strings.Sync_AccountForBucketsHint, hint.Text);
                Assert.Equal(TextWrapping.Wrap, hint.TextWrapping);
                Assert.True(hint.TranslatePoint(new Point(hint.ActualWidth, 0), account).X <= account.ActualWidth + 0.5);
            }
            finally
            {
                window.Close();
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var below in Visuals(child))
            {
                yield return below;
            }
        }
    }

    [Fact]
    public void The_icon_buttons_of_Properties_wrap_beside_the_preview_and_none_is_cut_in_English()
    {
        // Review 28 A2: "Change icon…", "Text or symbol icon…" and "Use default" did not fit; "Use default" was cut.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            var window = new ItemPropertiesWindow
            {
                DataContext = new ItemPropertiesViewModel(new ShortcutItem { Name = "Tool", Location = @"C:\Tools\tool.exe" }, isNew: false, new NoIcons()),
            };
            try
            {
                window.Show();
                Settle(window);
                var row = window.IconButtons;
                var buttons = row.Children.OfType<Button>().ToList();
                Assert.Equal([Strings.Props_ChangeIcon, Strings.Props_TextIcon, Strings.Props_UseDefault], buttons.Select(button => (string)button.Content));
                foreach (var button in buttons)
                {
                    var right = button.TranslatePoint(new Point(button.ActualWidth, 0), row).X;
                    Assert.True(right <= row.ActualWidth + 0.5, $"{button.Content} ends at {right} of {row.ActualWidth}");
                    Assert.True(button.ActualWidth + button.Margin.Left + button.Margin.Right >= button.DesiredSize.Width - 0.5, $"{button.Content} is squeezed");
                }
            }
            finally
            {
                window.Close();
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    [Fact]
    public void Send_to_PC_opens_at_once_lists_the_PCs_after_it_shows_and_shows_the_menus_choice()
    {
        // Review 27 S2/S3, from the markup: the bindings, styles and resources the dialog uses are all there.
        wpf.Invoke(() =>
        {
            var item = new SpecialIconItem { Name = Strings.SendTo_Name, Kind = DesktopIconGrid.Core.SpecialIcons.SpecialIconKinds.SendToDevice };
            var listed = new TaskCompletionSource<IReadOnlyList<DesktopIconGrid.Core.Sync.InboxDevice>>();
            var viewModel = new SendToDeviceViewModel(item, receives: true, receivesByMenu: false, _ => listed.Task);
            var window = new SendToDeviceWindow { DataContext = viewModel };
            try
            {
                window.Show();
                Assert.True(viewModel.IsLooking); // the window is up while the list is looked for
                var status = (TextBlock)window.FindName("StatusLine");
                Assert.Equal(Strings.SendTo_Looking, status.Text);
                Assert.False(LogicalDescendants<ComboBox>(window).Single().IsEnabled);

                listed.SetResult([new("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Den"), new("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "Study")]);
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (viewModel.IsLooking && DateTime.UtcNow < deadline)
                {
                    Settle(window);
                }

                Assert.False(viewModel.IsLooking);
                Assert.Equal(Strings.SendTo_Hint, status.Text);
                var combo = LogicalDescendants<ComboBox>(window).Single();
                Assert.True(combo.IsEnabled);
                Assert.Equal(2, combo.Items.Count);
                Assert.True(LogicalDescendants<Button>(window).Single(b => Equals(b.Content, Strings.Common_OK)).IsEnabled);
                var box = LogicalDescendants<CheckBox>(window).Single();
                Assert.True(box.IsChecked == true && box.IsEnabled);
                Assert.True(box.ActualWidth <= ((FrameworkElement)window.Content).ActualWidth + 0.5); // the long label wraps
            }
            finally
            {
                window.Close();
            }

            // The menu turns receiving on: the box is ticked, cannot be changed, and says why.
            var byMenu = new SendToDeviceWindow { DataContext = new SendToDeviceViewModel(item, receives: false, receivesByMenu: true, _ => listed.Task) };
            try
            {
                byMenu.Show();
                var box = LogicalDescendants<CheckBox>(byMenu).Single();
                Assert.True(box.IsChecked == true);
                Assert.False(box.IsEnabled);
                Assert.True(LogicalDescendants<TextBlock>(byMenu).Single(t => t.Text == Strings.SendTo_ReceivesByMenu).IsVisible);
            }
            finally
            {
                byMenu.Close();
            }
        });
    }

    [Fact]
    public void The_parameter_rules_are_collapsed_until_More_and_then_four_lines_under_the_hint()
    {
        // 0.12.0 WP2, from the markup: the link, its bindings and the list of rules.
        wpf.Invoke(() =>
        {
            var viewModel = new ItemPropertiesViewModel(new ShortcutItem { Name = "Tool", Location = @"C:\Tools\tool.exe" }, isNew: false, new NoIcons());
            var window = new ItemPropertiesWindow { DataContext = viewModel };
            try
            {
                window.Show();
                Settle(window);
                Assert.Equal(Visibility.Collapsed, window.ParametersRules.Visibility);
                var collapsed = window.ActualHeight;

                viewModel.ToggleParametersRules();
                Settle(window);
                Assert.Equal(Visibility.Visible, window.ParametersRules.Visibility);
                Assert.Equal(4, window.ParametersRules.Items.Count);
                Assert.True(window.ActualHeight > collapsed, $"the window did not grow ({window.ActualHeight} after {collapsed})");
                Assert.Equal(Strings.Props_ParametersLess, string.Concat(window.ParametersRulesLink.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)));
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>Lets the window take the size and place its last change asks for.</summary>
    [Theory]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void The_Neighbors_map_fits_its_tab_with_four_rows_in_view_and_this_PC_joined_at_its_middle(string language, double scale)
    {
        // 0.18.0 plan 42 WP2: this PC 132 wide, the gap 44 with the trunk at 22, rows 48 high 6 apart; three rows with this PC
        // at their middle, five scrolling in a view of at most 210 with this PC at the top; long names and an IPv6 address
        // cut with an ellipsis inside the tab; the lines and the glyphs say nothing to a screen reader; before sync, the hint
        // and the way to the Sync window; the switch, then the direct connection's block (0.19.0), are the group's last lines.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var neighbors = new FakeNeighbors { ThisPc = new(FakeNeighbors.Id('0'), "THE-LONGEST-WORKSTATION-NAME-ON-THIS-DESK", ["2001:db8:85a3:1234:5678:8a2e:370:7334"], DateTimeOffset.UtcNow) };
            var now = DateTimeOffset.UtcNow;
            neighbors.List.Add(FakeNeighbors.Card('a', "Study", now.AddHours(-1), "192.168.100.200"));
            // The longest name's PC does not take files (0.20.0 plan 51 WP3): its row has the tag between the name and the state.
            neighbors.List.Add(FakeNeighbors.Card('b', new string('W', 60), now.AddDays(-3), "2001:db8:85a3:1234:5678:8a2e:370:7334", "10.0.0.2") with { Receives = false });
            neighbors.List.Add(FakeNeighbors.Card('c', "書房的電腦", now.AddDays(-40)));
            neighbors.DirectIsOn = true; // each row says online or offline at its right end (0.19.0 WP6)
            neighbors.Online.Add(FakeNeighbors.Id('a'));
            using var map = new NeighborMapViewModel(neighbors);
            var viewModel = new SettingsViewModel(new LauncherSettings());
            viewModel.UseThisPc(new ThisPcSettings("STUDY", false, null, @"C:\Users\somebody\Downloads", @"C:\Users\somebody\AppData\Local\DesktopIconGrid", @"D:\Sync", SyncSetup.Folder));
            viewModel.UseNeighbors(map);
            var window = new SettingsWindow { DataContext = viewModel };
            try
            {
                window.Show();
                window.Tabs.SelectedIndex = window.PageList.ToList().IndexOf(window.SendToPage);
                Settle(window);
                var what = $"{language} at {scale:P0}";
                Assert.True(window.NeighborMapView.IsVisible && window.NeighborList.IsVisible, $"{what}: no map");
                Assert.False(window.NeighborsNeedSync.IsVisible);
                Assert.Same(window.ShareNeighborsBox, window.NeighborsBlock.Children[^2]);
                Assert.Same(window.DirectBlock, window.NeighborsBlock.Children[^1]); // under the share switch (0.19.0 WP5)
                Assert.True(window.DirectConnectBox.IsEnabled && !window.StunBox.IsEnabled, $"{what}: the STUN box is not greyed while the switch is off");
                Assert.Equal(132, window.ThisPcCard.ActualWidth, 1);
                Assert.Equal(176, window.NeighborList.TranslatePoint(default, window.NeighborMapGrid).X, 1);
                Assert.Equal(132, window.NeighborLines.TranslatePoint(default, window.NeighborMapGrid).X, 1);
                FitsAcross(window.SendToPage, what);
                RowsFit(window, 3, what);
                StatesFit(window, what);
                TagsFit(window, 1, what);
                Assert.True(window.NeighborMapView.ExtentHeight <= window.NeighborMapView.ViewportHeight + 0.5, $"{what}: three rows scroll");
                var cardMiddle = window.ThisPcCard.TranslatePoint(new Point(0, window.ThisPcCard.ActualHeight / 2), window.NeighborMapGrid).Y;
                var listMiddle = window.NeighborList.TranslatePoint(new Point(0, (3 * 54 - 6) / 2.0), window.NeighborMapGrid).Y;
                Assert.Equal(listMiddle, cardMiddle, 1);
                Assert.Equal(cardMiddle, window.NeighborLines.JoinY + window.NeighborLines.TranslatePoint(default, window.NeighborMapGrid).Y, 1);

                var peers = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(window.NeighborList).GetChildren();
                Assert.Equal(map.Rows.Select(row => row.SpokenName), peers.Select(peer => peer.GetName()));
                Assert.Null(System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(window.NeighborLines));
                Assert.All(Visuals(window.NeighborList).OfType<DecorativeText>(), glyph => Assert.Null(System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(glyph)));

                neighbors.List.Add(FakeNeighbors.Card('d', "Den", now));
                neighbors.List.Add(FakeNeighbors.Card('e', "Attic", now));
                neighbors.Raise();
                Settle(window);
                RowsFit(window, 5, what);
                Assert.True(window.NeighborMapView.ActualHeight <= 210.5, $"{what}: the view is {window.NeighborMapView.ActualHeight} high");
                Assert.True(window.NeighborMapView.ExtentHeight > window.NeighborMapView.ViewportHeight, $"{what}: five rows do not scroll");
                Assert.Equal(window.NeighborList.TranslatePoint(default, window.NeighborMapGrid).Y, window.ThisPcCard.TranslatePoint(default, window.NeighborMapGrid).Y, 1);

                neighbors.HasPlace = false;
                neighbors.Raise();
                Settle(window);
                Assert.True(window.NeighborsNeedSync.IsVisible, $"{what}: no hint before sync");
                Assert.False(window.NeighborMapView.IsVisible);
                Assert.False(window.RefreshNeighborsButton.IsVisible);
                FitsAcross(window.SendToPage, what + ", before sync");
            }
            finally
            {
                window.Close();
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
            }
        });
    }

    /// <summary>The map's rows: 48 high, 6 apart, each text inside the tab and cut rather than wider than its row.</summary>
    private static void RowsFit(SettingsWindow window, int count, string what)
    {
        var items = Visuals(window.NeighborList).OfType<ListBoxItem>().ToList();
        Assert.Equal(count, items.Count);
        var page = window.SendToPage;
        for (var i = 0; i < items.Count; i++)
        {
            Assert.Equal(48, items[i].ActualHeight, 1);
            if (i > 0)
            {
                Assert.Equal(54, items[i].TranslatePoint(default, page).Y - items[i - 1].TranslatePoint(default, page).Y, 1);
            }

            foreach (var text in Visuals(items[i]).OfType<TextBlock>())
            {
                var right = text.TranslatePoint(new Point(text.ActualWidth, 0), page).X;
                Assert.True(right <= page.ViewportWidth + 0.5, $"{what}: \"{text.Text}\" ends at {right} of {page.ViewportWidth}");
                Assert.True(right <= items[i].TranslatePoint(new Point(items[i].ActualWidth, 0), page).X + 0.5, $"{what}: \"{text.Text}\" leaves its row");
            }
        }
    }

    /// <summary>Each row's dot (8 across) and word at its right end, centred on the row, clear of the name and the second line (0.19.0 WP6).</summary>
    private static void StatesFit(SettingsWindow window, string what)
    {
        foreach (var item in Visuals(window.NeighborList).OfType<ListBoxItem>())
        {
            var state = Visuals(item).OfType<StackPanel>().Single(panel => panel.Name == "NeighborState");
            var dot = Visuals(state).OfType<System.Windows.Shapes.Ellipse>().Single();
            var word = Visuals(state).OfType<TextBlock>().Single();
            Assert.True(state.IsVisible && word.ActualWidth > 0, $"{what}: no state on \"{((NeighborRow)item.DataContext).Name}\"");
            Assert.Equal((8.0, 8.0), (dot.ActualWidth, dot.ActualHeight));
            var row = item.TranslatePoint(default, window.SendToPage);
            var middle = row.Y + item.ActualHeight / 2;
            // Centred to the pixel that layout rounding gives: an odd height leaves half a pixel to one side.
            var dotMiddle = dot.TranslatePoint(new Point(0, 4), window.SendToPage).Y;
            var wordMiddle = word.TranslatePoint(new Point(0, word.ActualHeight / 2), window.SendToPage).Y;
            Assert.True(Math.Abs(middle - dotMiddle) <= 1 && Math.Abs(middle - wordMiddle) <= 1, $"{what}: the state's middle {dotMiddle}, {wordMiddle} against the row's {middle}");
            var stateLeft = state.TranslatePoint(default, window.SendToPage).X;
            foreach (var text in Visuals(item).OfType<TextBlock>().Where(text => text != word))
            {
                var right = text.TranslatePoint(new Point(text.ActualWidth, 0), window.SendToPage).X;
                Assert.True(right <= stateLeft + 0.5, $"{what}: \"{text.Text}\" runs into the state");
            }
        }
    }

    /// <summary>
    /// The tag 不接收檔案 (0.20.0 plan 51 WP3) on the rows whose card says so and on no other: whole (never cut), centred on its
    /// row, left of the state, and the name and the second line cut before it.
    /// </summary>
    private static void TagsFit(SettingsWindow window, int count, string what)
    {
        var page = window.SendToPage;
        var shown = 0;
        foreach (var item in Visuals(window.NeighborList).OfType<ListBoxItem>())
        {
            var row = (NeighborRow)item.DataContext;
            var tag = Visuals(item).OfType<Border>().Single(border => border.Name == "NotReceivingTag");
            Assert.Equal(row.NotReceiving, tag.IsVisible);
            if (!tag.IsVisible)
            {
                continue;
            }

            shown++;
            var text = Visuals(tag).OfType<TextBlock>().Single();
            Assert.Equal(Strings.Neighbors_NotReceivingTag, text.Text);
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(text.DesiredSize.Width <= text.ActualWidth + 0.5, $"{what}: the tag is cut ({text.ActualWidth} of {text.DesiredSize.Width})");
            Assert.Equal(Strings.Neighbors_NotReceiving, tag.ToolTip);
            var middle = item.TranslatePoint(default, page).Y + item.ActualHeight / 2;
            var tagMiddle = tag.TranslatePoint(new Point(0, tag.ActualHeight / 2), page).Y;
            Assert.True(Math.Abs(middle - tagMiddle) <= 1, $"{what}: the tag's middle {tagMiddle} against the row's {middle}");
            var tagLeft = tag.TranslatePoint(default, page).X;
            var tagRight = tag.TranslatePoint(new Point(tag.ActualWidth, 0), page).X;
            var state = Visuals(item).OfType<StackPanel>().Single(panel => panel.Name == "NeighborState");
            Assert.True(tagRight <= state.TranslatePoint(default, page).X + 0.5, $"{what}: the tag runs into the state");
            foreach (var other in Visuals(item).OfType<TextBlock>().Where(other => other.Text == row.Name || other.Text == row.Line2))
            {
                var right = other.TranslatePoint(new Point(other.ActualWidth, 0), page).X;
                Assert.True(right <= tagLeft + 0.5, $"{what}: \"{other.Text}\" runs into the tag");
            }

            Assert.Contains(Strings.Neighbors_NotReceivingTag, row.SpokenName, StringComparison.Ordinal);
        }

        Assert.Equal(count, shown);
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        window.UpdateLayout();
    }

    [Fact]
    public void Item_properties_near_the_bottom_of_the_screen_move_up_when_Advanced_opens()
    {
        // Review 15 UI1: Advanced is closed when the dialog opens; opening it grew the window downward, under the taskbar
        // when it had opened near the bottom (centred on a bar there), with Save and Cancel.
        wpf.Invoke(() =>
        {
            var window = new ItemPropertiesWindow
            {
                DataContext = new ItemPropertiesViewModel(new ShortcutItem { Name = "Tool", Location = @"C:\Tools\tool.exe" }, isNew: false, new NoIcons()),
                WindowStartupLocation = WindowStartupLocation.Manual,
            };
            try
            {
                window.Show();
                Settle(window);
                var work = SystemParameters.WorkArea;
                window.Top = work.Bottom - window.ActualHeight - 2;
                Settle(window);
                var closedHeight = window.ActualHeight;

                window.Advanced.IsExpanded = true;
                Settle(window);

                Assert.True(window.ActualHeight > closedHeight + 20, $"Advanced did not make the dialog taller: {closedHeight} to {window.ActualHeight}");
                var toUnits = PresentationSource.FromVisual(window)!.CompositionTarget!.TransformFromDevice;
                foreach (var label in new[] { Strings.Common_Save, Strings.Common_Cancel })
                {
                    var button = LogicalDescendants<Button>(window).Single(b => Equals(b.Content, label));
                    var bottom = toUnits.Transform(button.PointToScreen(new Point(0, button.ActualHeight))).Y;
                    Assert.True(bottom <= work.Bottom + 0.5, $"{label} ends at {bottom}, below the work area's {work.Bottom}");
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("en-US", 1.0)]
    [InlineData("en-US", 1.5)]
    [InlineData("zh-Hant", 1.0)]
    [InlineData("zh-Hant", 1.5)]
    [InlineData("zh-Hans", 1.0)]
    [InlineData("zh-Hans", 1.5)]
    public void Sync_fits_in_each_place_of_the_copies_with_everything_open(string language, double scale)
    {
        // 0.16.1 WP2: Google Drive with the account's group; a folder with nothing of Google's, with an account, with a bucket
        // icon (the account's line at the end). Every expander open, the line and the credentials, so all of it is measured.
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Services.UiFonts.Configure(null, null, scale);
            var folder = System.IO.Directory.CreateTempSubdirectory("dig-sync-fit-").FullName;
            try
            {
                foreach (var state in SyncWindowStates.All)
                {
                    var dialog = SyncWindowStates.Make(state, folder);
                    var window = new SyncWindow { DataContext = dialog.ViewModel };
                    try
                    {
                        window.Show();
                        SyncWindowStates.Settle(window);
                        var what = $"{language} at {scale:P0}, {state}";
                        foreach (var expander in LogicalDescendants<Expander>(window).Where(IsShown))
                        {
                            expander.IsExpanded = true;
                        }

                        SyncWindowStates.Settle(window);
                        var root = (FrameworkElement)window.Content;
                        FitsAcross(root, root.ActualWidth, what);
                        var close = LogicalDescendants<Button>(window).Single(b => Equals(b.Content, Strings.Common_Close));
                        Assert.True(close.TranslatePoint(new Point(0, close.ActualHeight), window).Y <= root.TranslatePoint(new Point(0, root.ActualHeight), window).Y + 0.5, $"{what}: Close is out of sight");
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            }
            finally
            {
                Services.UiFonts.Configure(null);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
                System.IO.Directory.Delete(folder, recursive: true);
            }
        });
    }

    [Theory]
    [InlineData("en-US", 1.0, true)]
    [InlineData("en-US", 1.5, true)]
    [InlineData("zh-Hant", 1.0, true)]
    [InlineData("zh-Hant", 1.5, true)]
    [InlineData("zh-Hans", 1.0, true)]
    [InlineData("zh-Hans", 1.5, true)]
    [InlineData("zh-Hant", 1.0, false)]
    [InlineData("en-US", 1.5, false)]
    public void Sync_shows_the_linked_copys_tag_whole_at_the_names_end_and_a_long_name_cut_before_it(string language, double scale, bool fluent)
    {
        // 0.17.0 WP4: 已連結 in a thin frame at the right end of the 名稱 column, in the row's own text colour; the name ends
        // with an ellipsis 8 units before it; every row as high; each row named for screen readers; the look's own row kept.
        const string longName = "Work and everything else I keep on the laptop for the weekends";
        wpf.Invoke(() =>
        {
            var before = System.Threading.Thread.CurrentThread.CurrentUICulture;
            var wasFluent = DialogTheme.UseFluent;
            System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            DialogTheme.Configure(fluent);
            Services.UiFonts.Configure(null, null, scale);
            var folder = System.IO.Directory.CreateTempSubdirectory("dig-sync-tag-").FullName;
            var dialog = SyncWindowStates.Make(SyncWindowStates.Folder, folder);
            var viewModel = dialog.ViewModel;
            var window = new SyncWindow { DataContext = viewModel };
            try
            {
                window.Show();
                SyncWindowStates.Settle(window);
                foreach (var copy in new[] { "Home", longName })
                {
                    viewModel.NewProfileName = copy;
                    var save = viewModel.SaveAsAsync(); // the last one saved is the linked one
                    SyncWindowStates.Settle(window, () => save.IsCompleted && !viewModel.IsBusy);
                }

                var what = $"{language} at {scale:P0}, {(fluent ? "Windows 11" : "classic")} look";
                var linked = Assert.IsType<Core.Sync.RemoteProfile>(viewModel.LinkedCopy);
                Assert.Equal(longName, linked.Name);
                var home = viewModel.Profiles.Single(p => p.Name == "Home");
                var linkedRow = Assert.IsType<ListViewItem>(window.CopiesList.ItemContainerGenerator.ContainerFromItem(linked));
                var homeRow = Assert.IsType<ListViewItem>(window.CopiesList.ItemContainerGenerator.ContainerFromItem(home));

                // The tag: on the linked row only, whole, at the column's right end, in the row's text colour.
                var tag = Visuals(linkedRow).OfType<Border>().Single(b => b.Name == "LinkedTag");
                var tagText = Visuals(tag).OfType<TextBlock>().Single();
                Assert.True(tag.IsVisible, $"{what}: the linked row has no tag");
                Assert.False(Visuals(homeRow).OfType<Border>().Single(b => b.Name == "LinkedTag").IsVisible, $"{what}: Home has the tag");
                Assert.Equal(Strings.Sync_LinkedTag, tagText.Text);
                Assert.True(tagText.ActualWidth >= WholeWidth(tagText) - 0.5, $"{what}: the tag is cut: {tagText.ActualWidth} of {WholeWidth(tagText)}");
                Assert.Same(tagText.Foreground, tag.BorderBrush);
                Assert.Equal(((System.Windows.Media.SolidColorBrush)linkedRow.Foreground).Color, ((System.Windows.Media.SolidColorBrush)tagText.Foreground).Color);
                Assert.Equal(new Thickness(1), tag.BorderThickness);
                Assert.Null(tag.Background); // no fill

                var cells = Visuals(linkedRow).OfType<GridViewRowPresenter>().Single();
                var column = ((GridView)window.CopiesList.View).Columns[0];
                var tagLeft = tag.TranslatePoint(default, cells).X;
                var tagRight = tag.TranslatePoint(new Point(tag.ActualWidth, 0), cells).X;
                Assert.True(tagRight <= column.ActualWidth + 0.5 && tagRight >= column.ActualWidth - 8, $"{what}: the tag ends at {tagRight}, the column at {column.ActualWidth}");
                var tagTop = tag.TranslatePoint(default, linkedRow).Y;
                Assert.True(tagTop >= 0 && tagTop + tag.ActualHeight <= linkedRow.ActualHeight + 0.5, $"{what}: the tag ({tagTop}, {tag.ActualHeight} high) is out of its row ({linkedRow.ActualHeight})");

                // The long name: cut with an ellipsis, 8 units clear of the tag; Home whole.
                var name = Visuals(linkedRow).OfType<TextBlock>().Single(t => t.Name == "CopyName");
                Assert.Equal(TextTrimming.CharacterEllipsis, name.TextTrimming);
                Assert.True(name.ActualWidth < WholeWidth(name) - 1, $"{what}: the long name is not cut: {name.ActualWidth} of {WholeWidth(name)}");
                var nameRight = name.TranslatePoint(new Point(name.ActualWidth, 0), cells).X;
                Assert.True(tagLeft - nameRight >= 8 - 0.5, $"{what}: the name ends at {nameRight}, the tag starts at {tagLeft}");
                var homeName = Visuals(homeRow).OfType<TextBlock>().Single(t => t.Name == "CopyName");
                Assert.True(homeName.ActualWidth >= WholeWidth(homeName) - 0.5, $"{what}: Home is cut");
                Assert.True(Math.Abs(homeRow.ActualHeight - linkedRow.ActualHeight) < 0.5, $"{what}: the rows are {homeRow.ActualHeight} and {linkedRow.ActualHeight} high");

                // Screen readers: the copy's name, and the linked one says so; the row is the look's own.
                Assert.Equal(string.Format(Strings.Sync_LinkedRowName, longName), System.Windows.Automation.AutomationProperties.GetName(linkedRow));
                Assert.Equal("Home", System.Windows.Automation.AutomationProperties.GetName(homeRow));
                var rows = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(window.CopiesList).GetChildren()
                    .OfType<System.Windows.Automation.Peers.ItemAutomationPeer>(); // not the header
                Assert.Equal(["Home", string.Format(Strings.Sync_LinkedRowName, longName)], rows.Select(row => row.GetName())); // in the list's order
                var look = Assert.IsType<Style>(window.CopiesList.TryFindResource(GridView.GridViewItemContainerStyleKey));
                Assert.Same(look.Setters.OfType<Setter>().Single(s => s.Property == Control.TemplateProperty).Value, linkedRow.Template);

                // Selected, it stays in the row's text colour.
                viewModel.SelectedProfile = linked;
                SyncWindowStates.Settle(window);
                Assert.True(linkedRow.IsSelected);
                Assert.Same(tagText.Foreground, tag.BorderBrush);
                Assert.True(tag.IsVisible);
            }
            finally
            {
                window.Close();
                Services.UiFonts.Configure(null);
                DialogTheme.Configure(wasFluent);
                System.Threading.Thread.CurrentThread.CurrentUICulture = before;
                System.IO.Directory.Delete(folder, recursive: true);
            }
        });
    }

    [Fact]
    public void Sync_scrolls_on_a_short_screen_with_Close_in_sight()
    {
        wpf.Invoke(() =>
        {
            var window = new SyncWindow();
            FitsAShortScreen(window, window.Body, 300, Strings.Common_Close);
        });
    }

    [Fact]
    public void Every_check_box_and_option_in_Settings_and_Sync_wraps_its_text()
    {
        wpf.Invoke(() =>
        {
            var wrapping = Application.Current.FindResource("WrappingLabel");
            foreach (var window in new Window[] { new SettingsWindow { DataContext = new SettingsViewModel(new LauncherSettings()) }, new SyncWindow() })
            {
                try
                {
                    var toggles = LogicalDescendants<ContentControl>(window).Where(c => c is CheckBox or RadioButton).ToList();
                    Assert.NotEmpty(toggles);
                    Assert.All(toggles, toggle => Assert.Same(wrapping, toggle.ContentTemplate));
                }
                finally
                {
                    window.Close();
                }
            }
        });
    }
}
