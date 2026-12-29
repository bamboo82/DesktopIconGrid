using System.IO;
using System.Windows;
using System.Windows.Threading;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Drives.Elevated;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Sync;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>A drive list in a temporary folder over a pretended Windows, for the drive mapping window's tests (made on the WPF thread).</summary>
internal sealed class DriveScene : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-drives-").FullName;

    public DriveScene()
    {
        Accounts = new ProtectedAccountMemory(Path.Combine(_folder, ProtectedAccountMemory.FileName), new Reversed());
        Drives = new DriveService(new DriveMappings(Path.Combine(_folder, DriveMappings.FileName), () => "pc"), new DriveDesk(Maker), Accounts, Notices.Add, Dispatcher.CurrentDispatcher, new DriveRetries(afterChange: TimeSpan.FromMilliseconds(20)));
        Drives.Load();
    }

    /// <summary>Gives the list the option for programs run as administrator (plan 53), over a pretended helper.</summary>
    public PretendHelper WithHelper(AdminAccount account = AdminAccount.Administrator, ElevatedTaskKind task = ElevatedTaskKind.None)
    {
        var helper = new PretendHelper(this) { Account = account, Task = task };
        Drives.ForAdministrators = new AdminDrives(Drives, helper, Dispatcher.CurrentDispatcher, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(20));
        return helper;
    }

    public PretendWindows Maker { get; } = new();

    public ProtectedAccountMemory Accounts { get; }

    public List<Notice> Notices { get; } = [];

    public DriveService Drives { get; }

    public string ListText => File.ReadAllText(Path.Combine(_folder, DriveMappings.FileName));

    public static DriveMapping Share(char letter, string label = "") => DriveMapping.Make(letter, @"\\10.66.1.168\d$\CG", label, "admin")!;

    public static DriveMapping Folder(char letter) => DriveMapping.Make(letter, @"D:\Work\" + letter)!;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Runs the WPF thread until <paramref name="task"/> ended, at most 10 s, and lets its last changes through.</summary>
    public static void Settle(Task task)
    {
        var frame = new DispatcherFrame();
        var dispatcher = Dispatcher.CurrentDispatcher;
        Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))).ContinueWith(_ => dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false), TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        Assert.True(task.IsCompleted, "not done in 10 s");
        task.GetAwaiter().GetResult();
    }

    /// <summary>A task that does what the real helper's rules do, over letters of its own.</summary>
    internal sealed class PretendHelper(DriveScene scene) : IAdminHelper
    {
        private ElevatedState _state = ElevatedState.Empty;

        public AdminAccount Account { get; init; }

        public ElevatedTaskKind Task { get; set; }

        public PretendWindows Maker { get; } = new();

        public bool HasProgram { get; init; } = true;

        public bool HasOwnSignIn { get; init; }

        public string? ElevatedSession { get; set; } = "0:2";

        public bool Answers { get; set; } = true;

        public ElevatedExit? Exit { get; set; } = ElevatedExit.Done;

        public int Starts { get; private set; }

        public ElevatedTaskCheck Check() => new(Task, Task == ElevatedTaskKind.None ? null : "0.19.0");

        public bool Start()
        {
            Assert.True(Task is ElevatedTaskKind.Current or ElevatedTaskKind.OtherVersion, "a changed task is never started");
            Starts++;
            if (Answers)
            {
                var list = new DriveMappings(Path.Combine(scene._folder, DriveMappings.FileName), () => "pc").Load();
                _state = new ElevatedRun(Maker, _ => null, _ => true, _ => { }).Run(list, _state) with { Session = "0:2", Finished = _state.Finished + 1 };
            }

            return true;
        }

        public ElevatedState ReadState() => _state;

        public Task<ElevatedExit?> RegisterAsync() => Ended(ElevatedTaskKind.Current);

        public Task<ElevatedExit?> UnregisterAsync() => Ended(ElevatedTaskKind.None);

        private Task<ElevatedExit?> Ended(ElevatedTaskKind then)
        {
            Task = Exit == ElevatedExit.Done ? then : Task;
            return System.Threading.Tasks.Task.FromResult(Exit);
        }
    }

    internal sealed class PretendWindows : IDriveMaker
    {
        private readonly object _lock = new();

        public Dictionary<char, DriveLook> Letters { get; } = new() { ['C'] = new(DriveOwner.Disk) };

        /// <summary>Windows' code for a letter's next making; 0 when not said.</summary>
        public Dictionary<char, int> Codes { get; } = [];

        public List<(char Letter, string? User, string? Password)> Made { get; } = [];

        public List<(char Letter, bool Force)> Removed { get; } = [];

        public bool FilesOpen { get; set; }

        public DriveLook Look(char letter)
        {
            lock (_lock)
            {
                return Letters.GetValueOrDefault(letter);
            }
        }

        public int Make(DriveMapping mapping, string? user, string? password)
        {
            lock (_lock)
            {
                Made.Add((mapping.Letter, user, password));
                if (Codes.GetValueOrDefault(mapping.Letter) is not 0 and var code)
                {
                    return code;
                }

                Letters[mapping.Letter] = new(mapping.Kind == DriveKind.Network ? DriveOwner.Network : DriveOwner.Subst, mapping.Path);
                return 0;
            }
        }

        public int Remove(DriveMapping mapping, bool force)
        {
            lock (_lock)
            {
                Removed.Add((mapping.Letter, force));
                if (FilesOpen && !force)
                {
                    return 2401;
                }

                Letters.Remove(mapping.Letter);
                return 0;
            }
        }

        public Dictionary<char, string> Labels { get; } = [];

        public void Label(DriveMapping mapping, string label)
        {
            lock (_lock)
            {
                Labels[mapping.Letter] = label;
            }
        }
    }

    private sealed class Reversed : ISecretProtector
    {
        public string Protect(string secret) => new(secret.Reverse().ToArray());

        public string? Unprotect(string protectedValue) => new(protectedValue.Reverse().ToArray());
    }
}

/// <summary>0.20.0 plan 52 WP3: the drive mapping window, the icon and the program's start.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class DriveMappingWindowTests(WpfThread wpf)
{
    private const string Share = @"\\10.66.1.168\d$\CG";
    private readonly List<char> _opened = [];

    private void Shown(Action<DriveScene, DriveMappingWindow, List<string>> test, bool answer = true, Action<DriveScene>? first = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            using var scene = new DriveScene();
            first?.Invoke(scene);
            var asked = new List<string>();
            var opened = _opened;
            var window = new DriveMappingWindow(scene.Drives, (_, question) =>
            {
                asked.Add(question);
                return answer;
            }, opened.Add);
            try
            {
                window.Show();
                DriveScene.Settle(scene.Drives.RefreshAsync());
                test(scene, window, asked);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void A_folder_and_a_share_are_added_each_with_its_own_fields_and_the_password_is_kept_only_when_ticked()
    {
        Shown((scene, window, _) =>
        {
            var model = window.ViewModel;
            var last = Assert.Single(model.Rows); // 新增磁碟機… (review 72 F1), chosen in an empty list
            Assert.Equal((true, last, true), (last.IsNew, model.Selected, window.AddButton.IsDefault));
            Assert.Equal('Z', model.Letter); // the first free one from the end
            Assert.DoesNotContain('C', model.Letters);
            Assert.False(model.CanAdd || model.CanSave || model.CanRemove || model.CanConnect);

            model.Letter = 'X';
            model.Label = "Work";
            model.Path = @"D:\Work";
            Assert.False(window.UserBox.IsVisible || window.PasswordBox.IsVisible || window.RememberBox.IsVisible || window.WindowsUserHint.IsVisible);
            Assert.True(model.CanAdd);
            DriveScene.Settle(model.AddAsync());
            Assert.Empty(scene.Maker.Made); // stored only (review 76)
            Assert.Equal((Strings.Drives_Added, false, Strings.Drives_NotConnected, true), (model.Status, model.IsStatusFailure, model.Rows[0].State, model.CanConnect));
            DriveScene.Settle(model.ConnectOrDisconnectAsync());
            Assert.Equal(("X: (Work)", @"D:\Work", "\uE8B7", Strings.Drives_Connected), (model.Rows[0].Title, model.Rows[0].Path, model.Rows[0].Glyph, model.Rows[0].State));
            Assert.Equal((model.Rows[0], (char?)'X', false, true), (model.Selected, model.Letter, model.CanAdd, model.CanSave));
            Assert.Equal((Strings.Drives_Disconnect, false), (model.ConnectText, window.AddButton.IsDefault));

            Assert.Same(last, model.Rows[^1]);
            window.DriveRows.SelectedItem = last; // a new one
            Assert.Equal(('Z', string.Empty, string.Empty), (model.Letter, model.Label, model.Path));
            Assert.True(window.Entered(last) && window.PathBox.IsFocused);
            Assert.False(model.CanSave || model.CanRemove || model.CanConnect);
            model.Letter = 'Y';
            model.Path = Share;
            window.UpdateLayout();
            Assert.True(window.UserBox.IsVisible && window.PasswordBox.IsVisible && window.RememberBox.IsVisible && window.WindowsUserHint.IsVisible);
            Assert.False(window.PasswordBox.IsEnabled); // the Windows sign-in takes none
            model.User = "admin";
            window.UpdateLayout();
            Assert.False(window.WindowsUserHint.IsVisible);
            window.PasswordBox.Password = "not kept";
            DriveScene.Settle(model.AddAsync());
            Assert.Single(scene.Maker.Made);
            Assert.Equal("not kept", window.PasswordBox.Password); // not ticked: only for 連線, which comes next
            DriveScene.Settle(model.ConnectOrDisconnectAsync());
            Assert.Equal(('Y', "admin", "not kept"), scene.Maker.Made[^1]);
            Assert.Equal("\uE8CE", model.Rows[1].Glyph);
            Assert.Empty(scene.Accounts.List());
            Assert.Equal(string.Empty, window.PasswordBox.Password);

            window.PasswordBox.Password = "kept";
            model.Remember = true;
            DriveScene.Settle(model.SaveAsync());
            Assert.Equal("kept", scene.Accounts.Find(@"\\10.66.1.168")!.Password);
            Assert.DoesNotContain("kept", scene.ListText, StringComparison.Ordinal);
            Assert.Equal((string.Empty, Strings.Drives_Remembered, Strings.Drives_Saved), (window.PasswordBox.Password, model.RememberedHint, model.Status));
            Assert.Equal(Strings.Drives_Connected, model.Rows[1].State);
            DriveScene.Settle(model.SaveAsync()); // ticked and nothing typed: what is remembered stays
            Assert.Equal("kept", scene.Accounts.Find(@"\\10.66.1.168")!.Password);
            Assert.Equal(2, scene.Maker.Made.Count); // no save made a drive

            // Chosen again: the box is empty with its hint; typing takes the hint away.
            model.Selected = model.Rows[0];
            Assert.Equal(string.Empty, model.RememberedHint);
            model.Selected = model.Rows[1];
            Assert.Equal((string.Empty, Strings.Drives_Remembered, true), (window.PasswordBox.Password, window.RememberedHint.Text, model.Remember));
            window.PasswordBox.Password = "x";
            Assert.Equal(string.Empty, window.RememberedHint.Text);
            window.PasswordBox.Password = string.Empty;

            model.Remember = false;
            DriveScene.Settle(model.SaveAsync());
            Assert.Empty(scene.Accounts.List());
        });
    }

    [Fact]
    public void A_failure_stays_in_the_list_with_its_words_in_the_row_and_under_the_fields()
    {
        Shown((scene, window, _) =>
        {
            var model = window.ViewModel;
            scene.Maker.Codes['Y'] = 1326;
            model.Letter = 'Y';
            model.Path = Share;
            model.User = "admin";
            DriveScene.Settle(model.AddAsync());
            Assert.False(model.IsStatusFailure);
            DriveScene.Settle(model.ConnectOrDisconnectAsync()); // no password: not tried
            Assert.True(model.IsStatusFailure);
            Assert.Empty(scene.Maker.Made);
            Assert.Equal((Strings.Drives_Short_PasswordNeeded, true), (model.Rows[0].State, model.Rows[0].HasFailed));
            Assert.True(window.StatusText.IsVisible);

            window.PasswordBox.Password = "wrong";
            model.Remember = true;
            DriveScene.Settle(model.ConnectOrDisconnectAsync());
            Assert.Equal(new DriveResult(DriveFailure.WrongAccount).Words, model.Status);
            Assert.Equal(Strings.Drives_Short_WrongAccount, model.Rows[0].State);
            Assert.Equal("wrong", window.PasswordBox.Password); // to be corrected
            Assert.Empty(scene.Accounts.List()); // a password the server refused is not kept
            Assert.Single(scene.Drives.List.Mappings);

            scene.Maker.Codes.Clear();
            window.PasswordBox.Password = "right";
            DriveScene.Settle(model.ConnectOrDisconnectAsync());
            Assert.Equal((Strings.Drives_Connected, string.Empty), (model.Rows[0].State, model.Status));
            Assert.Equal("right", scene.Accounts.Find(@"\\10.66.1.168")!.Password);
        });
    }

    [Fact]
    public void A_password_saved_untried_is_forgotten_and_told_when_the_server_refuses_it()
    {
        // Review 76: the owner's case, an entry not connected with a password typed and the box ticked.
        Shown(
            (scene, window, _) =>
            {
                var model = window.ViewModel;
                model.Select('Y');
                scene.Maker.Codes['Y'] = 1326;
                window.PasswordBox.Password = "wrong";
                model.Remember = true;
                DriveScene.Settle(model.SaveAsync());
                Assert.Empty(scene.Maker.Made);
                Assert.Equal("wrong", scene.Accounts.Find(@"\\10.66.1.168")!.Password);
                Assert.Equal((string.Empty, Strings.Drives_Remembered, Strings.Drives_NotConnected), (window.PasswordBox.Password, window.RememberedHint.Text, model.Rows[0].State));

                DriveScene.Settle(model.ConnectOrDisconnectAsync());
                Assert.Equal(('Y', "admin", "wrong"), Assert.Single(scene.Maker.Made));
                Assert.Empty(scene.Accounts.List());
                Assert.Equal((new DriveResult(DriveFailure.PasswordForgotten).Words, true, string.Empty, true), (model.Status, model.IsStatusFailure, window.RememberedHint.Text, model.Remember));
                Assert.Equal((Strings.Drives_Short_WrongAccount, true), (model.Rows[0].State, model.Rows[0].HasFailed));

                scene.Maker.Codes['Y'] = 53; // another failure is no reason to forget
                window.PasswordBox.Password = "right";
                DriveScene.Settle(model.SaveAsync());
                Assert.Equal(Strings.Drives_NotConnected, model.Rows[0].State); // the last try was the old password's
                DriveScene.Settle(model.ConnectOrDisconnectAsync());
                Assert.Equal("right", scene.Accounts.Find(@"\\10.66.1.168")!.Password);

                scene.Maker.Codes['Y'] = 1326;
                DriveScene.Settle(scene.Drives.ConnectAllAsync()); // the icon's 全部連線 is the user's asking too
                Assert.Empty(scene.Accounts.List());
                Assert.Contains(new DriveResult(DriveFailure.PasswordForgotten).Words, Assert.Single(scene.Notices).Message, StringComparison.Ordinal);

                Assert.True(scene.Accounts.Remember(@"\\10.66.1.168", "admin", "p"));
                var offered = scene.Drives.ConnectAsync(scene.Drives.List.Find('Y')!, byUser: true); // as a grey tile's offer
                DriveScene.Settle(offered);
                Assert.Equal((DriveFailure.PasswordForgotten, 0), (offered.Result.Failure, scene.Accounts.List().Count));
            },
            first: scene => Assert.True(scene.Drives.Update(list => list with { Mappings = [DriveScene.Share('Y')] })));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_password_refused_at_the_start_or_a_retry_stays_remembered(bool atRetry)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Review 77 K1: nobody is there, and a NAS that is still starting may refuse a good one once.
        wpf.Invoke(() =>
        {
            using var scene = new DriveScene();
            scene.Maker.Codes['Y'] = atRetry ? 53 : 1326;
            Assert.True(scene.Drives.Update(_ => new DriveList([DriveScene.Share('Y')])));
            Assert.True(scene.Accounts.Remember(@"\\10.66.1.168", "admin", "p"));
            DriveScene.Settle(scene.Drives.StartAsync());
            var first = new DriveResult(atRetry ? DriveFailure.NotFound : DriveFailure.WrongAccount);
            Assert.Contains(first.Words, Assert.Single(scene.Notices).Message, StringComparison.Ordinal);

            scene.Maker.Codes['Y'] = 1326;
            scene.Drives.NetworkChanged();
            DriveScene.Settle(Task.Delay(300));
            DriveScene.Settle(scene.Drives.Retrying);
            Assert.Equal(atRetry ? 2 : 1, scene.Maker.Made.Count); // a refusal is not tried again
            Assert.Single(scene.Notices);
            Assert.Equal("p", scene.Accounts.Find(@"\\10.66.1.168")!.Password);
            Assert.Equal(Strings.Drives_Short_WrongAccount, scene.Drives.Standing(scene.Drives.List.Mappings[0]).Text);
        });
    }

    [Fact]
    public void A_changed_label_alone_reaches_the_connected_drive_without_making_it_again()
    {
        DriveScene.PretendHelper helper = null!;
        Shown(
            (scene, window, _) =>
            {
                var model = window.ViewModel;
                DriveScene.Settle(scene.Drives.ForAdministrators!.BeginAsync());
                DriveScene.Settle(scene.Drives.ConnectAllAsync());
                Wait(() => helper.Maker.Letters.ContainsKey('X'));
                var starts = helper.Starts;
                model.Select('X');
                model.Label = "New";
                DriveScene.Settle(model.SaveAsync());
                Assert.Equal(("New", Strings.Drives_Connected, Strings.Drives_Saved), (scene.Maker.Labels['X'], model.Rows[0].State, model.Status));

                model.Selected = model.Rows[^1];
                model.Letter = 'W';
                model.Path = @"D:\Work\W";
                DriveScene.Settle(model.AddAsync());
                DriveScene.Settle(Task.Delay(200));
                Assert.Equal('X', Assert.Single(scene.Maker.Made).Letter);
                Assert.Empty(scene.Maker.Removed);
                Assert.Equal(starts, helper.Starts); // nothing for the elevated helper either
            },
            first: scene =>
            {
                helper = scene.WithHelper(task: ElevatedTaskKind.Current);
                Assert.True(scene.Drives.Update(list => list with { Mappings = [DriveScene.Folder('X')] }));
            });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Removing_asks_and_forgets_the_password_of_a_server_no_other_entry_uses(bool answer)
    {
        Shown(
            (scene, window, asked) =>
            {
                var model = window.ViewModel;
                DriveScene.Settle(scene.Drives.ConnectAllAsync());
                model.Select('Y');
                DriveScene.Settle(model.RemoveAsync());
                Assert.Equal([string.Format(Strings.Drives_RemoveQuestion, "Y:")], asked);
                if (!answer)
                {
                    Assert.Equal(3, model.Rows.Count); // and 新增磁碟機…
                    Assert.Empty(scene.Maker.Removed);
                    return;
                }

                Assert.Equal('W', Assert.Single(model.Rows, row => !row.IsNew).Letter);
                Assert.Equal([('Y', false)], scene.Maker.Removed);
                Assert.Equal((true, string.Empty, string.Empty), (model.Selected.IsNew, model.Path, model.User));
                Assert.Single(scene.Accounts.List()); // W: uses it

                model.Select('W');
                DriveScene.Settle(model.RemoveAsync());
                Assert.Empty(scene.Accounts.List());
            },
            answer,
            scene =>
            {
                Assert.True(scene.Drives.Update(list => list with { Mappings = [DriveScene.Share('Y'), DriveScene.Share('W')] }));
                Assert.True(scene.Accounts.Remember(@"\\10.66.1.168", "admin", "p"));
            });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_changed_letter_takes_the_old_drive_away_and_open_files_are_asked_about(bool answer)
    {
        Shown(
            (scene, window, asked) =>
            {
                var model = window.ViewModel;
                DriveScene.Settle(scene.Drives.ConnectAllAsync());
                scene.Maker.FilesOpen = true;
                model.Select('X');
                model.Letter = 'P';
                Assert.True(model.CanAdd && model.CanSave);
                DriveScene.Settle(model.SaveAsync());

                Assert.Equal([string.Format(Strings.Drives_ForceQuestion, "X:")], asked);
                Assert.Equal(answer ? 'P' : 'X', Assert.Single(scene.Drives.List.Mappings).Letter);
                Assert.Equal(answer ? [('X', false), ('X', true)] : new[] { ('X', false) }, scene.Maker.Removed);
                Assert.Equal('X', Assert.Single(scene.Maker.Made).Letter); // the new one is not made (review 76)
                Assert.False(scene.Maker.Letters.ContainsKey('P'));
                if (answer)
                {
                    Assert.Equal((Strings.Drives_NotConnected, true), (model.Rows[0].State, model.CanConnect));
                }

                Assert.Equal(answer ? Strings.Drives_Saved : new DriveResult(DriveFailure.FilesOpen).Words, model.Status);
                Assert.Equal('P', model.Letter); // what was typed stays
            },
            answer,
            scene => Assert.True(scene.Drives.Update(list => list with { Mappings = [DriveScene.Folder('X')] })));
    }

    [Fact]
    public void Drives_of_other_software_are_listed_read_only_unless_hidden_and_the_boxes_are_kept()
    {
        Shown(
            (scene, window, _) =>
            {
                var model = window.ViewModel;
                Assert.Equal([(false, 'X'), (true, 'M'), (true, 'N')], model.Rows.SkipLast(1).Select(row => (row.IsOther, row.Letter)));
                Assert.Equal((@"\\nas\music", Strings.Drives_OtherSoftware), (model.Rows[2].Path, model.Rows[2].State));
                Assert.DoesNotContain('M', model.Letters);
                window.DriveRows.SelectedItem = model.Rows[1];
                Assert.True(model.Selected.IsNew && model.Rows[^1].IsNew);

                Assert.Equal((true, true, false), (window.CreateAtStartBox.IsChecked!.Value, window.NotifyFailuresBox.IsChecked!.Value, window.HideOthersBox.IsChecked!.Value));
                window.HideOthersBox.IsChecked = true;
                Assert.Equal(['X', '\0'], model.Rows.Select(row => row.Letter)); // the last row is never hidden
                window.CreateAtStartBox.IsChecked = false;
                window.NotifyFailuresBox.IsChecked = false;
                Assert.Equal((false, false, true), (scene.Drives.List.CreateAtStart, scene.Drives.List.NotifyFailures, scene.Drives.List.HideOthers));
            },
            first: scene =>
            {
                scene.Maker.Letters['M'] = new(DriveOwner.Subst, @"D:\Mine");
                scene.Maker.Letters['N'] = new(DriveOwner.Network, @"\\nas\music");
                Assert.True(scene.Drives.Update(list => list with { Mappings = [DriveScene.Folder('X')] }));
            });
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void The_programs_start_makes_the_drives_and_each_failure_gives_one_notice(bool create, bool notify)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            using var scene = new DriveScene();
            scene.Maker.Codes['W'] = 3;
            Assert.True(scene.Drives.Update(_ => new DriveList([DriveScene.Folder('X'), DriveScene.Folder('W'), DriveScene.Share('Y')], create, notify)));
            DriveScene.Settle(scene.Drives.StartAsync());

            Assert.Equal(create ? ['X', 'W'] : Array.Empty<char>(), scene.Maker.Made.Select(made => made.Letter)); // Y: needs a password: not tried
            Assert.Equal(create, scene.Maker.Letters.ContainsKey('X'));
            Assert.Equal(create && notify ? 2 : 0, scene.Notices.Count);
            if (create && notify)
            {
                Assert.Equal(new[] { "W", "Y" }, scene.Notices.Select(notice => notice.Path));
                Assert.All(scene.Notices, notice => Assert.Equal((NoticeKind.Warning, NoticeTarget.Drives), (notice.Kind, notice.Target)));
                Assert.Contains(new DriveResult(DriveFailure.PasswordNeeded).Words, scene.Notices[1].Message, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public void A_connected_row_of_this_PC_opens_its_drive_and_says_so()
    {
        Shown(
            (scene, window, _) =>
            {
                var rows = window.ViewModel.Rows;
                Assert.False(window.Entered(rows[0])); // not connected
                Assert.Equal(rows[0].Path, rows[0].Tip);
                DriveScene.Settle(scene.Drives.ConnectAllAsync());
                Assert.True(window.Entered(rows[0]));
                Assert.False(window.Entered(rows[1])); // other software's
                Assert.Equal(['X'], _opened);
                Assert.EndsWith(Strings.Drives_OpenHint, rows[0].Tip, StringComparison.Ordinal);
                Assert.Equal((@"D:\Mine", (string?)null), (rows[1].Tip, rows[2].Tip));
            },
            first: scene =>
            {
                scene.Maker.Letters['M'] = new(DriveOwner.Subst, @"D:\Mine");
                Assert.True(scene.Drives.Update(list => list with { Mappings = [DriveScene.Folder('X')] }));
            });
    }

    [Fact]
    public void The_box_for_administrator_programs_shows_the_task_and_the_drives_follow_the_bars()
    {
        DriveScene.PretendHelper helper = null!;
        Shown(
            (scene, window, _) =>
            {
                var administrators = scene.Drives.ForAdministrators!;
                Wait(() => window.ElevatedBox.IsEnabled);
                Assert.Equal(Strings.Drives_Elevated_Trade, window.ElevatedBox.ToolTip); // review 74 H1
                Assert.Equal((false, true, false, false), (window.ElevatedBox.IsChecked!.Value, window.ElevatedHint.IsVisible, window.ElevatedNote.IsVisible, window.ElevatedOld.IsVisible));

                DriveScene.Settle(scene.Drives.ConnectAllAsync()); // off: nothing is started or written down
                Assert.Equal((0, string.Empty), (helper.Starts, scene.Drives.List.Elevated));

                helper.Exit = null; // no to Windows' question
                window.ElevatedBox.IsChecked = true;
                Wait(() => window.ElevatedBox.IsEnabled);
                Assert.Equal((false, false), (window.ElevatedBox.IsChecked!.Value, window.ElevatedNote.IsVisible));

                helper.Exit = ElevatedExit.WrongUser;
                window.ElevatedBox.IsChecked = true;
                Wait(() => window.ElevatedBox.IsEnabled);
                Assert.Equal((false, Strings.Drives_Elevated_NotAdministrator), (window.ElevatedBox.IsChecked!.Value, window.ElevatedNote.Text));

                helper.Exit = ElevatedExit.Done;
                window.ElevatedBox.IsChecked = true;
                Wait(() => helper.Maker.Letters.ContainsKey('X') && window.ViewModel.Rows[1].HasElevatedState);
                Assert.Equal((true, "XY"), (window.ElevatedBox.IsChecked!.Value, scene.Drives.List.Elevated));
                Assert.Equal((Strings.Drives_Connected, false), (window.ViewModel.Rows[0].State, window.ViewModel.Rows[0].HasElevatedState)); // the same in both
                var needed = string.Format(Strings.Drives_Elevated_State, Strings.Drives_Short_PasswordNeeded); // typed in the window, not remembered
                Assert.Equal((Strings.Drives_Connected, needed), (window.ViewModel.Rows[1].State, window.ViewModel.Rows[1].ElevatedState));
                Assert.EndsWith(needed, window.ViewModel.Rows[1].Spoken, StringComparison.Ordinal);

                DriveScene.Settle(scene.Drives.DisconnectAsync(scene.Drives.List.Find('X')!)); // it goes there too
                Wait(() => !helper.Maker.Letters.ContainsKey('X'));
                Wait(() => scene.Drives.List.Elevated == "Y");

                window.ElevatedBox.IsChecked = false;
                Wait(() => window.ElevatedBox.IsEnabled && !administrators.IsOn);
                Assert.Equal((false, string.Empty), (window.ElevatedBox.IsChecked!.Value, scene.Drives.List.Elevated));
                Assert.All(window.ViewModel.Rows, row => Assert.False(row.HasElevatedState));
            },
            first: scene =>
            {
                helper = scene.WithHelper();
                Assert.True(scene.Drives.Update(list => list with { Mappings = [DriveScene.Folder('X'), DriveScene.Share('Y')] }));
                scene.Accounts.Remember(@"\\10.66.1.168", "admin", "p");
            });
    }

    [Theory]
    [InlineData(ElevatedTaskKind.OtherVersion)]
    [InlineData(ElevatedTaskKind.Changed)]
    public void An_older_copy_goes_on_working_and_a_changed_task_is_never_started(ElevatedTaskKind task)
    {
        DriveScene.PretendHelper helper = null!;
        Shown(
            (scene, window, _) =>
            {
                var administrators = scene.Drives.ForAdministrators!;
                DriveScene.Settle(administrators.BeginAsync());
                DriveScene.Settle(scene.Drives.ConnectAllAsync());
                Assert.True(window.ElevatedBox.IsChecked!.Value);
                if (task == ElevatedTaskKind.Changed)
                {
                    DriveScene.Settle(Task.Delay(200));
                    Assert.Equal((0, Strings.Drives_Elevated_Changed, false), (helper.Starts, window.ElevatedNote.Text, window.ElevatedOld.IsVisible));
                    return;
                }

                Wait(() => helper.Maker.Letters.ContainsKey('X'));
                Assert.Equal((string.Format(Strings.Drives_Elevated_Old, "0.19.0"), true, false), (administrators.Note, window.ElevatedOld.IsVisible, window.ElevatedNote.IsVisible));
                window.ElevatedUpdate.DoClick();
                Wait(() => administrators is { IsBusy: false, Note.Length: 0 } && !window.ElevatedOld.IsVisible);
                Assert.Equal((ElevatedTaskKind.Current, string.Empty), (helper.Task, administrators.Note));
            },
            first: scene =>
            {
                helper = scene.WithHelper(task: task);
                Assert.True(scene.Drives.Update(list => list with { Mappings = [DriveScene.Folder('X')] }));
            });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_task_in_another_sign_in_or_without_an_answer_is_told(bool answers)
    {
        Shown(
            (scene, window, _) =>
            {
                var administrators = scene.Drives.ForAdministrators!;
                DriveScene.Settle(administrators.BeginAsync());
                var expected = answers ? Strings.Drives_Elevated_OtherSession : Strings.Drives_Elevated_NoAnswer;
                Wait(() => administrators.Note == expected && window.ElevatedNote.IsVisible);
                Assert.True(window.ElevatedBox.IsEnabled); // to turn it off
            },
            first: scene =>
            {
                Assert.True(scene.Drives.Update(list => list with { Mappings = [DriveScene.Folder('X')] }));
                var helper = scene.WithHelper(task: ElevatedTaskKind.Current);
                helper.ElevatedSession = "0:3";
                helper.Answers = answers;
            });
    }

    [Fact]
    public void Without_an_elevated_half_the_box_is_off_and_says_why()
    {
        foreach (var account in new[] { AdminAccount.Standard, AdminAccount.BarIsElevated, AdminAccount.OneSession })
        {
            Shown(
                (scene, window, _) =>
                {
                    DriveScene.Settle(scene.Drives.ForAdministrators!.RefreshAsync());
                    var words = account switch
                    {
                        AdminAccount.Standard => Strings.Drives_Elevated_NotAdministrator,
                        AdminAccount.BarIsElevated => Strings.Drives_Elevated_BarIs,
                        _ => Strings.Drives_Elevated_NotNeeded,
                    };
                    Assert.Equal((false, words), (window.ElevatedBox.IsEnabled, window.ElevatedNote.Text));
                },
                first: scene => scene.WithHelper(account));
        }
    }

    /// <summary>Lets the WPF thread run until <paramref name="so"/>, at most 10 s.</summary>
    private static void Wait(Func<bool> so)
    {
        for (var tries = 0; tries < 500 && !so(); tries++)
        {
            DriveScene.Settle(Task.Delay(20));
        }

        Assert.True(so(), "not so in 10 s");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_share_the_start_did_not_reach_is_tried_again_when_the_network_changes(bool notify)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Review 72 F2; the rule's times are in Core's DriveRetriesTests.
        wpf.Invoke(() =>
        {
            using var scene = new DriveScene();
            scene.Maker.Codes['Y'] = 53;
            scene.Maker.Codes['W'] = 1326;
            var share = DriveMapping.Make('Y', @"\\nas\share")!;
            Assert.True(scene.Drives.Update(_ => new DriveList([share, share with { Letter = 'W' }], NotifyFailures: notify)));
            DriveScene.Settle(scene.Drives.StartAsync());
            var told = scene.Notices.Count;
            Assert.Equal(notify ? 2 : 0, told);
            Assert.Equal(2, scene.Maker.Made.Count);

            scene.Maker.Codes.Clear();
            scene.Drives.NetworkChanged();
            DriveScene.Settle(Task.Delay(300));
            DriveScene.Settle(scene.Drives.Retrying);

            Assert.Equal(['Y', 'W', 'Y'], scene.Maker.Made.Select(made => made.Letter)); // a refused account is not tried by itself
            Assert.True(scene.Drives.IsConnected(share));
            Assert.Equal(told + (notify ? 1 : 0), scene.Notices.Count);
            if (notify)
            {
                Assert.Equal((string.Format(Strings.Drives_ConnectedNotice, "Y:"), NoticeKind.Information), (scene.Notices[^1].Message, scene.Notices[^1].Kind));
            }
        });
    }

    [Fact]
    public void The_icon_tells_six_drives_and_has_its_dot_only_while_all_are_there()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            using var scene = new DriveScene();
            var opened = 0;
            ISpecialIconHandler handler = new DriveMappingHandler(scene.Drives, () => opened++);
            var item = handler.CreateItem();
            Assert.Null(handler.GetToolTip(item));
            Assert.False(handler.IsOnline(item) || handler.AcceptsFileDrops(item) || handler.HasTextLook);
            Assert.True(handler.ShowProperties(item, isNew: true));

            Assert.True(scene.Drives.Update(list => list with { Mappings = "TUVWXYZ".Select(DriveScene.Folder).ToList() }));
            scene.Maker.Codes['U'] = 3;
            DriveScene.Settle(scene.Drives.ConnectAllAsync());
            var lines = handler.GetToolTip(item)!.Split(Environment.NewLine);
            Assert.Equal(7, lines.Length);
            Assert.Equal(($"T: {Strings.Drives_Connected}", $"U: {Strings.Drives_NotConnected}", "…"), (lines[0], lines[1], lines[6]));
            Assert.False(handler.IsOnline(item));
            Assert.Single(scene.Notices);

            scene.Maker.Codes.Clear();
            DriveScene.Settle(scene.Drives.ConnectAllAsync());
            Assert.True(handler.IsOnline(item));
            Assert.Equal([false, true, true], handler.GetActions(item).Select(action => action.IsEnabled));

            scene.Maker.FilesOpen = true;
            DriveScene.Settle(scene.Drives.DisconnectAllAsync());
            Assert.All(scene.Maker.Removed, removed => Assert.False(removed.Force)); // never by force
            Assert.Equal(8, scene.Notices.Count);
            Assert.True(handler.IsOnline(item));

            handler.Activate(item, ActivationModifiers.None);
            Assert.Equal(1, opened);
        });
    }

    [Fact]
    public void The_accounts_window_lists_no_password_and_forgets_one()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            using var scene = new DriveScene();
            scene.Accounts.Remember(@"\\nas", "admin", "hidden");
            var window = new RememberedAccountsWindow(scene.Accounts);
            try
            {
                window.Show();
                Assert.Equal(new RememberedAccountRow(@"\\nas", "admin"), Assert.Single(window.AccountRows.Items.Cast<object>()));
                Assert.False(window.NoneText.IsVisible);
                scene.Accounts.Forget(@"\\nas");
            }
            finally
            {
                window.Close();
            }

            var empty = new RememberedAccountsWindow(scene.Accounts);
            empty.Show();
            Assert.True(empty.NoneText.IsVisible);
            empty.Close();
        });
    }
}
