using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.SpecialIcons;

/// <summary>Kind ids of the special icons the app knows.</summary>
public static class SpecialIconKinds
{
    public const string CpuUsage = "cpu-usage";
    public const string DiskUsage = "disk-usage";
    /// <summary>Physical memory in use (0.10.0).</summary>
    public const string MemoryUsage = "memory-usage";

    /// <summary>Network throughput, down and up (0.10.0).</summary>
    public const string Network = "network";

    /// <summary>The speakers' volume: wheel to change, click to mute (0.11.0).</summary>
    public const string Volume = "volume";

    /// <summary>The default microphone's mute switch (0.10.0).</summary>
    public const string MicrophoneMute = "microphone-mute";

    /// <summary>Battery charge (0.10.0).</summary>
    public const string Battery = "battery";

    /// <summary>The time, here or in another zone, with a countdown or Pomodoro on a click (0.10.0).</summary>
    public const string Clock = "clock";

    /// <summary>Sends dropped files to another PC of the sync folder (0.10.0).</summary>
    public const string SendToDevice = "send-to-device";

    /// <summary>A click makes the bar listen for one spoken name (voice launch, 0.11.0).</summary>
    public const string Voice = "voice";

    public const string GoogleDriveBucket = "google-drive-bucket";
    public const string SoundReplayer = "sound-replayer";

    /// <summary>Runs a command on a timer or a click and shows its output (0.9.0).</summary>
    public const string CommandTile = "command-tile";

    /// <summary>One of the user's other PCs, from Neighbors (0.18.0 plan 42 WP3): added only from the map's menu.</summary>
    public const string Computer = "computer";

    /// <summary>
    /// This PC's name as a tile (0.19.0 plan 48): every PC draws its own name, so one synced bar tells which PC it is on.
    /// </summary>
    public const string PcName = "pc-name";

    /// <summary>This PC's drive letters for folders and shares (0.20.0 plan 52); the icon holds no settings.</summary>
    public const string Drives = "drives";
}

/// <summary>How a gauge icon draws its percentage.</summary>
public enum GaugeStyle
{
    /// <summary>A ring that fills clockwise with the number in the middle.</summary>
    Ring,

    /// <summary>A horizontal bar under the caption.</summary>
    Bar,

    /// <summary>A large number with the caption beneath.</summary>
    Number,
}

/// <summary>Settings shared by the CPU and disk gauge icons.</summary>
/// <param name="Style">The design.</param>
/// <param name="Drive">Drive root such as <c>C:\</c>; only used by the disk gauge.</param>
public sealed record MonitorIconSettings(GaugeStyle Style, string? Drive)
{
    public const string StyleKey = "style";
    public const string DriveKey = "drive";

    public static MonitorIconSettings From(SpecialIconItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var style = Enum.TryParse<GaugeStyle>(item.GetSetting(StyleKey), ignoreCase: true, out var parsed) ? parsed : GaugeStyle.Ring;
        return new MonitorIconSettings(style, NormalizeDrive(item.GetSetting(DriveKey)));
    }

    public void ApplyTo(SpecialIconItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.SetSetting(StyleKey, Style.ToString().ToLowerInvariant());
        item.SetSetting(DriveKey, Drive);
    }

    /// <summary>"c", "C:", "c:\" and "C:\Users" all become <c>C:\</c>; anything else is <see langword="null"/>.</summary>
    public static string? NormalizeDrive(string? drive)
    {
        var trimmed = drive?.Trim();
        if (string.IsNullOrEmpty(trimmed) || !char.IsAsciiLetter(trimmed[0]))
        {
            return null;
        }

        if (trimmed.Length > 1 && trimmed[1] != ':')
        {
            return null;
        }

        return $"{char.ToUpperInvariant(trimmed[0])}:\\";
    }
}
