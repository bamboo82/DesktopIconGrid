using System.IO;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using DesktopIconGrid.Core;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.Plugins.Hosting;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Tests.Plugins.Hosting;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.App.Tests;

/// <summary>The bar's end of its plugins (0.21.0 plan 56): what happens on a bar reaches a real host, and what a plugin asks is done on the bar.</summary>
[Collection("This device")]
public sealed class PluginHostsTests
{
    [Fact]
    public void What_happens_on_the_bar_reaches_the_plugin_and_back()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WithBar(isAdministrator: false, (bar, hosts, notices) =>
        {
            var editor = new ShortcutItem { Name = "Editor", Location = @"C:\Tools\editor.exe" };
            bar.Model.Add(editor);
            var tile = new SpecialIconItem { Name = "First", Kind = "plugin:com.example.test/shows", Settings = { ["do"] = "name" } };
            bar.Model.Add(tile);
            hosts.Begin();
            Until(() => TextOf(hosts, tile) == "do name");
            Assert.True(hosts.Runner.Click(tile.Id));
            Until(() => TextOf(hosts, tile) == $"First {hosts.PictureSize}");

            Assert.True(bar.ViewModel.RenameItem(tile.Id, "Second"));
            Until(() => TextOf(hosts, tile) == "do name");
            hosts.Runner.Click(tile.Id);
            Until(() => TextOf(hosts, tile) == $"Second {hosts.PictureSize}");

            var before = hosts.PictureSize;
            bar.ViewModel.IconScale = 2;
            Assert.Equal(before * 2, hosts.PictureSize);
            hosts.Runner.Click(tile.Id);
            Until(() => TextOf(hosts, tile) == $"Second {Math.Min(before * 2, 256)}");

            var local = bar.ViewModel.Local.Clone();
            local.PluginsPaused = true;
            bar.ViewModel.ApplyLocalSettings(local);
            Until(() => hosts.Runner.ViewOf(tile.Id).State == PluginTileState.Paused);
            local = bar.ViewModel.Local.Clone();
            local.PluginsPaused = null;
            bar.ViewModel.ApplyLocalSettings(local);
            Until(() => TextOf(hosts, tile) == "do name");

            Assert.Equal(["Editor shortcut", "Second special"], hosts.Items.Select(item => $"{item.Name} {item.Kind}"));
            var started = hosts.LaunchAsync(editor.Id);
            var other = hosts.LaunchAsync(tile.Id);
            Until(() => started.IsCompleted && other.IsCompleted);
            Assert.Equal((true, false), (Of(started), Of(other)));
            Assert.Equal(@"C:\Tools\editor.exe", Assert.Single(bar.Launches).Location);

            hosts.Notify(PluginManifest.Parse(File.ReadAllBytes(Path.Combine(BuiltPlugins.Test, PluginManifest.FileName))), "Title", "Text");
            Until(() => notices.Count > 0);
            Assert.EndsWith(": Title|Text", Assert.Single(notices), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void An_administrators_bar_starts_no_plugin()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WithBar(isAdministrator: true, (bar, hosts, _) =>
        {
            var tile = new SpecialIconItem { Name = "First", Kind = "plugin:com.example.test/shows" };
            bar.Model.Add(tile);
            hosts.Begin();
            Until(() => hosts.Runner.ViewOf(tile.Id).State == PluginTileState.Administrator);
        });
    }

    [Fact]
    public void What_a_plugin_has_opened_is_opened_as_by_a_double_click()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WithBar(isAdministrator: false, (bar, hosts, _) =>
        {
            var folder = Directory.CreateTempSubdirectory("dig open 開啟 ").FullName;
            try
            {
                var script = Path.Combine(folder, "a b.cmd");
                File.WriteAllText(script, "@echo done>made.txt\r\n@exit");
                var opened = hosts.OpenAsync(script);
                var missing = hosts.OpenAsync(Path.Combine(folder, "not there.txt"));
                Until(() => opened.IsCompleted && missing.IsCompleted);
                Assert.Equal((true, false), (Of(opened), Of(missing)));
                Until(() => File.Exists(Path.Combine(folder, "made.txt"))); // and its own folder was the one it began in
            }
            finally
            {
                Thread.Sleep(300);
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // the machine is thrown away
                }
            }
        });
    }

    [Fact]
    public void A_removed_tiles_secrets_go_when_nothing_brings_it_back()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WithBar(isAdministrator: false, (bar, hosts, _) =>
        {
            var before = ViewModels.LauncherViewModel.UndoWindow;
            ViewModels.LauncherViewModel.UndoWindow = TimeSpan.FromMilliseconds(700);
            try
            {
                SpecialIconItem Tile(string name) => new() { Name = name, Kind = "plugin:com.example.test/shows", Settings = { ["do"] = "keys" } };
                var (one, two, group) = (Tile("One"), Tile("Two"), new GroupItem { Name = "Group" });
                bar.Model.Add(one);
                bar.Model.Add(two);
                bar.Model.Add(group);
                bar.ViewModel.RootItems.Sync();
                bool Has(SpecialIconItem tile) => hosts.Secrets.Find("com.example.test", tile.Id, "key", "s") is not null;
                hosts.Secrets.Keep("com.example.test", one.Id, "key", "first", "s");
                hosts.Secrets.Keep("com.example.test", two.Id, "key", "second", "s");
                hosts.Secrets.Keep("com.example.test", Guid.NewGuid(), "key", "of a tile that is not here", "s");
                hosts.Begin();
                Assert.Equal(2, File.ReadAllText(Path.Combine(hosts.Store.Root, "..", PluginSecrets.FileName)).Split("com.example.test/").Length - 1);

                bar.ViewModel.RemoveItem(bar.ViewModel.RootItems.Items.Single(item => item.Id == one.Id));
                Pump(200);
                Assert.True(Has(one)); // it can be undone
                bar.ViewModel.UndoRemove();
                Pump(900);
                Assert.True(Has(one));

                bar.ViewModel.RemoveItem(bar.ViewModel.RootItems.Items.Single(item => item.Id == one.Id));
                Until(() => !Has(one));
                Assert.True(Has(two));
                bar.Model.MoveIntoGroup(two.Id, group);
                Assert.True(bar.ViewModel.RenameItem(two.Id, "Moved")); // saves it
                Pump(200);
                Assert.True(Has(two));
            }
            finally
            {
                ViewModels.LauncherViewModel.UndoWindow = before;
            }
        });
    }

    [Theory]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe", false)]
    [InlineData(@"C:\Tools\DesktopIconGrid.exe", true)]
    [InlineData(@"C:\Tools\my bar.exe", true)]
    [InlineData(null, false)]
    public void Only_the_bars_own_exe_is_a_host(string? process, bool isHost)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(isHost ? process : null, PluginHosts.HostProgram(process));
    }

    private static void Pump(int milliseconds)
    {
        var end = Environment.TickCount64 + milliseconds;
        Until(() => Environment.TickCount64 >= end);
    }

    private static string? TextOf(PluginHosts hosts, SpecialIconItem tile) => hosts.Runner.ViewOf(tile.Id).Face?.Text;

    private static T Of<T>(Task<T> task) => task.GetAwaiter().GetResult();

    /// <summary>Lets the bar's thread work until this is so.</summary>
    private static void Until(Func<bool> isSo)
    {
        for (var end = Environment.TickCount64 + 30_000; !isSo();)
        {
            Assert.True(Environment.TickCount64 < end, "it did not happen");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(10);
        }
    }

    private static void WithBar(bool isAdministrator, Action<Bar, PluginHosts, List<string>> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var folder = Directory.CreateTempSubdirectory("dig-plugins-").FullName;
            try
            {
                var launcher = new RecordingLauncher();
                using var bar = new TestBar(folder, new LauncherModel(), launcher);
                var settings = new Core.Sync.SyncSettings();
                var auth = new Core.Sync.GoogleAuthorization(new HttpClient(), new Core.Sync.InMemoryTokenStore(), () => settings.Credentials, _ => Task.CompletedTask);
                var sync = new Core.Sync.SyncService(auth, new SyncWindowStates.EmptyDrive(), settings, () => { });
                var notices = new List<string>();
                using var hosts = new PluginHosts(bar.ViewModel, sync, new CommandTrust(null), (title, text) => notices.Add($"{title}|{text}"), Dispatcher.CurrentDispatcher, folder, Path.Combine(AppContext.BaseDirectory, "DesktopIconGrid.exe"), isAdministrator);
                var file = Path.Combine(folder, "one" + PluginPackage.Extension);
                PluginPacker.Pack(BuiltPlugins.Test, file);
                using (var package = PluginPackage.Open(file))
                {
                    hosts.Trust.Approve(hosts.Store.Install(package).Approval);
                }

                test(new Bar(bar.Model, bar.ViewModel, launcher.Launches), hosts, notices);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // the machine is thrown away
                }

                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed record Bar(LauncherModel Model, ViewModels.LauncherViewModel ViewModel, List<(string Location, bool AsAdministrator)> Launches);
}
