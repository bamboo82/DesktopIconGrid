using System.Runtime.InteropServices;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Drives;
using Microsoft.Win32;

namespace DesktopIconGrid.Services;

/// <summary>
/// The drive list's drives in this sign-in (0.20.0 plan 52 WP1): Windows' calls (<see cref="WindowsDriveCalls"/>) and the
/// label Explorer shows.
/// </summary>
internal sealed class WindowsDriveMaker : IDriveMaker
{
    public DriveLook Look(char letter) => WindowsDriveCalls.Look(letter);

    public int Make(DriveMapping mapping, string? user, string? password) => WindowsDriveCalls.Make(mapping, user, password);

    public int Remove(DriveMapping mapping, bool force) => WindowsDriveCalls.Remove(mapping, force);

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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void SHChangeNotify(int id, uint flags, string item, nint other);
}
