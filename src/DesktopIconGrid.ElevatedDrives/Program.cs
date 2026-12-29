using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Drives.Elevated;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Services;
using Microsoft.Win32;

namespace DesktopIconGrid.ElevatedDrives;

/// <summary>
/// The program that runs as administrator for the bar (0.20.0 plan 53), and all that does: <c>--register</c> and
/// <c>--unregister</c>, each after Windows' own question, and <c>--run</c>, which the scheduled task starts. No window: it ends
/// with an <see cref="ElevatedExit"/> the bar puts in words.
/// </summary>
internal static class Program
{
    private const long MaxLog = 256 * 1024;

    private static string s_programFiles = string.Empty;
    private static SecurityIdentifier s_user = null!;

    private static string Version { get; } = typeof(Program).Assembly.GetName().Version is { } version ? version.ToString(3) : "0.0.0";

    private static int Main(string[] args)
    {
        if (!Native.Settle())
        {
            return (int)ElevatedExit.Failed;
        }

        try
        {
            return (int)Go(args);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (int)ElevatedExit.Failed; // no text: a message could quote what was read
        }
    }

    private static ElevatedExit Go(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } user || Native.ProgramFiles() is not { } programFiles)
        {
            return ElevatedExit.Failed;
        }

        (s_user, s_programFiles) = (user, programFiles);
        if (!TokenFacts.IsElevated())
        {
            return ElevatedExit.NotElevated;
        }

        switch (args)
        {
            case [ElevatedNames.Run, var folder]:
                var facts = FactsOf(folder, identity.Token);
                return facts.Check() is not ElevatedExit.Done and var refused ? Refused(refused, user.Value) : Run(folder);
            case [ElevatedNames.Register, var folder, var sid]:
                // Another account's administrator answered the question: that account's session is not this user's.
                return sid != user.Value ? Refused(ElevatedExit.WrongUser, sid)
                    : FactsOf(folder, identity.Token).CheckFolder() is not ElevatedExit.Done and var wrong ? Refused(wrong, user.Value)
                    : ElevatedNames.RunArguments(folder) is { } arguments ? Register(arguments) : ElevatedExit.BadArguments;
            case [ElevatedNames.Unregister, var sid]:
                return sid != user.Value ? Refused(ElevatedExit.WrongUser, sid) : Unregister();
            default:
                return ElevatedExit.BadArguments;
        }
    }

    /// <summary>
    /// One line with the refusal's name, no path (review 74 H3), in the log of the bar's user, and only when that log is there:
    /// a refusal makes nothing in Program Files, and <paramref name="sid"/> is only what the caller says.
    /// </summary>
    private static ElevatedExit Refused(ElevatedExit exit, string sid)
    {
        try
        {
            var file = ElevatedNames.LogFile(s_programFiles, new SecurityIdentifier(sid).Value);
            if (new FileInfo(file) is { Exists: true, Length: <= MaxLog }) // a new one would be made for this account, not that user
            {
                Log(file, [$"refused: {exit}"]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // the exit code still says it
        }

        return exit;
    }

    private static ElevatedFacts FactsOf(string folder, nint token)
    {
        string? owner = null;
        try
        {
            owner = DrivePaths.KindOf(folder) == DriveKind.Refused ? null
                : new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))?.Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            // no owner known: only the profile can say it is the user's
        }

        return new ElevatedFacts(TokenFacts.IsElevated(), Native.OwnPath(), s_programFiles, Version, s_user.Value, folder, owner, Native.ProfileOf(token));
    }

    // ----- the task's run --------------------------------------------------------------------------------------------

    private static ElevatedExit Run(string folder)
    {
        var list = ElevatedAccounts.ListOf(ReadSmall(folder, "drives.json"), PcKey());
        if (list is null)
        {
            Log(["the drive list could not be read: nothing changed"]);
            return ElevatedExit.ListUnreadable;
        }

        byte[]? accounts = null;
        if (list.Mappings.Any(mapping => mapping.User.Length > 0))
        {
            accounts = ReadSmall(folder, "accounts.json");
        }

        var session = TokenFacts.Session() ?? string.Empty;
        var run = new ElevatedRun(
            new TimedMaker(),
            mapping => ElevatedAccounts.PasswordOf(accounts, mapping, value => Dpapi.Unprotect(value, ElevatedNames.AccountsPurpose)),
            path => new DirectoryInfo(path) is { Exists: true, LinkTarget: null },
            state => Save(state with { Session = session }));
        var after = run.Run(list, ReadState());
        Save(after with { Session = session, Finished = DateTime.UtcNow.Ticks });
        Log(after.Drives.Count == 0 ? ["no drives"] : after.Drives.Select(drive => $"{drive.Letter}: {(drive.IsThere ? "there" : $"{drive.Failure} (Windows {drive.Code})")}"));
        return ElevatedExit.Done;
    }

    /// <summary>The key the bar keeps this PC's list under, worked out from Windows' machine id and this user, never from the folder.</summary>
    private static string? PcKey()
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var cryptography = hive.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        return MachineKey.From(cryptography?.GetValue("MachineGuid") as string, s_user.Value);
    }

    /// <summary>One of the data folder's two files; none when it is missing, a link, too large or busy.</summary>
    private static byte[]? ReadSmall(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        for (var tries = 0; tries < 5; tries++)
        {
            try
            {
                if (new FileInfo(path).LinkTarget is not null)
                {
                    return null;
                }

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > DriveListJson.MaxFileBytes)
                {
                    return null;
                }

                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return bytes;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(200); // the bar is writing it
            }
        }

        return null;
    }

    // ----- registering and removing ----------------------------------------------------------------------------------

    private static ElevatedExit Register(string arguments)
    {
        var parent = new DirectoryInfo(ElevatedNames.Parent(s_programFiles));
        var root = new DirectoryInfo(ElevatedNames.Root(s_programFiles));
        var exe = new FileInfo(ElevatedNames.ExePath(s_programFiles, Version));
        var users = new DirectoryInfo(ElevatedNames.Users(s_programFiles));
        parent.Create();
        foreach (var folder in new[] { root, exe.Directory!, users })
        {
            if (folder.LinkTarget is not null)
            {
                return ElevatedExit.NotProtected; // nothing of this option is a link: not followed, not removed
            }

            if (folder.Exists)
            {
                folder.SetAccessControl(Protection.ForFolder());
            }
            else
            {
                folder.Create(Protection.ForFolder());
            }
        }

        if (!new FileSystemInfo[] { parent, root, exe.Directory!, users }.All(Protection.OnlyAdministratorsWrite))
        {
            RemoveCopies();
            return ElevatedExit.NotProtected;
        }

        EndTask(); // a run under way holds the copy
        if (!CopySelf(exe.FullName))
        {
            return ElevatedExit.CopyFailed;
        }

        exe.SetAccessControl(Protection.ForProgram());
        if (!Protection.OnlyAdministratorsWrite(exe))
        {
            RemoveCopies();
            return ElevatedExit.NotProtected;
        }

        if (!File.Exists(ElevatedNames.StateFile(s_programFiles, s_user.Value)))
        {
            Save(ElevatedState.Empty);
        }

        var definition = Path.Combine(exe.DirectoryName!, $"task-{Guid.NewGuid():N}.xml"); // where only administrators could change it
        try
        {
            File.WriteAllText(definition, ElevatedTask.Xml(exe.FullName, arguments, s_user.Value), Encoding.Unicode);
            // An earlier task of the name goes first: changed in place it could keep its earlier owner and rights.
            if (!RemoveTask() || Schtasks("/create", "/tn", TaskPath, "/xml", definition) != 0)
            {
                return ElevatedExit.TaskFailed;
            }
        }
        finally
        {
            File.Delete(definition);
        }

        if (!HasOtherUsers())
        {
            foreach (var other in root.GetDirectories().Where(folder => ElevatedNames.IsVersion(folder.Name) && folder.Name != Version))
            {
                TryDelete(other); // an older copy; another user's task may still need it, so only when there is none
            }
        }

        Log([$"registered, version {Version}"]);
        return ElevatedExit.Done;
    }

    private static ElevatedExit Unregister()
    {
        EndTask();
        new ElevatedRun(new TimedMaker(), _ => null, _ => false, _ => { }).RemoveAll(ReadState()); // this is the same session as the task's
        if (!RemoveTask())
        {
            return ElevatedExit.TaskFailed;
        }

        if (Directory.Exists(ElevatedNames.Users(s_programFiles))) // somebody may have removed the copy by hand: the rest goes all the same
        {
            foreach (var file in new[] { ElevatedNames.StateFile(s_programFiles, s_user.Value), ElevatedNames.LogFile(s_programFiles, s_user.Value) })
            {
                File.Delete(file);
                File.Delete(file + ".old");
            }
        }

        if (!HasOtherUsers())
        {
            RemoveCopies();
        }

        return Directory.Exists(ElevatedNames.Root(s_programFiles)) && !HasOtherUsers() ? ElevatedExit.CopyFailed : ElevatedExit.Done;
    }

    private static string TaskPath => $@"{ElevatedNames.TaskFolder}\{ElevatedNames.TaskName(s_user.Value)}";

    private static bool RemoveTask() => Schtasks("/query", "/tn", TaskPath) != 0 || Schtasks("/delete", "/tn", TaskPath, "/f") == 0;

    private static void EndTask()
    {
        if (Schtasks("/query", "/tn", TaskPath) == 0)
        {
            Schtasks("/end", "/tn", TaskPath);
        }
    }

    private static bool HasOtherUsers()
    {
        var users = new DirectoryInfo(ElevatedNames.Users(s_programFiles));
        return users.Exists && users.EnumerateFiles("*.json").Any(file => !string.Equals(file.Name, s_user.Value + ".json", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The option's whole folder, unless another user of the PC has it on too.</summary>
    private static void RemoveCopies()
    {
        if (HasOtherUsers())
        {
            return;
        }

        TryDelete(new DirectoryInfo(ElevatedNames.Root(s_programFiles)));
        var parent = new DirectoryInfo(ElevatedNames.Parent(s_programFiles));
        if (parent is { Exists: true, LinkTarget: null } && !parent.EnumerateFileSystemInfos().Any())
        {
            parent.Delete();
        }
    }

    /// <summary>A link is removed, not followed; a copy just ended is waited for.</summary>
    private static void TryDelete(DirectoryInfo folder)
    {
        for (var tries = 0; tries < 10 && Directory.Exists(folder.FullName); tries++)
        {
            try
            {
                Directory.Delete(folder.FullName, recursive: folder.LinkTarget is null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300);
            }
        }
    }

    private static bool CopySelf(string to)
    {
        if (Native.OwnPath() is not { } from || string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        for (var tries = 0; tries < 10; tries++)
        {
            try
            {
                using var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var target = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None);
                source.CopyTo(target); // its bytes alone, not its rights or marks
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300);
            }
        }

        return false;
    }

    /// <summary>Windows' own schtasks.exe by its whole path, with the environment this program settled; its exit code.</summary>
    private static int Schtasks(params string[] arguments)
    {
        var start = new ProcessStartInfo(Native.System32 + @"\schtasks.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Native.System32,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start);
        return process is not null && process.WaitForExit(30_000) ? process.ExitCode : -1;
    }

    // ----- the user's state and log, written by administrators only -----------------------------------------------------

    private static ElevatedState ReadState()
    {
        var file = ElevatedNames.StateFile(s_programFiles, s_user.Value);
        return File.Exists(file) ? ElevatedState.From(File.ReadAllBytes(file)) : ElevatedState.Empty;
    }

    private static void Save(ElevatedState state)
    {
        var file = ElevatedNames.StateFile(s_programFiles, s_user.Value);
        var fresh = new FileInfo(file + ".new");
        using (var stream = fresh.Create(FileMode.Create, FileSystemRights.WriteData | FileSystemRights.ReadData, FileShare.None, 4096, FileOptions.WriteThrough, Protection.ForUserFile(s_user)))
        {
            stream.Write(state.ToBytes());
        }

        File.Move(fresh.FullName, file, overwrite: true);
    }

    private static void Log(IEnumerable<string> lines) => Log(ElevatedNames.LogFile(s_programFiles, s_user.Value), lines);

    private static void Log(string path, IEnumerable<string> lines)
    {
        var file = new FileInfo(path);
        if (file is { Exists: true, Length: > MaxLog })
        {
            File.Move(file.FullName, file.FullName + ".old", overwrite: true);
            file = new FileInfo(file.FullName);
        }

        using var stream = file.Exists
            ? new FileStream(file.FullName, FileMode.Append, FileAccess.Write, FileShare.Read)
            : file.Create(FileMode.Create, FileSystemRights.WriteData | FileSystemRights.ReadData, FileShare.Read, 4096, FileOptions.None, Protection.ForUserFile(s_user));
        stream.Write(Encoding.UTF8.GetBytes(string.Concat(lines.Select(line => $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z {line}\r\n"))));
    }
}
