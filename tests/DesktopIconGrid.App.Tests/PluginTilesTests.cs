using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Tests.Plugins.Hosting;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;
using DesktopIconGrid.Views;
using Xunit.Abstractions;

namespace DesktopIconGrid.App.Tests;

/// <summary>Plugins' tiles on a bar that is drawn (0.21.0 plan 56, review 90 B), with the real host, the sample and the test plugin.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class PluginTilesTests(WpfThread wpf, ITestOutputHelper output)
{
    private const string TestId = "com.example.test";
    private const string SampleId = "com.example.clock-words";
    private const string Shows = "plugin:com.example.test/shows";
    private const string Acts = "plugin:com.example.test/acts";
    private const string Words = "plugin:com.example.clock-words/words";
    private const string Starter = "plugin:com.example.clock-words/starter";

    [Theory]
    [InlineData(PluginTileState.Starting, false, PluginMark.None)]
    [InlineData(PluginTileState.NotInstalled, true, PluginMark.None)]
    [InlineData(PluginTileState.WaitsForPlugin, true, PluginMark.Waits)]
    [InlineData(PluginTileState.WaitsForSettings, true, PluginMark.Waits)]
    [InlineData(PluginTileState.NoSuchKind, true, PluginMark.None)]
    [InlineData(PluginTileState.TooLong, true, PluginMark.None)]
    [InlineData(PluginTileState.Disabled, true, PluginMark.None)]
    [InlineData(PluginTileState.Paused, true, PluginMark.None)]
    [InlineData(PluginTileState.Administrator, true, PluginMark.None)]
    [InlineData(PluginTileState.NoHost, true, PluginMark.None)]
    [InlineData(PluginTileState.Changed, true, PluginMark.Stopped)]
    [InlineData(PluginTileState.Stopped, true, PluginMark.Stopped)]
    public void A_tile_without_a_face_is_a_puzzle_piece_with_its_states_mark(object state, bool isGrey, object mark)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var session = new PluginTileSession(new SpecialIconItem { Name = "One", Kind = Shows });
            session.Show(new PluginTileView(PluginTileState.Running, new PluginFace(Text: "before"), []));
            Assert.True(session.State.IsVisible);
            session.Show(new PluginTileView((PluginTileState)state, null, [], BuildFolder: @"C:\build"));
            var look = session.State.Plugin!;
            Assert.Equal((true, isGrey, (PluginMark)mark, false, false), (look.IsPuzzle, look.IsGrey, look.Mark, look.IsDevelopment, session.State.IsVisible));

            var view = new PluginFaceView { Width = 48, Height = 48, DataContext = new { PluginLook = look, Gauge = session.State, Root = new { IconSize = 48.0, ShowsFaceCaptions = true } } };
            view.Measure(new Size(48, 48));
            view.Arrange(new Rect(0, 0, 48, 48));
            view.UpdateLayout();
            Assert.Equal((Visibility.Visible, mark is PluginMark.Waits, mark is PluginMark.Stopped), (view.Puzzle.Visibility, view.WaitsMark.Visibility == Visibility.Visible, view.StoppedMark.Visibility == Visibility.Visible));
        });
    }

    [Fact]
    public void A_tile_follows_its_plugin_without_being_made_anew_and_keeps_what_is_its_own()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        var tile = world.Add(new SpecialIconItem { Name = "Time", Kind = Words, Settings = { ["style"] = "words" }, NameLook = new TextLook { Bold = true } });
        var other = world.Add(new SpecialIconItem { Name = "Other", Kind = Shows, Settings = { ["do"] = "keys" } });
        var (gauge, otherGauge) = (world.Item(tile).Gauge, world.Item(other).Gauge);
        world.ExpectPuzzle(tile, isGrey: false, PluginMark.None, Strings.Plugin_Starting); // the bar is starting
        world.Begin();
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.None, string.Format(Strings.Plugin_NotHere, SampleId));

        var approval = world.Install(BuiltPlugins.Sample, isApproved: false);
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.Waits, string.Format(Strings.Plugin_Waiting, world.Name(approval)));
        world.Click(tile); // for now only the log
        Assert.Empty(world.Bar.Dialogs.ApprovalsShown);

        world.Hosts.Trust.Approve(approval);
        world.UntilFace(tile);
        world.Until(() => world.Offered(SampleId).SequenceEqual([Words, Starter]), "the kinds are not offered");
        world.Install(BuiltPlugins.Test, isApproved: true);
        world.UntilText(other, "do keys");

        world.Change(local => local.DisabledPlugins = [SampleId]);
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.None, string.Format(Strings.Plugin_Disabled, world.Name(approval)));
        world.Until(() => !world.Offered(SampleId).Any(), "they are still offered");
        Assert.Equal("do keys", world.TextOf(other)); // the other plugin's never went

        world.Change(local => (local.DisabledPlugins, local.PluginsPaused) = (null, true));
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.None, Strings.Plugin_Paused);
        world.Change(local => local.PluginsPaused = null);
        world.UntilFace(tile);

        world.Remove(SampleId);
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.None, string.Format(Strings.Plugin_NotHere, SampleId));
        world.Until(() => !world.Offered(SampleId).Any(), "they are still offered");
        world.UntilText(other, "do keys");

        Assert.Same(gauge, world.Item(tile).Gauge);
        Assert.Same(otherGauge, world.Item(other).Gauge);
        Assert.Equal(("Time", "words", true), (tile.Name, tile.Settings["style"], tile.NameLook!.Bold));
    }

    [Fact]
    public void Each_kind_of_face_is_drawn()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        world.Install(BuiltPlugins.Test, isApproved: true);
        var tiles = new[] { "glyph", "gauge:4 of 10", "gauge:", "picture", "keys" }.ToDictionary(what => what, what => world.Add(new SpecialIconItem { Name = what, Kind = Shows, Settings = { ["do"] = what } }));
        tiles["gauge:"].Settings[PluginTile.GaugeStyleSetting] = "bar";
        world.Begin();
        foreach (var (what, tile) in tiles)
        {
            world.UntilText(tile, $"do {what}");
            world.Click(tile);
        }

        world.Until(() => world.Item(tiles["glyph"]).PluginLook!.HasGlyph && world.Item(tiles["picture"]).PluginLook!.HasPicture && world.Item(tiles["gauge:"]).Gauge!.IsBar && world.Item(tiles["gauge:4 of 10"]).Gauge!.IsRing && world.TextOf(tiles["keys"]) == "None", "not every face came");
        wpf.Invoke(() =>
        {
            world.Window.UpdateLayout();
            var glyph = world.Item(tiles["glyph"]);
            Assert.Equal((false, true), (glyph.ShowsGauge, glyph.ShowsPluginLook));
            Assert.Equal(("▶", "#F5A623"), (glyph.PluginLook!.Glyph!.Text, glyph.PluginLook.Glyph.Color));
            var view = world.ViewOf(tiles["glyph"]);
            Assert.True(view.FaceGlyph.IsVisible);
            Assert.True(view.FaceCaptionText.IsVisible);
            Assert.Equal("Below", view.FaceCaptionText.Text);
            Assert.False(view.Puzzle.IsVisible);
            Assert.False(view.DevelopmentOutline.IsVisible);

            var ring = world.Item(tiles["gauge:4 of 10"]);
            Assert.Equal((true, "4 of 10", 40.0, CommandLevel.Failed), (ring.ShowsGauge, ring.Gauge!.Label, ring.Gauge.Percent!.Value, ring.Gauge.Level));
            Assert.Equal("Inside", world.ViewOf(tiles["gauge:4 of 10"]).FaceCaptionText.Text);
            Assert.True(ring.Gauge.PlainLabelSize < 26); // fitted into the ring

            var bar = world.Item(tiles["gauge:"]);
            Assert.Equal((true, "Inside"), (bar.Gauge!.IsBar, bar.Gauge.Caption));
            Assert.False(world.ViewOf(tiles["gauge:"]).FaceCaptionText.IsVisible); // the bar's own line has it

            var picture = world.ViewOf(tiles["picture"]);
            Assert.False(world.Item(tiles["picture"]).ShowsGauge);
            Assert.True(picture.FacePicture.ActualWidth > 30);
            Assert.True(picture.Scrim.IsVisible);
            Assert.Equal(("12:34", "Over"), (picture.PictureText.Text, picture.PictureCaption.Text));
            var bitmap = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(picture.FacePicture.Source);
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(3, 3, 1, 1), pixel, 4, 0);
            Assert.Equal([0, 0, 200, 255], pixel);

            var text = world.Item(tiles["keys"]);
            Assert.Equal((true, true, false), (text.ShowsGauge, text.Gauge!.IsNumber, world.ViewOf(tiles["keys"]).FaceCaptionText.IsVisible));

            World.Resize(world.Bar, 32); // where a caption could not be read
            world.Window.UpdateLayout();
            Assert.Equal((false, false, true), (view.FaceCaptionText.IsVisible, picture.PictureCaption.IsVisible, picture.PictureText.IsVisible));
        });
    }

    [Fact]
    public void Clicks_wheel_files_texts_and_menu_lines_reach_the_plugin()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        world.Install(BuiltPlugins.Test, isApproved: true);
        var tile = world.Add(new SpecialIconItem { Name = "One", Kind = Shows, Settings = { ["do"] = "keys" } });
        world.Begin();
        world.UntilText(tile, "do keys");
        wpf.Invoke(() =>
        {
            // One right after the other, which for every other icon is one click; the setting for a double click is not theirs.
            var settings = world.Bar.Model.Settings.Clone();
            settings.DoubleClickToLaunch = true;
            world.Bar.ViewModel.ApplySettings(settings);
            var item = world.Item(tile);
            Assert.Equal(LaunchOutcome.Started, world.Bar.ViewModel.ActivateAndReport(item, null, ActivationModifiers.Control));
            Assert.Equal(LaunchOutcome.Started, world.Bar.ViewModel.ActivateAndReport(item, null, ActivationModifiers.Shift | ActivationModifiers.Alt));
        });
        world.UntilText(tile, "Shift, Alt");

        wpf.Invoke(() => Assert.True(world.Handler.Wheel(tile, 0) && world.Handler.Wheel(tile, -2)));
        world.UntilText(tile, "wheel -2");
        wpf.Invoke(() => world.Bar.ViewModel.OpenWith(world.Item(tile), [@"C:\a.txt", @"C:\b.txt"]));
        world.UntilText(tile, @"dropped C:\a.txt C:\b.txt");
        wpf.Invoke(() => world.Bar.ViewModel.DropText(world.Item(tile), "some words"));
        world.UntilText(tile, "text some words");
        wpf.Invoke(() => world.Bar.ViewModel.DropText(world.Item(tile), new string('x', BarDropText.MaxLength + 1)));
        wpf.Invoke(() => world.Bar.ViewModel.OpenWith(world.Item(tile), [.. Enumerable.Repeat(new string('x', 1000), 1100)])); // more than one message holds
        Assert.Equal(["One", "One"], world.Bar.Dialogs.Notices);

        wpf.Invoke(() =>
        {
            var menu = new ContextMenu { Items = { new MenuItem { Header = "Open" }, new MenuItem { Tag = "special-actions-anchor" } } };
            IconGridControl.PopulateSpecialActions(menu, world.Item(tile));
            Assert.Equal(["Test", "", "Open", ""], menu.Items.OfType<Control>().Select(line => (line as MenuItem)?.Header as string ?? string.Empty)); // the plugin's name, and no line of its own
            Assert.IsType<Separator>(menu.Items[1]);
            var own = ((MenuItem)menu.Items[0]!).Items.OfType<MenuItem>().ToList();
            Assert.Equal([("One", true), ("Grey", false)], own.Select(line => ((string)line.Header, line.IsEnabled)));
            own[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        });
        world.UntilText(tile, "menu one");

        world.Change(local => local.PluginsPaused = true);
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.None, Strings.Plugin_Paused);
        wpf.Invoke(() => Assert.Equal((false, false, false, false), (world.Handler.Wheel(tile, 0), world.Handler.AcceptsFileDrops(tile), world.Handler.AcceptsTextDrops(tile), world.Handler.AcceptsPaste(tile))));
    }

    [Fact]
    public void Settings_that_arrived_for_a_kind_that_acts_wait_for_the_approval_of_what_is_shown()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        world.Install(BuiltPlugins.Sample, isApproved: true);
        var tile = world.Add(new SpecialIconItem { Name = "Go", Kind = Starter, Settings = { ["item"] = "Word", ["another"] = "two" } });
        var hidden = world.Add(new SpecialIconItem { Name = "Bad", Kind = Starter, Settings = { ["item"] = "Word\u202Etxt" } });
        world.Begin();
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.Waits, Strings.Plugin_WaitingSettings);
        world.ExpectPuzzle(hidden, isGrey: true, PluginMark.Waits, Strings.Plugin_WaitingSettings);

        world.Click(hidden); // what cannot be shown cannot be approved
        Assert.Empty(world.Bar.Dialogs.ApprovalsShown);
        Assert.Equal(["Bad"], world.Bar.Dialogs.Notices);

        world.Click(tile);
        var shown = Assert.Single(world.Bar.Dialogs.ApprovalsShown);
        Assert.All([SampleId, "starter", "item = \"Word\"", "another = \"two\""], part => Assert.Contains(part, shown, StringComparison.Ordinal));
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.Waits, Strings.Plugin_WaitingSettings);

        // Properties of a tile that waits do not approve it: what arrived is not what was typed here.
        world.Answer = form => true;
        wpf.Invoke(() => world.Bar.ViewModel.EditItem(world.Item(tile)));
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.Waits, Strings.Plugin_WaitingSettings);

        world.Bar.Dialogs.ApprovalAnswer = true;
        world.Click(tile);
        world.UntilFace(tile);
        Assert.Equal("Word", world.Item(tile).PluginLook!.Caption);

        // Typed here on a tile that was approved here: approved with OK, and the secret is this PC's.
        world.Answer = form =>
        {
            Assert.Equal(["item", "code"], form.Rows.Select(row => row.Name));
            ((PluginTextRow)form.Rows[0]).Text = "Excel";
            ((PluginSecretRow)form.Rows[1]).Type("1234");
            return form.CanSave;
        };
        wpf.Invoke(() => world.Bar.ViewModel.EditItem(world.Item(tile)));
        world.Until(() => world.Item(tile).PluginLook!.Caption == "Excel", "the plugin has not the new settings");
        Assert.Equal("1234", world.Hosts.Secrets.Find(SampleId, tile.Id, "code"));
        Assert.DoesNotContain(world.Model(tile).Settings, setting => setting.Key == "code" || setting.Value.Contains("1234", StringComparison.Ordinal));
        Assert.Equal(2, world.Bar.Dialogs.ApprovalsShown.Count);
    }

    [Fact]
    public void A_plugin_removed_while_its_tiles_Properties_are_open_is_given_neither_approval_nor_secret()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        world.Install(BuiltPlugins.Test, isApproved: true);
        var tile = new SpecialIconItem { Name = "One", Kind = Acts, Settings = { ["do"] = "keys" } };
        world.Approve(tile);
        tile = world.Add(tile);
        world.Begin();
        world.UntilText(tile, "do keys");

        world.Answer = form =>
        {
            world.Remove(TestId);
            for (var end = Environment.TickCount64 + 30_000; world.Hosts.Runner.ViewOf(tile.Id).State != PluginTileState.NotInstalled; Thread.Sleep(10))
            {
                Assert.True(Environment.TickCount64 < end, "it is still here");
            }

            ((PluginTextRow)form.Rows[0]).Text = "name";
            ((PluginSecretRow)form.Rows[1]).Type("1234");
            return true;
        };
        wpf.Invoke(() => world.Bar.ViewModel.EditItem(world.Item(tile)));
        Assert.Equal("name", world.Model(tile).Settings["do"]); // what was typed is not lost
        Assert.False(world.TileTrust.IsApproved(PluginTile.Parse(Acts)!.HashOf(world.Model(tile).Settings, null)!));
        Assert.Null(world.Hosts.Secrets.Find(TestId, tile.Id, "key"));
        world.ExpectPuzzle(tile, isGrey: true, PluginMark.None, string.Format(Strings.Plugin_NotHere, TestId));

        // And now they show the settings as they are.
        world.Answer = form =>
        {
            Assert.Equal((false, true, "do = name"), (form.HasForm, form.ShowsRaw, form.RawSettings));
            return false;
        };
        wpf.Invoke(() => world.Bar.ViewModel.EditItem(world.Item(tile)));
    }

    /// <summary>Through the grid's own handlers, as Windows calls them (review 91 M4).</summary>
    [Fact]
    public void What_a_kind_does_not_take_stays_the_bars()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        world.Install(BuiltPlugins.Test, isApproved: true);
        var takes = world.Add(new SpecialIconItem { Name = "Takes", Kind = Shows, Settings = { ["do"] = "keys" } });
        var not = world.Add(new SpecialIconItem { Name = "Not", Kind = "plugin:com.example.test/plain", Settings = { ["do"] = "keys" } });
        world.Begin();
        world.UntilText(takes, "do keys");
        world.UntilText(not, "do keys");

        wpf.Invoke(() => Assert.Equal((true, false), (Turn(takes, 120), Turn(not, 120))));
        world.UntilText(takes, "wheel 1");

        var text = new DataObject(DataFormats.UnicodeText, "some words");
        wpf.Invoke(() => Assert.Equal((DragDropEffects.Copy, DragDropEffects.None), (Drop(takes, text), Drop(not, text))));
        world.UntilText(takes, "text some words");

        var link = new DataObject(DataFormats.UnicodeText, "https://example.com/a");
        link.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes("https://example.com/a\0")));
        wpf.Invoke(() => Drop(takes, link)); // a text, no file
        world.UntilText(takes, "text https://example.com/a");

        var file = Path.Combine(world.Folder, "one.txt");
        File.WriteAllText(file, "one");
        var files = new DataObject(DataFormats.FileDrop, new[] { file });
        wpf.Invoke(() => Drop(takes, files));
        world.UntilText(takes, $"dropped {file}");
        wpf.Invoke(() => Drop(not, files)); // as on any special icon: it comes onto the bar
        world.Until(() => world.Bar.ViewModel.RootItems.Items.Any(item => item.Model is ShortcutItem), "the file is not on the bar");

        wpf.Invoke(() =>
        {
            Clipboard.SetText("pasted");
            Assert.Equal((true, false), (Paste(takes), Paste(not)));
            Clipboard.Clear();
            Assert.False(Paste(takes)); // nothing it takes
        });
        world.UntilText(takes, "text pasted");
        Assert.Equal("do keys", world.TextOf(not));

        bool Turn(SpecialIconItem tile, int delta)
        {
            var turn = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            world.ViewOf(tile).RaiseEvent(turn);
            return turn.Handled;
        }

        DragDropEffects Drop(SpecialIconItem tile, IDataObject data)
        {
            world.Window.UpdateLayout();
            var view = world.ViewOf(tile);
            var surface = World.Descendants(world.Window).OfType<FrameworkElement>().First(element => element.AllowDrop && element is not Window);
            var at = view.TransformToAncestor(surface).Transform(new Point(view.ActualWidth / 2, view.ActualHeight / 2));
            var made = (DragEventArgs)typeof(DragEventArgs).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Single()
                .Invoke([data, DragDropKeyStates.LeftMouseButton, DragDropEffects.All, surface, at]);
            made.RoutedEvent = DragDrop.DragOverEvent;
            surface.RaiseEvent(made);
            var effects = made.Effects;
            made.Handled = false;
            made.RoutedEvent = DragDrop.DropEvent;
            surface.RaiseEvent(made);
            return effects;
        }

        bool Paste(SpecialIconItem tile)
        {
            var icon = World.Ancestors(world.ViewOf(tile)).OfType<ButtonBase>().First();
            var keys = new byte[256];
            keys[0x11] = keys[0xA2] = 0x80; // Ctrl, as this thread sees it
            Assert.True(SetKeyboardState(keys));
            try
            {
                var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(icon)!, Environment.TickCount, System.Windows.Input.Key.V) { RoutedEvent = UIElement.KeyDownEvent };
                icon.RaiseEvent(key);
                return key.Handled;
            }
            finally
            {
                SetKeyboardState(new byte[256]);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetKeyboardState(byte[] keys);

    [Fact]
    public void Nothing_of_an_edit_is_kept_when_it_is_cancelled_or_the_bar_was_replaced_meanwhile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        world.Install(BuiltPlugins.Test, isApproved: true);
        var tile = new SpecialIconItem { Name = "One", Kind = Acts, Settings = { ["do"] = "keys" } };
        world.Approve(tile);
        tile = world.Add(tile);
        world.Hosts.Secrets.Keep(TestId, tile.Id, "key", "before");
        world.Begin();
        world.UntilText(tile, "do keys");
        var typed = PluginTile.Parse(Acts)!.HashOf(new Dictionary<string, string> { ["do"] = "name" }, null)!;

        world.Answer = form =>
        {
            Type(form);
            return false; // Cancel
        };
        wpf.Invoke(() => world.Bar.ViewModel.EditItem(world.Item(tile)));
        ExpectNothing();

        world.Answer = form =>
        {
            Type(form);
            world.Bar.ViewModel.ReplaceLayout(world.Bar.ViewModel.ExportLayout()); // a copy from sync
            return true;
        };
        wpf.Invoke(() => world.Bar.ViewModel.EditItem(world.Item(tile)));
        ExpectNothing();
        world.UntilText(tile, "do keys");

        // There is no undo of an edit: the settings of before are typed again, and were approved.
        foreach (var what in new[] { "name", "keys", "name" })
        {
            world.Answer = form =>
            {
                ((PluginTextRow)form.Rows[0]).Text = what;
                return true;
            };
            wpf.Invoke(() => world.Bar.ViewModel.EditItem(world.Item(tile)));
            world.UntilText(tile, $"do {what}");
        }

        Assert.Empty(world.Bar.Dialogs.ApprovalsShown);

        world.Answer = form =>
        {
            ((PluginSecretRow)form.Rows[1]).Forget();
            return true;
        };
        wpf.Invoke(() => world.Bar.ViewModel.EditItem(world.Item(tile)));
        Assert.Null(world.Hosts.Secrets.Find(TestId, tile.Id, "key"));

        static void Type(PluginTileViewModel form)
        {
            ((PluginTextRow)form.Rows[0]).Text = "name";
            ((PluginSecretRow)form.Rows[1]).Type("after");
        }

        void ExpectNothing()
        {
            Assert.Equal("keys", world.Model(tile).Settings["do"]);
            Assert.Equal("before", world.Hosts.Secrets.Find(TestId, tile.Id, "key"));
            Assert.False(world.TileTrust.IsApproved(typed));
        }
    }

    [Fact]
    public void The_plugin_is_named_wherever_its_tile_is_told_of()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        world.Install(BuiltPlugins.Test, isApproved: true);
        var tile = world.Add(new SpecialIconItem { Name = "One", Kind = Shows, Settings = { ["do"] = "gauge:4 of 10" } });
        var gone = world.Add(new SpecialIconItem { Name = "Gone", Kind = Words });
        world.Begin();
        world.UntilText(tile, "do gauge:4 of 10");
        world.Click(tile);
        world.Until(() => world.Item(tile).Gauge!.IsRing, "no gauge");
        wpf.Invoke(() =>
        {
            var toolTip = world.Item(tile).ToolTipText.Split('\n');
            Assert.Equal(["One", "1", "2", "3", "4", "5", "6", string.Format(Strings.Plugin_ToolTipName, "Test")], toolTip); // the plugin gave more
            Assert.Equal(["One", "4 of 10", "Inside", "40%", .. toolTip[1..]], world.Item(tile).HelpText.Split('\n'));
            Assert.Equal(string.Format(Strings.Plugin_KindName, "Shows", "Test"), world.Handler.KindNameOf(tile));
            Assert.Equal(Strings.Plugin_Name, world.Handler.KindNameOf(gone));
        });
    }

    [Fact]
    public void A_face_is_one_change_and_no_colour_is_more_than_its_alpha()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var session = new PluginTileSession(new SpecialIconItem { Name = "One", Kind = Shows });
            var changes = 0;
            session.State.PropertyChanged += (_, _) => changes++;
            session.State.Plugin!.PropertyChanged += (_, _) => changes++;
            Show(new PluginFace(Text: "4", Caption: "Of", Gauge: 0.4));
            Assert.Equal(2, changes); // the gauge's, and what is drawn beside it
            Assert.Equal((CommandLevel.Ok, false), (session.State.Level!.Value, session.State.IsNeutral)); // the CPU ring's green
            Show(new PluginFace(Text: "4"));
            Assert.Equal((4, true), (changes, session.State.IsNeutral)); // a text has the theme's colour

            Show(new PluginFace(Width: 2, Height: 1) { Pixels = new byte[] { 255, 100, 50, 60, 10, 20, 30, 255 } });
            Assert.Equal([60, 60, 50, 60, 10, 20, 30, 255], Pixels(2, 1));
            var first = session.State.Plugin.Picture;
            Show(new PluginFace(Width: 2, Height: 1) { Pixels = new byte[8] });
            Assert.Same(first, session.State.Plugin.Picture);
            Show(new PluginFace(Width: 1, Height: 2) { Pixels = new byte[] { 1, 2, 3, 255, 4, 5, 6, 255 } });
            Assert.Equal([1, 2, 3, 255, 4, 5, 6, 255], Pixels(1, 2));

            void Show(PluginFace face) => session.Show(new PluginTileView(PluginTileState.Running, face, []));

            byte[] Pixels(int width, int height)
            {
                var pixels = new byte[width * height * 4];
                ((System.Windows.Media.Imaging.BitmapSource)session.State.Plugin!.Picture!).CopyPixels(pixels, width * 4, 0);
                return pixels;
            }
        });
    }

    [Fact]
    public void A_catalog_that_cannot_be_read_offers_nothing_and_the_next_change_looks_again()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        var catalog = world.Hosts.Catalog;
        var asked = 0;
        world.Hosts.Catalog = () =>
        {
            Interlocked.Increment(ref asked);
            throw new InvalidOperationException("broken");
        };
        world.Install(BuiltPlugins.Test, isApproved: true);
        world.Begin();
        world.Until(() => Volatile.Read(ref asked) > 0, "it was not read");
        world.Settle();
        Assert.Empty(world.Hosts.Offers);
        world.Hosts.Catalog = catalog;
        world.Change(local => local.DisabledPlugins = ["com.example.other"]);
        world.Until(() => world.Offered(TestId).Count() == 3, "the kinds are not offered");
    }

    [Fact]
    public void In_development_the_live_face_has_an_outline_and_a_new_tile_is_there_at_once()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        var folder = world.CopyOf(BuiltPlugins.Sample);
        world.Hosts.Trust.ApproveFolder(folder, SampleId, new PluginFolderRules(new PluginDrives(), []));
        world.Change(local => local.PluginBuildFolders = [folder]);
        world.Begin();
        world.Until(() => world.Offered(SampleId).SequenceEqual([Words, Starter]), "the kinds are not offered");

        // The kind that acts too: nobody else's settings are in it.
        wpf.Invoke(() => world.Hosts.Offers.ToList().ForEach(offer => world.Bar.ViewModel.AddSpecialIcon(new PluginKindHandler(world.Handler, offer), world.Bar.ViewModel.RootItems, int.MaxValue)));
        var tiles = world.Bar.Model.Items.OfType<SpecialIconItem>().ToList();
        Assert.Equal([Words, Starter], tiles.Select(tile => tile.Kind));
        tiles.ForEach(tile => world.UntilFace(tile));
        wpf.Invoke(() =>
        {
            world.Window.UpdateLayout();
            Assert.All(tiles, tile => Assert.True(world.ViewOf(tile).DevelopmentOutline.IsVisible));
            Assert.EndsWith(Strings.Plugin_Development, world.Item(tiles[0]).ToolTipText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void A_flood_of_faces_does_not_hold_up_the_bar()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        world.Install(BuiltPlugins.Test, isApproved: true);
        var tile = world.Add(new SpecialIconItem { Name = "One", Kind = Shows, Settings = { ["do"] = "flood:3000" } });
        world.Begin();
        world.UntilText(tile, "do flood:3000");
        var quiet = Frames(TimeSpan.FromSeconds(1));
        world.Click(tile);
        world.Until(() => world.TextOf(tile)?.StartsWith("flood", StringComparison.Ordinal) == true, "no flood");
        var flooded = Frames(TimeSpan.FromSeconds(2));
        output.WriteLine($"the bar's thread was free after: quiet {quiet.Middle:0.00} ms, 95 % {quiet.Most:0.00} ms, longest {quiet.Longest:0.00} ms; flooded {flooded.Middle:0.00} ms, 95 % {flooded.Most:0.00} ms, longest {flooded.Longest:0.00} ms");
        Assert.True(flooded.Most < 33, $"{flooded.Most} ms"); // two frames at 60 a second
        world.UntilText(tile, "over");

        (double Middle, double Most, double Longest) Frames(TimeSpan time)
        {
            var taken = new List<double>();
            for (var all = Stopwatch.StartNew(); all.Elapsed < time; Thread.Sleep(5))
            {
                var one = Stopwatch.StartNew();
                wpf.Settle(DispatcherPriority.Render); // after what is to be laid out and drawn now
                taken.Add(one.Elapsed.TotalMilliseconds);
            }

            taken.Sort();
            return (taken[taken.Count / 2], taken[taken.Count * 95 / 100], taken[^1]);
        }
    }

    [Fact]
    public void Sixty_four_tiles_share_one_host()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var world = new World(wpf);
        world.Install(BuiltPlugins.Sample, isApproved: true);
        var tiles = Enumerable.Range(0, 64).Select(i => world.Add(new SpecialIconItem { Name = $"Tile {i}", Kind = Words, Settings = { ["style"] = i % 2 == 0 ? "digits" : "words", ["caption"] = $"{i}" } })).ToList();
        var clock = Stopwatch.StartNew();
        world.Begin();
        tiles.ForEach(tile => world.UntilFace(tile));
        output.WriteLine($"64 tiles had their faces after {clock.ElapsedMilliseconds} ms");
        Assert.Equal(Enumerable.Range(0, 64).Select(i => $"{i}"), tiles.Select(tile => world.Item(tile).PluginLook!.Caption));
        Assert.Equal([SampleId], world.Hosts.Runner.Runs.Keys);
    }

    [Fact]
    public void A_bar_without_plugins_tiles_runs_none_of_it()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var first = new World(wpf); // what is compiled once is not counted below
        first.Begin();
        using var world = new World(wpf);
        world.Bar.Model.Add(new ShortcutItem { Name = "Editor", Location = @"C:\Tools\editor.exe" });
        var clock = Stopwatch.StartNew();
        world.Begin();
        var taken = clock.Elapsed;
        world.Settle();
        output.WriteLine($"the start gave {taken.TotalMilliseconds:0.00} ms to plugins");
        Assert.True(taken < TimeSpan.FromMilliseconds(50), $"{taken.TotalMilliseconds} ms");
        Assert.Empty(world.Hosts.Runner.Runs);
        Assert.Empty(world.Hosts.Offers);
        Assert.False(Directory.Exists(world.Hosts.Store.Root));
        Assert.False(Directory.Exists(Path.Combine(world.Folder, PluginRunner.DataName)));
        wpf.Invoke(() => Assert.Empty(World.Descendants(world.Window).OfType<PluginFaceView>()));
    }

    /// <summary>The Debug build's switch to look at tiles before the window 插件 exists is not in what is released.</summary>
    [Fact]
    public void The_developers_switch_is_in_no_Release_build()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

#if DEBUG
        const bool isThere = true;
#else
        const bool isThere = false;
#endif
        var program = typeof(PluginHosts).Assembly;
        Assert.Equal(isThere, program.GetType("DesktopIconGrid.Services.PluginDevelopment") is not null);
        Assert.Equal(isThere, File.ReadAllBytes(program.Location).AsSpan().IndexOf(Encoding.Unicode.GetBytes("--plugin-dev")) >= 0);
        Assert.Equal(isThere, File.ReadAllBytes(program.Location).AsSpan().IndexOf(Encoding.Unicode.GetBytes("（開發）")) >= 0);
    }

    /// <summary>A bar in a window on the WPF thread, with its plugins. Its members are called from the test's thread, unless they say else.</summary>
    private sealed class World : IDisposable
    {
        private readonly WpfThread _wpf;

        public World(WpfThread wpf)
        {
            _wpf = wpf;
            Folder = Directory.CreateTempSubdirectory("dig-tiles-").FullName;
            (PluginTileHandler, TestBar, PluginHosts, Window)? made = null;
            wpf.Invoke(() =>
            {
                TestBar? bar = null;
                var handler = new PluginTileHandler(() => null, Dispatcher.CurrentDispatcher)
                {
                    AskApproval = (title, intro, details, button) => bar!.Dialogs.ConfirmApproval(title, intro, details, button),
                    Notify = (title, text) => bar!.Dialogs.Inform(title, text),
                    ShowWindow = viewModel => Answer(viewModel),
                };
                bar = new TestBar(Folder, new LauncherModel(), forPlugins: handler);
                Resize(bar, 48); // at which captions are drawn
                var settings = new Core.Sync.SyncSettings();
                var auth = new Core.Sync.GoogleAuthorization(new HttpClient(), new Core.Sync.InMemoryTokenStore(), () => settings.Credentials, _ => Task.CompletedTask);
                var sync = new Core.Sync.SyncService(auth, new SyncWindowStates.EmptyDrive(), settings, () => { });
                var hosts = new PluginHosts(bar.ViewModel, sync, TileTrust, (_, _) => { }, Dispatcher.CurrentDispatcher, Folder, Path.Combine(AppContext.BaseDirectory, "DesktopIconGrid.exe"), isAdministrator: false);
                handler.Use(hosts);
                var window = new Window { Width = 700, Height = 700, Content = new IconGridControl { DataContext = bar.ViewModel.RootItems } };
                window.Show();
                made = (handler, bar, hosts, window);
            });
            (Handler, Bar, Hosts, Window) = made!.Value;
        }

        public string Folder { get; }

        public CommandTrust TileTrust { get; } = new(null);

        public PluginTileHandler Handler { get; }

        public TestBar Bar { get; }

        public PluginHosts Hosts { get; }

        public Window Window { get; }

        /// <summary>What the user does with the next Properties; on the WPF thread.</summary>
        public Func<PluginTileViewModel, bool> Answer { get; set; } = _ => false;

        public static IEnumerable<DependencyObject> Descendants(DependencyObject root) =>
            Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root)).Select(i => VisualTreeHelper.GetChild(root, i)).SelectMany(child => Descendants(child).Prepend(child));

        /// <summary>On the WPF thread.</summary>
        public static void Resize(TestBar bar, int iconSize)
        {
            var settings = bar.Model.Settings.Clone();
            settings.IconSize = iconSize;
            bar.ViewModel.ApplySettings(settings);
        }

        public static IEnumerable<DependencyObject> Ancestors(DependencyObject element)
        {
            for (var node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
            {
                yield return node;
            }
        }

        public void Begin() => _wpf.Invoke(Hosts.Begin);

        public void Settle() => _wpf.Settle();

        public SpecialIconItem Add(SpecialIconItem tile)
        {
            _wpf.Invoke(() =>
            {
                Bar.Model.Add(tile);
                Bar.ViewModel.RootItems.Sync();
            });
            return tile;
        }

        public PluginApproval Install(string build, bool isApproved)
        {
            var file = Path.Combine(Folder, Guid.NewGuid().ToString("N") + PluginPackage.Extension);
            PluginPacker.Pack(build, file);
            using var package = PluginPackage.Open(file);
            var approval = Hosts.Store.Install(package).Approval;
            if (isApproved)
            {
                Hosts.Trust.Approve(approval);
            }

            Hosts.Runner.Refresh();
            return approval;
        }

        public string Name(PluginApproval approval) => PluginCatalog.Known(Hosts.Store, Hosts.Trust).First(plugin => plugin.Place.Id == approval.Id).Manifest.Name.For(System.Globalization.CultureInfo.CurrentUICulture);

        /// <summary>As the window 插件 will: its approvals, then its host, then its files. On any thread.</summary>
        public void Remove(string id)
        {
            Hosts.Trust.RemovePlugin(id, TileTrust);
            Hosts.Runner.Refresh();
            for (var end = Environment.TickCount64 + 30_000; !Hosts.Store.Remove(id) || Hosts.Store.List().Any(plugin => plugin.Id == id); Thread.Sleep(50))
            {
                Assert.True(Environment.TickCount64 < end, "its files are still in use");
            }

            Hosts.Runner.Refresh();
        }

        public string CopyOf(string build)
        {
            var target = Directory.CreateDirectory(Path.Combine(Folder, "build")).FullName;
            foreach (var file in Directory.GetFiles(build, "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(target, Path.GetRelativePath(build, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }

            return target;
        }

        public void Approve(SpecialIconItem tile) => TileTrust.ApprovePluginTile(PluginTile.Parse(tile.Kind)!.HashOf(tile.Settings, null)!, PluginTile.Parse(tile.Kind)!.Id);

        public void Change(Action<LocalSettings> change) => _wpf.Invoke(() =>
        {
            var local = Bar.ViewModel.Local.Clone();
            change(local);
            Bar.ViewModel.ApplyLocalSettings(local);
        });

        public IEnumerable<string> Offered(string id) => Hosts.Offers.Where(offer => offer.Manifest.Id == id).Select(offer => offer.Tile.ToString());

        public void Click(SpecialIconItem tile) => _wpf.Invoke(() => Bar.ViewModel.ActivateAndReport(Item(tile), null, ActivationModifiers.None));

        public ItemViewModel Item(SpecialIconItem tile) => Bar.ViewModel.RootItems.Items.Single(item => item.Id == tile.Id);

        /// <summary>The item as it is now: an edit puts another in its place.</summary>
        public SpecialIconItem Model(SpecialIconItem tile) => (SpecialIconItem)Item(tile).Model;

        /// <summary>On the WPF thread.</summary>
        public PluginFaceView ViewOf(SpecialIconItem tile) => Descendants(Window).OfType<PluginFaceView>().Single(view => view.DataContext is ItemViewModel item && item.Id == tile.Id);

        public string? TextOf(SpecialIconItem tile) => Item(tile) is { ShowsGauge: true } item ? item.Gauge!.LabelText?.Replace('\n', ' ') : null;

        public void UntilText(SpecialIconItem tile, string text) => Until(() => TextOf(tile) == text, $"no {text}");

        public void UntilFace(SpecialIconItem tile) => Until(() => Item(tile).PluginLook is { IsPuzzle: false }, $"{tile.Name} has no face");

        public void ExpectPuzzle(SpecialIconItem tile, bool isGrey, PluginMark mark, string toolTip) => Until(
            () => Item(tile) is { ShowsGauge: false, ShowsImage: false, PluginLook: { IsPuzzle: true } look } item && look.IsGrey == isGrey && look.Mark == mark && item.ToolTipText == $"{item.Name}\n{toolTip}",
            $"{tile.Name} does not say: {toolTip}");

        public void Until(Func<bool> isSo, string what)
        {
            for (var end = Environment.TickCount64 + 30_000; ; Thread.Sleep(10))
            {
                var isNow = false;
                _wpf.Invoke(() => isNow = isSo());
                if (isNow)
                {
                    return;
                }

                Assert.True(Environment.TickCount64 < end, what);
                _wpf.Settle();
            }
        }

        public void Dispose()
        {
            _wpf.Invoke(() =>
            {
                Window.Close();
                Hosts.Dispose();
                Bar.Dispose();
            });
            try
            {
                Directory.Delete(Folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the machine is thrown away
            }
        }
    }
}
