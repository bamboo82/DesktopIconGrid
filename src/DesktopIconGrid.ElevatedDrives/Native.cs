using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace DesktopIconGrid.ElevatedDrives;

/// <summary>What the helper asks Windows for, instead of the environment, which is the user's to write.</summary>
internal static class Native
{
    private static readonly Guid ProgramFilesFolder = new("905e63b6-c1bf-494e-b29c-65b732d3d21a");

    public static string SystemRoot { get; private set; } = string.Empty;

    public static string System32 => SystemRoot + @"\System32";

    /// <summary>
    /// Before anything else: DLLs from System32 only, and the inherited environment thrown away. Windows itself fills
    /// <c>%SystemRoot%</c> into paths of DLLs it loads (the network providers behind <c>WNetAddConnection2</c>), and a program of
    /// the user could have set another one.
    /// </summary>
    public static bool Settle()
    {
        var buffer = new char[260];
        var length = GetSystemWindowsDirectory(buffer, (uint)buffer.Length);
        if (!SetDefaultDllDirectories(0x800) || length is < 3 or >= 260)
        {
            return false;
        }

        SystemRoot = new string(buffer, 0, (int)length);
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<object>().OfType<string>().Where(name => name.Length > 0 && name[0] != '=').ToList())
        {
            Environment.SetEnvironmentVariable(name, null);
        }

        Environment.SetEnvironmentVariable("SystemRoot", SystemRoot);
        Environment.SetEnvironmentVariable("windir", SystemRoot);
        Environment.SetEnvironmentVariable("SystemDrive", SystemRoot[..2]);
        Environment.SetEnvironmentVariable("Path", System32);
        return true;
    }

    public static string? OwnPath()
    {
        var buffer = new char[2048];
        var length = GetModuleFileName(0, buffer, (uint)buffer.Length);
        return length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : null;
    }

    public static string? ProgramFiles()
    {
        if (SHGetKnownFolderPath(in ProgramFilesFolder, 0, 0, out var path) != 0)
        {
            return null;
        }

        var text = Marshal.PtrToStringUni(path);
        Marshal.FreeCoTaskMem(path);
        return text;
    }

    public static string? ProfileOf(nint token)
    {
        var buffer = new char[1024];
        var length = (uint)buffer.Length;
        return GetUserProfileDirectory(token, buffer, ref length) && length > 1 ? new string(buffer, 0, (int)length - 1) : null;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetSystemWindowsDirectoryW", ExactSpelling = true)]
    private static extern uint GetSystemWindowsDirectory([Out] char[] buffer, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleFileNameW", ExactSpelling = true)]
    private static extern uint GetModuleFileName(nint module, [Out] char[] buffer, uint size);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, nint token, out nint path);

    [DllImport("userenv.dll", CharSet = CharSet.Unicode, EntryPoint = "GetUserProfileDirectoryW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserProfileDirectory(nint token, [Out] char[] buffer, ref uint size);
}
