using System.Runtime.InteropServices;
using DesktopIconGrid.Core.Drives;

namespace DesktopIconGrid.Services;

/// <summary>
/// Windows' calls for the drive list (0.20.0 plan 52 WP1). A virtual drive is a definition of this sign-in
/// (<c>DefineDosDevice</c>), removed only with its exact path. A network drive is a connection of this sign-in
/// (<c>WNetAddConnection2</c> with no flags): Windows does not keep it for the next sign-in, shows no password window of
/// its own and saves no password. No program is started, so no password is ever on a command line.
/// Compiled into the app and into the elevated helper (plan 53), whose drives are made the same way.
/// </summary>
internal static class WindowsDriveCalls
{
    private const uint RemoveDefinition = 0x2;
    private const uint ExactMatchOnRemove = 0x4;
    private const int TypeDisk = 1;
    private const int NotConnected = 2250;
    private const int ConnectionUnavailable = 1201;

    public static DriveLook Look(char letter)
    {
        var name = letter + ":";
        var buffer = new char[4096];
        // A list of targets, each ended by NUL; the first is the one in use.
        var device = QueryDosDevice(name, buffer, (uint)buffer.Length) > 0 ? First(buffer) : null;
        string? network = null;
        if (device is null || !device.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            var length = buffer.Length;
            network = WNetGetConnection(name, buffer, ref length) is 0 or ConnectionUnavailable ? First(buffer) : null;
        }

        return DriveLook.From(device, network);
    }

    public static int Make(DriveMapping mapping, string? user, string? password)
    {
        if (mapping.Kind == DriveKind.Subst)
        {
            return !System.IO.Directory.Exists(mapping.Path) ? 3
                : DefineDosDevice(0, mapping.Drive, mapping.Path) ? 0 : Marshal.GetLastPInvokeError();
        }

        var resource = new NetResource { Type = TypeDisk, LocalName = mapping.Drive, RemoteName = mapping.Path };
        return WNetAddConnection2(ref resource, password, user, 0);
    }

    public static int Remove(DriveMapping mapping, bool force)
    {
        if (mapping.Kind == DriveKind.Subst)
        {
            return DefineDosDevice(RemoveDefinition | ExactMatchOnRemove, mapping.Drive, mapping.Path) ? 0 : Marshal.GetLastPInvokeError();
        }

        var code = WNetCancelConnection2(mapping.Drive, 0, force);
        return code == NotConnected ? 0 : code;
    }

    private static string? First(char[] buffer)
    {
        var end = Array.IndexOf(buffer, '\0');
        return end > 0 ? new string(buffer, 0, end) : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public int Scope;
        public int Type;
        public int DisplayType;
        public int Usage;
        public string? LocalName;
        public string? RemoteName;
        public string? Comment;
        public string? Provider;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "DefineDosDeviceW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DefineDosDevice(uint flags, string device, string target);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "QueryDosDeviceW", ExactSpelling = true)]
    private static extern uint QueryDosDevice(string device, [Out] char[] target, uint length);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetAddConnection2W", ExactSpelling = true)]
    private static extern int WNetAddConnection2(ref NetResource resource, string? password, string? user, uint flags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetCancelConnection2W", ExactSpelling = true)]
    private static extern int WNetCancelConnection2(string name, uint flags, [MarshalAs(UnmanagedType.Bool)] bool force);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetGetConnectionW", ExactSpelling = true)]
    private static extern int WNetGetConnection(string local, [Out] char[] remote, ref int length);
}
