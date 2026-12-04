using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Voice;
using DesktopIconGrid.Resources;

namespace DesktopIconGrid.Services;

/// <summary>A recording device opened for one listening (0.17.0 WP3); disposing it closes the device.</summary>
public interface IMicrophoneCapture : IDisposable
{
    /// <summary>What the device records, as the recogniser reads it.</summary>
    CaptureStream Stream { get; }

    /// <summary>Stops the capture and ends the stream at once, without waiting for the device to close (Dispose waits).</summary>
    void Stop();
}

/// <summary>
/// One recording device opened for one listening (0.17.0 WP3): Core Audio in shared mode, asked for 16 kHz, 16-bit mono
/// PCM, which Windows converts the device's own format to (<c>AUTOCONVERTPCM</c>), read every 10 ms on a thread of its own
/// into a <see cref="CaptureStream"/>. Nothing is kept: the sound goes to the recogniser only. It is opened only when a
/// listening starts and closed when it ends, never at start, in Settings or between listenings.
/// </summary>
public sealed class MicrophoneCapture : IMicrophoneCapture
{
    /// <summary>The format the recogniser is given: 16 kHz, 16-bit, mono.</summary>
    public const int SampleRate = 16000;

    public const int BitsPerSample = 16;

    public const int Channels = 1;

    private const int BlockAlign = Channels * BitsPerSample / 8;

    private const int SharedMode = 0;
    private const ushort FormatPcm = 1;

    /// <summary><c>AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY</c>: Windows converts to the format asked for.</summary>
    private const uint ConvertFlags = 0x80000000 | 0x08000000;

    /// <summary><c>AUDCLNT_BUFFERFLAGS_SILENT</c>: the packet is silence, whatever its bytes say.</summary>
    private const uint SilentPacket = 0x2;

    /// <summary><c>AUDCLNT_E_DEVICE_INVALIDATED</c>: the device was unplugged or turned off while in use.</summary>
    private const int DeviceInvalidated = unchecked((int)0x88890004);

    /// <summary>The shared buffer Windows fills between two looks: 200 ms, in 100-nanosecond units.</summary>
    private const long BufferDuration = 2_000_000;

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(10);

    private static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(2);

    private readonly string _id;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private readonly ManualResetEventSlim _stop = new();
    private Exception? _openFailure;

    private MicrophoneCapture(string id)
    {
        _id = id;
        _thread = new Thread(Run) { IsBackground = true, Name = "Voice microphone" };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    public CaptureStream Stream { get; } = new();

    /// <summary>
    /// Opens <paramref name="id"/>'s device and starts capturing, or throws with Windows' reason (no such device, one in
    /// exclusive use, the privacy switch); the caller says it in the window as a problem.
    /// </summary>
    public static MicrophoneCapture Open(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        var capture = new MicrophoneCapture(id);
        capture._thread.Start();
        if (!capture._ready.Wait(OpenLimit))
        {
            capture.Dispose();
            throw new TimeoutException("The microphone did not open within 5 seconds.");
        }

        if (capture._openFailure is { } failure)
        {
            capture.Dispose();
            ExceptionDispatchInfo.Throw(failure);
        }

        return capture;
    }

    public void Stop()
    {
        _stop.Set();
        Stream.End();
    }

    public void Dispose()
    {
        Stop();
        if (Thread.CurrentThread != _thread && _thread.IsAlive && !_thread.Join(CloseLimit))
        {
            AppLog.Default.Warning("Voice", "The microphone took more than 2 seconds to close");
            return; // its thread still uses the events
        }

        _ready.Dispose();
        _stop.Dispose();
    }

    /// <summary>The capture's thread: opens the device, copies its packets into the stream until stopped, and closes it.</summary>
    private void Run()
    {
        object? enumerator = null;
        CoreAudio.IMMDevice? device = null;
        object? client = null;
        object? service = null;
        var started = false;
        try
        {
            enumerator = CoreAudio.NewEnumerator();
            Marshal.ThrowExceptionForHR(((CoreAudio.IMMDeviceEnumerator)enumerator).GetDevice(_id, out device));
            if (device is null)
            {
                throw new InvalidOperationException("Windows has no recording device with this id.");
            }

            var clientId = typeof(CoreAudio.IAudioClient).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref clientId, CoreAudio.ClsCtxAll, IntPtr.Zero, out client));
            var audio = (CoreAudio.IAudioClient)client;
            var format = new CoreAudio.WAVEFORMATEX
            {
                wFormatTag = FormatPcm,
                nChannels = Channels,
                nSamplesPerSec = SampleRate,
                nAvgBytesPerSec = SampleRate * BlockAlign,
                nBlockAlign = BlockAlign,
                wBitsPerSample = BitsPerSample,
                cbSize = 0,
            };
            Marshal.ThrowExceptionForHR(audio.Initialize(SharedMode, ConvertFlags, BufferDuration, 0, ref format, IntPtr.Zero));
            var captureId = typeof(CoreAudio.IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(audio.GetService(ref captureId, out service));
            var packets = (CoreAudio.IAudioCaptureClient)service;
            Marshal.ThrowExceptionForHR(audio.Start());
            started = true;
            _ready.Set();

            var copy = Array.Empty<byte>();
            while (!_stop.Wait(Poll))
            {
                Drain(packets, ref copy);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!started)
            {
                _openFailure = ex;
                _ready.Set();
            }
            else
            {
                AppLog.Default.Warning("Voice", $"The microphone stopped while listening: {ex.Message}");
                Stream.End(ex.HResult == DeviceInvalidated ? Strings.Voice_MicrophoneGone : ex.Message);
            }
        }
        finally
        {
            if (started && client is CoreAudio.IAudioClient audio)
            {
                _ = audio.Stop(); // whatever it answers, the device is closed below
            }

            Stream.End();
            CoreAudio.Release(service);
            CoreAudio.Release(client);
            CoreAudio.Release(device);
            CoreAudio.Release(enumerator);
        }
    }

    /// <summary>Copies every packet waiting into the stream; a silent one as zeros of its length.</summary>
    private void Drain(CoreAudio.IAudioCaptureClient packets, ref byte[] copy)
    {
        Marshal.ThrowExceptionForHR(packets.GetNextPacketSize(out var waiting));
        while (waiting > 0)
        {
            Marshal.ThrowExceptionForHR(packets.GetBuffer(out var data, out var frames, out var flags, out _, out _));
            if (frames == 0)
            {
                return; // AUDCLNT_S_BUFFER_EMPTY: nothing to release
            }

            var bytes = checked((int)frames * BlockAlign);
            if ((flags & SilentPacket) != 0)
            {
                Stream.AppendSilence(bytes);
            }
            else
            {
                if (copy.Length < bytes)
                {
                    copy = new byte[bytes];
                }

                Marshal.Copy(data, copy, 0, bytes);
                Stream.Append(copy.AsSpan(0, bytes));
            }

            Marshal.ThrowExceptionForHR(packets.ReleaseBuffer(frames));
            Marshal.ThrowExceptionForHR(packets.GetNextPacketSize(out waiting));
        }
    }
}
