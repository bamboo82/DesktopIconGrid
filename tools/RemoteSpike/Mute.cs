using System.Runtime.InteropServices;

namespace RemoteSpike;

/// <summary>Whether the sound is muted: how the volume keys' arrival is seen. Documented Core Audio, read only.</summary>
internal static class Mute
{
    public static bool? Read()
    {
        try
        {
            var devices = (IMMDeviceEnumerator)new DeviceEnumerator();
            if (devices.GetDefaultAudioEndpoint(0, 1, out var device) != 0
                || device.Activate(typeof(IAudioEndpointVolume).GUID, 23, 0, out var volume) != 0
                || ((IAudioEndpointVolume)volume).GetMute(out var muted) != 0)
            {
                return null;
            }

            return muted != 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return null;
        }
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator;

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int flow, int state, out nint devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(in Guid id, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object made);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        // The table's order; only the last is called.
        void RegisterControlChangeNotify();

        void UnregisterControlChangeNotify();

        void GetChannelCount();

        void SetMasterVolumeLevel();

        void SetMasterVolumeLevelScalar();

        void GetMasterVolumeLevel();

        void GetMasterVolumeLevelScalar();

        void SetChannelVolumeLevel();

        void SetChannelVolumeLevelScalar();

        void GetChannelVolumeLevel();

        void GetChannelVolumeLevelScalar();

        void SetMute();

        [PreserveSig]
        int GetMute(out int muted);
    }
}
