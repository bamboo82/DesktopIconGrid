namespace DesktopIconGrid.Core.Voice;

/// <summary>A recording device as Windows' sound settings name it: its endpoint id and its name.</summary>
public sealed record CaptureDevice(string Id, string Name);

/// <summary>The recording devices Windows lists (0.17.0 WP3); tests stand in for it.</summary>
public interface ICaptureDevices
{
    /// <summary>The device Windows uses as its default recording device (the one SAPI's default input follows), or none.</summary>
    CaptureDevice? Default();

    /// <summary>Every recording device that is active now (connected and enabled), in Windows' order.</summary>
    IReadOnlyList<CaptureDevice> Active();

    /// <summary><paramref name="id"/>'s device when it is active now, else <see langword="null"/>.</summary>
    CaptureDevice? ActiveById(string id);
}
