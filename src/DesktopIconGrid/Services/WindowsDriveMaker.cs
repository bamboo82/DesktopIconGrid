using System.Runtime.InteropServices;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Drives;
using Microsoft.Win32;

namespace DesktopIconGrid.Services;

/// <summary>
/// Windows' calls for the drive list (0.20.0 plan 52 WP1). A virtual drive is a definition of this sign-in
/// (<c>DefineDosDevice</c>), removed only with its exact path. A network drive is a connection of this sign-in
/// (<c>WNetAddConnection2</c> with no flags): Windows does not keep it for the next sign-in, shows no password window of
/// its own and saves no password. No program is started, so no password is ever on a command line.
/// </summary>
internal sealed partial class WindowsDriveMaker : IDriveMaker
{
    private const uint RemoveDefinition = 0x2;
    private const uint ExactMatchOnRemove = 0x4;
    private const int TypeDisk = 1;
    private const int NotConnected = 2250;
    private const int ConnectionUnavailable = 1201;

    public DriveLook Look(char letter)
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

    public int Make(DriveMapping mapping, string? user, string? password)
    {
        if (mapping.Kind == DriveKind.Subst)
        {
            return !System.IO.Directory.Exists(mapping.Path) ? 3
                : DefineDosDevice(0, mapping.Drive, mapping.Path) ? 0 : Marshal.GetLastPInvokeError();
        }

        var resource = new NetResource { Type = TypeDisk, LocalName = mapping.Drive, RemoteName = mapping.Path };
        return WNetAddConnection2(ref resource, password, user, 0);
    }

    public int Remove(DriveMapping mapping, bool force)
    {
        if (mapping.Kind == DriveKind.Subst)
        {
            return DefineDosDevice(RemoveDefinition | ExactMatchOnRemove, mapping.Drive, mapping.Path) ? 0 : Marshal.GetLastPInvokeError();
        }

        var code = WNetCancelConnection2(mapping.Drive, 0, force);
        return code == NotConnected ? 0 : code;
    }

    /// <summary>
    /// The label Explorer shows, for this Windows user only: <c>_LabelFromReg</c> under <c>MountPoints2</c>, where Explorer
    /// keeps a mapped drive's new name, by the network path or a virtual drive's letter. Of four per-user keys tried on a
    /// real virtual drive (CI run 359) it is the only one the shell reads there. Only a label this list wrote is taken
    /// away: the value is marked beside it.
    /// </summary>
    public void Label(DriveMapping mapping, string label)
    {
        const string Mark = "DesktopIconGrid";
        var (path, value) = LabelKey(mapping);
        try
        {
            if (label.Length > 0)
            {
                using var key = Registry.CurrentUser.CreateSubKey(path);
                if (string.Equals(key.GetValue(value) as string, label, StringComparison.Ordinal))
                {
                    return;
                }

                key.SetValue(value, label);
                key.SetValue(Mark, label);
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(path, writable: true);
                if (key?.GetValue(Mark) is not string ours)
                {
                    return;
                }

                if (string.Equals(key.GetValue(value) as string, ours, StringComparison.Ordinal))
                {
                    key.DeleteValue(value, throwOnMissingValue: false);
                }

                key.DeleteValue(Mark, throwOnMissingValue: false);
            }

            SHChangeNotify(0x2000, 0x5, mapping.Drive + "\\", 0); // SHCNE_UPDATEITEM, SHCNF_PATHW: Explorer reads the name again
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException)
        {
            AppLog.Default.Debug("Drives", $"The label of {mapping.Drive} was not changed: {ex.GetType().Name}");
        }
    }

    internal static (string Path, string Value) LabelKey(DriveMapping mapping) =>
        (@"Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\" + (mapping.Kind == DriveKind.Network ? mapping.Path.Replace('\\', '#') : mapping.Letter.ToString()), "_LabelFromReg");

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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void SHChangeNotify(int id, uint flags, string item, nint other);
}
