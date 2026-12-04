using System.Runtime.InteropServices;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Voice;

namespace DesktopIconGrid.Services;

/// <summary>
/// The recording devices through Core Audio (<c>IMMDeviceEnumerator</c>), declared by hand as
/// <see cref="MicrophoneControl"/> does (no package). It only reads names and states: no device is opened here.
/// </summary>
public sealed class CaptureDevices : ICaptureDevices
{
    private const uint DeviceStateActive = 0x1;
    private const uint StgmRead = 0;

    /// <summary><c>PKEY_Device_FriendlyName</c>: {a45c254e-df1c-4efd-8020-67d146a850e0}, 14, the name the sound settings show.</summary>
    private static readonly NativeMethods.PROPERTYKEY FriendlyName = new() { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };

    public CaptureDevice? Default() => Use(devices =>
    {
        var answer = devices.GetDefaultAudioEndpoint(CoreAudio.ECapture, CoreAudio.ERoleConsole, out var device);
        if (answer != 0 || device is null)
        {
            return null; // none: E_NOTFOUND, or no audio service
        }

        try
        {
            return Describe(device);
        }
        finally
        {
            CoreAudio.Release(device);
        }
    });

    public IReadOnlyList<CaptureDevice> Active() => Use<IReadOnlyList<CaptureDevice>>(devices =>
    {
        var found = new List<CaptureDevice>();
        Marshal.ThrowExceptionForHR(devices.EnumAudioEndpoints(CoreAudio.ECapture, DeviceStateActive, out var collection));
        try
        {
            Marshal.ThrowExceptionForHR(collection.GetCount(out var count));
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var device) != 0 || device is null)
                {
                    continue;
                }

                try
                {
                    if (Describe(device) is { } described)
                    {
                        found.Add(described);
                    }
                }
                finally
                {
                    CoreAudio.Release(device);
                }
            }
        }
        finally
        {
            CoreAudio.Release(collection);
        }

        return found;
    }) ?? [];

    public CaptureDevice? ActiveById(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Use(devices =>
        {
            if (devices.GetDevice(id, out var device) != 0 || device is null)
            {
                return null; // not on this PC (any more)
            }

            try
            {
                return device.GetState(out var state) == 0 && (state & DeviceStateActive) != 0 ? Describe(device) : null;
            }
            finally
            {
                CoreAudio.Release(device);
            }
        });
    }

    /// <summary>The device's id and the name Windows shows; its id stands in for a name it does not have.</summary>
    private static CaptureDevice? Describe(CoreAudio.IMMDevice device)
    {
        if (device.GetId(out var id) != 0 || string.IsNullOrEmpty(id))
        {
            return null;
        }

        string? name = null;
        if (device.OpenPropertyStore(StgmRead, out var store) == 0 && store is not null)
        {
            try
            {
                name = NativeMethods.StringOf(store, FriendlyName);
            }
            finally
            {
                CoreAudio.Release(store);
            }
        }

        return new CaptureDevice(id, string.IsNullOrWhiteSpace(name) ? id : name.Trim());
    }

    private static T? Use<T>(Func<CoreAudio.IMMDeviceEnumerator, T> work)
    {
        object? enumerator = null;
        try
        {
            enumerator = CoreAudio.NewEnumerator();
            return work((CoreAudio.IMMDeviceEnumerator)enumerator);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The audio service stopped, an odd driver: the list is what it could read, the setting stays as it is.
            AppLog.Default.Warning("Voice", $"The recording devices could not be listed: {ex.Message}");
            return default;
        }
        finally
        {
            CoreAudio.Release(enumerator);
        }
    }
}

/// <summary>Core Audio's interfaces as far as the recording devices and their capture use them, declared by hand in vtable order.</summary>
internal static class CoreAudio
{
    public const int ERender = 0;
    public const int ECapture = 1;
    public const int ERoleConsole = 0;
    public const int ERoleMultimedia = 1;
    public const int ERoleCommunications = 2;
    public const uint ClsCtxAll = 23;

    public static object NewEnumerator() =>
        Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), throwOnError: true)!)!;

    public static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com))
        {
            Marshal.ReleaseComObject(com);
        }
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? endpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice? device);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int Item(uint index, out IMMDevice? device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

        [PreserveSig]
        int OpenPropertyStore(uint access, out NativeMethods.IPropertyStore? properties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? id);

        [PreserveSig]
        int GetState(out uint state);
    }

    /// <summary>A PCM format: 16 kHz, 16-bit, mono for the recogniser.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioClient
    {
        [PreserveSig]
        int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, ref WAVEFORMATEX format, IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint frames);

        [PreserveSig]
        int GetStreamLatency(out long latency);

        [PreserveSig]
        int GetCurrentPadding(out uint frames);

        [PreserveSig]
        int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr format);

        [PreserveSig]
        int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong counterPosition);

        [PreserveSig]
        int ReleaseBuffer(uint frames);

        [PreserveSig]
        int GetNextPacketSize(out uint frames);
    }
}
