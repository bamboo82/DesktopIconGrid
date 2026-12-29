using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Drives.Elevated;
using DesktopIconGrid.ElevatedDrives;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.App.Tests;

/// <summary>0.20.0 plan 53: the elevated drive helper's rules that need Windows, and the helper itself, run for real in CI.</summary>
public sealed class ElevatedHelperTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void The_helper_opens_what_the_app_protected_and_only_under_its_purpose()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var kept = new DpapiSecretProtector(DpapiSecretProtector.Accounts).Protect("pässword 密碼");
        Assert.Equal("pässword 密碼", Dpapi.Unprotect(kept, ElevatedNames.AccountsPurpose));
        Assert.Null(Dpapi.Unprotect(new DpapiSecretProtector(DpapiSecretProtector.ClientSecret).Protect("x"), ElevatedNames.AccountsPurpose));
        Assert.Null(Dpapi.Unprotect("not base64!", ElevatedNames.AccountsPurpose));
        Assert.Null(Dpapi.Unprotect("AAAA", ElevatedNames.AccountsPurpose));
        Assert.Null(Dpapi.Unprotect(string.Empty, ElevatedNames.AccountsPurpose));
    }

    [Fact]
    public void A_folder_users_may_write_to_is_not_protected()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("dig-protect-");
        try
        {
            Assert.True(Protection.OnlyAdministratorsWrite(new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))));
            Assert.False(Protection.OnlyAdministratorsWrite(new DirectoryInfo(Path.Combine(folder.FullName, "none"))));
            if (!TokenFacts.IsElevated())
            {
                Assert.False(Protection.OnlyAdministratorsWrite(folder)); // the user's own; giving it to administrators needs one
                return;
            }

            folder.SetAccessControl(Protection.ForFolder());
            Assert.True(Protection.OnlyAdministratorsWrite(folder));
            var inside = folder.CreateSubdirectory("inside");
            Assert.True(Protection.OnlyAdministratorsWrite(inside));

            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            foreach (var right in new[] { FileSystemRights.CreateFiles, FileSystemRights.Modify, FileSystemRights.ChangePermissions, FileSystemRights.TakeOwnership })
            {
                var security = Protection.ForFolder();
                security.AddAccessRule(new FileSystemAccessRule(users, right, AccessControlType.Allow));
                folder.SetAccessControl(security);
                Assert.False(Protection.OnlyAdministratorsWrite(folder), right.ToString());
            }

            var owned = Protection.ForFolder();
            using var me = WindowsIdentity.GetCurrent();
            owned.SetOwner(me.User!);
            inside.SetAccessControl(owned);
            Assert.False(Protection.OnlyAdministratorsWrite(inside)); // its owner could give themselves the rights
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Registered_run_and_removed_for_real_in_CI()
    {
        // Only where the workflow names the helper (a machine thrown away after the run): it writes to Program Files and the
        // Task Scheduler, and takes both back.
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("DIG_ELEVATED_HELPER") is not { Length: > 0 } helper)
        {
            return;
        }

        Assert.True(File.Exists(helper), helper);
        Assert.True(TokenFacts.IsElevated());
        using var me = WindowsIdentity.GetCurrent();
        var sid = me.User!.Value;
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var version = typeof(DriveService).Assembly.GetName().Version!.ToString(3);
        var copy = ElevatedNames.ExePath(programFiles, version);
        var data = Directory.CreateTempSubdirectory("dig-helper-").FullName;
        var target = Directory.CreateDirectory(Path.Combine(data, "target")).FullName;
        var letter = Enumerable.Range('A', 26).Select(code => (char)code).Reverse().First(free => WindowsDriveCalls.Look(free).Owner == DriveOwner.None);
        void Write(string elevated) => File.WriteAllText(Path.Combine(data, "drives.json"), new JsonObject
        {
            ["pcs"] = new JsonObject
            {
                [MachineIdentity.Key()!] = new JsonObject
                {
                    ["elevated"] = elevated,
                    ["drives"] = new JsonArray(
                        new JsonObject { ["letter"] = letter.ToString(), ["path"] = target },
                        new JsonObject { ["letter"] = "C", ["path"] = @"D:\Work" }),
                },
            },
        }.ToJsonString());

        try
        {
            Write(letter + "C");
            Assert.Equal(ElevatedExit.WrongPlace, Start(helper, ElevatedNames.Run, data));
            Assert.Equal(ElevatedExit.BadArguments, Start(helper));
            Assert.Equal(ElevatedExit.WrongUser, Start(helper, ElevatedNames.Register, data, "S-1-5-21-1-2-3-1001"));
            Assert.False(Directory.Exists(ElevatedNames.Root(programFiles)));

            Assert.Equal(ElevatedExit.Done, Start(helper, ElevatedNames.Register, data, sid));
            Assert.Equal(File.ReadAllBytes(helper), File.ReadAllBytes(copy));
            Assert.All(
                new FileSystemInfo[] { new DirectoryInfo(ElevatedNames.Root(programFiles)), new DirectoryInfo(ElevatedNames.Users(programFiles)), new DirectoryInfo(Path.GetDirectoryName(copy)!), new FileInfo(copy) },
                item => Assert.True(Protection.OnlyAdministratorsWrite(item), item.FullName));
            Assert.Equal([copy], Directory.GetFiles(Path.GetDirectoryName(copy)!)); // no task file left

            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
            service.Connect();
            dynamic task = service.GetFolder(ElevatedNames.TaskFolder).GetTask(ElevatedNames.TaskName(sid));
            string xml = task.Xml;
            var check = ElevatedTaskCheck.Of(xml, programFiles, version, ElevatedNames.RunArguments(data), sid);
            Assert.True(check == new ElevatedTaskCheck(ElevatedTaskKind.Current, version), xml);
            string rights = task.GetSecurityDescriptor(7);
            var told = new CommonSecurityDescriptor(false, false, rights);
            Assert.True(told.Owner!.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid), rights);
            Assert.All(told.DiscretionaryAcl!.Cast<CommonAce>(), ace => Assert.True(
                ace.SecurityIdentifier.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || ace.SecurityIdentifier.IsWellKnown(WellKnownSidType.LocalSystemSid)
                || (ace.AccessMask & ~0x1200A9) == 0, rights)); // everybody else: read and start

            // The bar's own reading of it, and its start: the task runs in this sign-in's session and answers.
            var bar = new AdminHelper(data);
            Assert.Equal(check, bar.Check());
            Assert.Equal(ElevatedTaskKind.Changed, new AdminHelper(target).Check().Kind); // another data folder's bar
            var started = bar.Start();
            var end = DateTime.UtcNow.AddSeconds(started ? 20 : 0);
            while (bar.ReadState().Finished == 0 && DateTime.UtcNow < end)
            {
                Thread.Sleep(250);
            }

            output.WriteLine($"the task: started {started}, ran {bar.ReadState().Finished > 0}, in session {bar.ReadState().Session}, here {TokenFacts.Session()}, account {bar.Account}");
            Assert.Equal((true, TokenFacts.Session()), (started, bar.ReadState().Session));
            Assert.True(bar.ReadState().Find(letter)!.IsThere);

            // The copy as the task starts it, in this session.
            Assert.Equal(ElevatedExit.Done, Start(copy, ElevatedNames.Run, data));
            var state = ElevatedState.From(File.ReadAllBytes(ElevatedNames.StateFile(programFiles, sid)));
            Assert.Equal((true, true), (state.Find(letter)!.Made, state.Find(letter)!.IsThere));
            Assert.Equal((DriveFailure.LetterTaken, false), (state.Find('C')!.Failure, state.Find('C')!.Made));
            Assert.Equal((TokenFacts.Session(), true), (state.Session, state.Finished > 0));
            Assert.Equal((DriveOwner.Subst, target), (WindowsDriveCalls.Look(letter).Owner, WindowsDriveCalls.Look(letter).Target));

            Write(string.Empty); // disconnected in the bar
            Assert.Equal(ElevatedExit.Done, Start(copy, ElevatedNames.Run, data));
            Assert.Equal(DriveOwner.None, WindowsDriveCalls.Look(letter).Owner);

            File.WriteAllText(Path.Combine(data, "drives.json"), "[");
            Assert.Equal(ElevatedExit.ListUnreadable, Start(copy, ElevatedNames.Run, data));

            Write(letter.ToString());
            Assert.Equal(ElevatedExit.Done, Start(copy, ElevatedNames.Run, data));
            Assert.DoesNotContain(target, File.ReadAllText(ElevatedNames.LogFile(programFiles, sid)), StringComparison.OrdinalIgnoreCase);

            // Refusals leave one line with their name and no path (review 74 H3), and make no log for a user without one.
            Assert.Equal(ElevatedExit.WrongPlace, Start(helper, ElevatedNames.Run, data));
            Assert.Equal(ElevatedExit.WrongFolder, Start(copy, ElevatedNames.Run, Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
            Assert.Equal(ElevatedExit.WrongUser, Start(helper, ElevatedNames.Unregister, "S-1-5-21-1-2-3-1001"));
            Assert.Equal(ElevatedExit.WrongUser, Start(helper, ElevatedNames.Unregister, @"..\..\x"));
            Assert.Equal(["refused: WrongPlace", "refused: WrongFolder"], File.ReadAllLines(ElevatedNames.LogFile(programFiles, sid)).TakeLast(2).Select(line => line[21..]));
            Assert.All(Directory.GetFiles(ElevatedNames.Users(programFiles)), file => Assert.StartsWith(sid, Path.GetFileName(file), StringComparison.Ordinal));

            Assert.Equal(ElevatedExit.Done, Start(helper, ElevatedNames.Register, data, sid)); // again, over itself

            // The box can be cleared whatever is missing (review 74 H2): the task, the copy, and at the end both.
            var taskPath = $@"{ElevatedNames.TaskFolder}\{ElevatedNames.TaskName(sid)}";
            Assert.Equal(0, Schtasks("/delete", "/tn", taskPath, "/f"));
            Assert.Equal(ElevatedTaskKind.None, bar.Check().Kind);
            Assert.Equal(ElevatedExit.Done, Start(helper, ElevatedNames.Unregister, sid));
            Assert.False(Directory.Exists(ElevatedNames.Parent(programFiles)));

            Assert.Equal(ElevatedExit.Done, Start(helper, ElevatedNames.Register, data, sid));
            Directory.Delete(ElevatedNames.Root(programFiles), recursive: true);
            Assert.Equal(ElevatedTaskKind.Current, bar.Check().Kind); // still there: the box shows it
            Assert.Equal(ElevatedExit.Done, Start(helper, ElevatedNames.Unregister, sid));
            Assert.NotEqual(0, Schtasks("/query", "/tn", taskPath));
        }
        finally
        {
            var removed = Start(helper, ElevatedNames.Unregister, sid);
            Directory.Delete(data, recursive: true);
            Assert.Equal(ElevatedExit.Done, removed);
        }

        Assert.False(Directory.Exists(ElevatedNames.Parent(programFiles)));
        Assert.Equal(DriveOwner.None, WindowsDriveCalls.Look(letter).Owner);
        Assert.NotEqual(0, Schtasks("/query", "/tn", $@"{ElevatedNames.TaskFolder}\{ElevatedNames.TaskName(sid)}"));
    }

    private static ElevatedExit Start(string program, params string[] arguments) => (ElevatedExit)Ended(program, arguments);

    private static int Schtasks(params string[] arguments) => Ended(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments);

    private static int Ended(string program, string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(process.WaitForExit(60_000), program);
        return process.ExitCode;
    }
}
