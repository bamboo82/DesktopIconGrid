using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Drives.Elevated;
using Microsoft.Win32;

namespace DesktopIconGrid.Services;

/// <summary>Who the bar runs as, for the drives of programs run as administrator (0.20.0 plan 53).</summary>
public enum AdminAccount
{
    /// <summary>An administrator's normal half: the elevated half is what the option is for.</summary>
    Administrator,

    Standard,

    /// <summary>The bar itself runs as administrator.</summary>
    BarIsElevated,

    /// <summary>User Account Control is off: there is one half only.</summary>
    OneSession,
}

/// <summary>What <see cref="AdminDrives"/> needs of Windows; the bar itself never runs elevated for it.</summary>
public interface IAdminHelper
{
    AdminAccount Account { get; }

    /// <summary>The helper is beside the program.</summary>
    bool HasProgram { get; }

    /// <summary>Windows' policy gives each elevation a sign-in of its own (it asks for credentials, or uses an account of its own).</summary>
    bool HasOwnSignIn { get; }

    /// <summary>The session of this user's elevated programs, when Windows says it.</summary>
    string? ElevatedSession { get; }

    /// <summary>What the registered task is, read without elevation. Not on the bar's thread.</summary>
    ElevatedTaskCheck Check();

    /// <summary>Starts the task, only when it is as registered. Not on the bar's thread.</summary>
    bool Start();

    /// <summary>What the helper left the last time.</summary>
    ElevatedState ReadState();

    /// <summary>Runs the helper after Windows' own question; none when the user said no.</summary>
    Task<ElevatedExit?> RegisterAsync();

    Task<ElevatedExit?> UnregisterAsync();
}

/// <inheritdoc />
internal sealed class AdminHelper(string dataFolder) : IAdminHelper
{
    private const int Declined = 1223; // ERROR_CANCELLED

    private static readonly string Version = typeof(AdminHelper).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    private readonly string _programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private readonly string _sid = Sid();

    public AdminAccount Account { get; } = TokenFacts.Split() switch
    {
        TokenSplit.Limited => AdminAccount.Administrator,
        TokenSplit.Elevated => AdminAccount.BarIsElevated,
        _ => TokenFacts.IsElevated() ? AdminAccount.OneSession : AdminAccount.Standard,
    };

    public bool HasProgram => File.Exists(Program);

    public string? ElevatedSession => TokenFacts.LinkedSession();

    public bool HasOwnSignIn
    {
        get
        {
            try
            {
                using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var policy = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
                return policy?.GetValue("ConsentPromptBehaviorAdmin") is 1 or 3 || policy?.GetValue("TypeOfAdminApprovalMode") is 2;
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }
    }

    private static string Program => Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, ElevatedNames.Exe);

    public ElevatedTaskCheck Check() => WithTask(task => Told((string)task.Xml), new ElevatedTaskCheck(ElevatedTaskKind.None));

    public bool Start() => WithTask(
        task =>
        {
            if (Told((string)task.Xml).Kind is not (ElevatedTaskKind.Current or ElevatedTaskKind.OtherVersion))
            {
                return false;
            }

            task.Run(null);
            return true;
        },
        false);

    public ElevatedState ReadState()
    {
        try
        {
            var file = new FileInfo(ElevatedNames.StateFile(_programFiles, _sid));
            return file.Exists ? ElevatedState.From(File.ReadAllBytes(file.FullName)) : ElevatedState.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ElevatedState.Empty; // being replaced: the next look has it
        }
    }

    public Task<ElevatedExit?> RegisterAsync() =>
        ElevatedNames.RunArguments(dataFolder) is null ? Task.FromResult<ElevatedExit?>(ElevatedExit.WrongFolder) : ElevateAsync(ElevatedNames.Register, dataFolder, _sid);

    public Task<ElevatedExit?> UnregisterAsync() => ElevateAsync(ElevatedNames.Unregister, _sid);

    private static async Task<ElevatedExit?> ElevateAsync(params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(Program) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = await Task.Run(() => Process.Start(start)); // Windows' question holds this call
            if (process is null)
            {
                return ElevatedExit.Failed;
            }

            await process.WaitForExitAsync();
            var exit = (ElevatedExit)process.ExitCode;
            AppLog.Default.Info("Drives", $"The helper for administrator programs ended ({arguments[0]}): {exit}");
            return exit;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Declined)
        {
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            AppLog.Default.Warning("Drives", $"The helper for administrator programs did not start: {ex.Message}");
            return ElevatedExit.Failed;
        }
    }

    private ElevatedTaskCheck Told(string xml) => ElevatedTaskCheck.Of(xml, _programFiles, Version, ElevatedNames.RunArguments(dataFolder), _sid);

    /// <summary>The Task Scheduler's own objects, only while the option's folder is there: without it there is nothing to ask.</summary>
    private T WithTask<T>(Func<dynamic, T> use, T none)
    {
        if (!Directory.Exists(ElevatedNames.Root(_programFiles)) || Type.GetTypeFromProgID("Schedule.Service") is not { } type)
        {
            return none;
        }

        object? service = null;
        try
        {
            service = Activator.CreateInstance(type);
            dynamic scheduler = service!;
            scheduler.Connect();
            return use(scheduler.GetFolder(ElevatedNames.TaskFolder).GetTask(ElevatedNames.TaskName(_sid)));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return none;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            AppLog.Default.Warning("Drives", $"The task for administrator programs could not be read or started: {ex.Message}");
            return none;
        }
        finally
        {
            if (service is not null)
            {
                Marshal.ReleaseComObject(service);
            }
        }
    }

    private static string Sid()
    {
        using var user = WindowsIdentity.GetCurrent();
        return user.User?.Value ?? string.Empty;
    }
}
