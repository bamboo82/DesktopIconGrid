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

            var items = hosts.ItemsAsync();
            Until(() => items.IsCompleted);
            Assert.Equal(["Editor shortcut", "Second special"], Of(items).Select(item => $"{item.Name} {item.Kind}"));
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
