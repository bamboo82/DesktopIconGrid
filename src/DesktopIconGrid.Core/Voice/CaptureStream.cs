using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Core.Voice;

/// <summary>
/// The chosen microphone's sound as the recogniser reads it (0.17.0 WP3): 16 kHz, 16-bit mono PCM, written by the
/// capture's thread and read by SAPI on one of its own. SAPI takes a read that gives less than it asked for as the end of
/// the input, so <see cref="Read(Span{byte})"/> waits until it can give all of it, and gives less, then 0, only once the
/// stream has ended. System.Speech's wrapper asks for <see cref="Length"/>, <see cref="Position"/> and <see cref="Seek"/>,
/// so they answer without throwing: the length is not known, and a seek stays where it is.
/// </summary>
public sealed class CaptureStream : Stream
{
    /// <summary>The most it holds unread, about 65 seconds of sound (one listening lasts at most 15): past it the oldest goes.</summary>
    public const int MaxBuffered = 2 * 1024 * 1024;

    /// <summary>How long a waiting read sleeps between looks, should a wake-up be missed.</summary>
    private static readonly TimeSpan Recheck = TimeSpan.FromMilliseconds(100);

    private readonly object _gate = new();
    private readonly byte[] _ring = new byte[MaxBuffered];
    private int _head;
    private int _count;
    private long _position;
    private bool _ended;
    private string? _problem;
    private bool _readSizeLogged;
    private bool _dropLogged;

    /// <summary>Why the capture ended before the listening did (the device went away), or <see langword="null"/>.</summary>
    public string? Problem
    {
        get
        {
            lock (_gate)
            {
                return _problem;
            }
        }
    }

    /// <summary>Whether the stream has ended: what is left can still be read, then a read gives 0.</summary>
    public bool HasEnded
    {
        get
        {
            lock (_gate)
            {
                return _ended;
            }
        }
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    /// <summary>−1, not known. System.Speech's wrapper reads it once and, as it is negative, never cuts a read short by it.</summary>
    public override long Length => -1;

    /// <summary>How much has been read. Setting it changes nothing: there is no going back in a microphone.</summary>
    public override long Position
    {
        get
        {
            lock (_gate)
            {
                return _position;
            }
        }

        set
        {
        }
    }

    /// <summary>Adds what the device recorded. After the end it is dropped.</summary>
    public void Append(ReadOnlySpan<byte> sound)
    {
        if (!sound.IsEmpty)
        {
            Add(sound, sound.Length);
        }
    }

    /// <summary>Adds <paramref name="bytes"/> of silence: a packet the device marks silent is time that passed, never skipped.</summary>
    public void AppendSilence(int bytes)
    {
        if (bytes > 0)
        {
            Add(ReadOnlySpan<byte>.Empty, bytes);
        }
    }

    /// <summary>
    /// Ends the stream: a waiting read gets what is left at once, and later reads give 0. Only the first end counts, so a
    /// problem given after a plain end is not taken, and a plain end after a problem keeps it.
    /// </summary>
    public void End(string? problem = null)
    {
        lock (_gate)
        {
            if (!_ended)
            {
                _ended = true;
                _problem = problem;
            }

            Monitor.PulseAll(_gate);
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        lock (_gate)
        {
            if (!_readSizeLogged)
            {
                _readSizeLogged = true;
                AppLog.Default.Debug("Voice", $"The recogniser reads the microphone {buffer.Length} bytes at a time");
            }

            var wanted = Math.Min(buffer.Length, _ring.Length);
            while (_count < wanted && !_ended)
            {
                Monitor.Wait(_gate, Recheck);
            }

            var taken = Math.Min(buffer.Length, _count);
            var first = Math.Min(taken, _ring.Length - _head);
            _ring.AsSpan(_head, first).CopyTo(buffer);
            _ring.AsSpan(0, taken - first).CopyTo(buffer[first..]);
            _head = (_head + taken) % _ring.Length;
            _count -= taken;
            _position += taken;
            return taken;
        }
    }

    /// <summary>Stays where it is and says where that is: SAPI asks, and there is no going back in a microphone.</summary>
    public override long Seek(long offset, SeekOrigin origin) => Position;

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            End(); // whoever disposes it, no read is left waiting
        }

        base.Dispose(disposing);
    }

    /// <summary>Adds <paramref name="length"/> bytes, <paramref name="sound"/>'s or zeros when it is empty, dropping the oldest past the bound.</summary>
    private void Add(ReadOnlySpan<byte> sound, int length)
    {
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            var dropped = 0;
            if (length >= _ring.Length)
            {
                dropped = _count + length - _ring.Length;
                if (!sound.IsEmpty)
                {
                    sound = sound[(length - _ring.Length)..];
                }

                length = _ring.Length;
                _head = 0;
                _count = 0;
            }
            else if (_count + length > _ring.Length)
            {
                dropped = _count + length - _ring.Length;
                _head = (_head + dropped) % _ring.Length;
                _count -= dropped;
            }

            if (dropped > 0 && !_dropLogged)
            {
                _dropLogged = true;
                AppLog.Default.Warning("Voice", $"The recogniser fell behind the microphone: the oldest sound was dropped ({MaxBuffered / (1024 * 1024)} MB are kept at most)");
            }

            var tail = (_head + _count) % _ring.Length;
            var first = Math.Min(length, _ring.Length - tail);
            if (sound.IsEmpty)
            {
                _ring.AsSpan(tail, first).Clear();
                _ring.AsSpan(0, length - first).Clear();
            }
            else
            {
                sound[..first].CopyTo(_ring.AsSpan(tail));
                sound[first..].CopyTo(_ring);
            }

            _count += length;
            Monitor.PulseAll(_gate);
        }
    }
}
