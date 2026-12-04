using System.Diagnostics;
using DesktopIconGrid.Core.Voice;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// 0.17.0 WP3: the chosen microphone's sound as the recogniser reads it. SAPI takes a short read as the end of the input,
/// so a read waits until it can be filled, and gives less, then nothing, only once the capture has ended.
/// </summary>
public class CaptureStreamTests
{
    private static byte[] Counting(int length, int start = 0) => [.. Enumerable.Range(start, length).Select(i => (byte)(i % 251))];

    /// <summary>Reads on a thread of its own, as SAPI does, so a read that waits can be watched.</summary>
    private static (Thread Thread, Func<(int Count, byte[] Bytes)> Result, ManualResetEventSlim Done) ReadOnThread(CaptureStream stream, int size)
    {
        var buffer = new byte[size];
        var count = -1;
        var done = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            count = stream.Read(buffer, 0, size);
            done.Set();
        }) { IsBackground = true };
        thread.Start();
        return (thread, () => (count, buffer[..Math.Max(0, count)]), done);
    }

    [Fact]
    public void A_read_waits_until_it_can_be_filled()
    {
        using var stream = new CaptureStream();
        var sound = Counting(3200);
        var (_, result, done) = ReadOnThread(stream, 3200);

        stream.Append(sound.AsSpan(0, 1000));
        Assert.False(done.Wait(TimeSpan.FromMilliseconds(250))); // a short read would end the listening

        stream.Append(sound.AsSpan(1000));
        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(3200, result().Count);
        Assert.Equal(sound, result().Bytes);
        Assert.Equal(3200, stream.Position);
    }

    [Fact]
    public void After_the_end_a_read_gives_what_is_left_then_nothing()
    {
        using var stream = new CaptureStream();
        stream.Append(Counting(100));
        stream.End();

        var buffer = new byte[3200];
        Assert.Equal(100, stream.Read(buffer, 0, buffer.Length));
        Assert.Equal(Counting(100), buffer[..100]);
        Assert.Equal(0, stream.Read(buffer, 0, buffer.Length));
        Assert.Equal(0, stream.Read(buffer, 0, buffer.Length));
        Assert.True(stream.HasEnded);
        Assert.Null(stream.Problem);
    }

    [Fact]
    public void Ending_frees_a_waiting_read_within_100_ms()
    {
        using var stream = new CaptureStream();
        stream.Append(Counting(10));
        var (_, result, done) = ReadOnThread(stream, 3200);
        Assert.False(done.Wait(TimeSpan.FromMilliseconds(150))); // waiting for the rest

        var clock = Stopwatch.StartNew();
        stream.End();
        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(clock.ElapsedMilliseconds < 100, $"the read went on {clock.ElapsedMilliseconds} ms after the end");
        Assert.Equal(10, result().Count); // what was there, then the end
    }

    [Fact]
    public void Disposing_ends_it_and_frees_a_waiting_read()
    {
        var stream = new CaptureStream();
        var (_, result, done) = ReadOnThread(stream, 3200);
        Assert.False(done.Wait(TimeSpan.FromMilliseconds(100)));

        stream.Dispose();
        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, result().Count);
        Assert.True(stream.HasEnded);
    }

    [Fact]
    public void Only_the_first_end_counts_with_its_problem()
    {
        using var gone = new CaptureStream();
        gone.End("The microphone was disconnected.");
        gone.End(); // the capture's thread ends it again as it closes
        Assert.Equal("The microphone was disconnected.", gone.Problem);

        using var stopped = new CaptureStream();
        stopped.End(); // a cancel
        stopped.End("too late");
        Assert.Null(stopped.Problem);
    }

    [Fact]
    public void A_silent_packet_is_zeros_of_its_length_never_skipped()
    {
        using var stream = new CaptureStream();
        stream.Append([1, 2, 3]);
        stream.AppendSilence(4);
        stream.Append([5]);
        stream.AppendSilence(0);
        stream.End();

        var buffer = new byte[100];
        var count = stream.Read(buffer, 0, buffer.Length);
        Assert.Equal(new byte[] { 1, 2, 3, 0, 0, 0, 0, 5 }, buffer[..count]);
    }

    [Fact]
    public void Sound_after_the_end_is_dropped()
    {
        using var stream = new CaptureStream();
        stream.Append([1]);
        stream.End();
        stream.Append([2, 3]);
        stream.AppendSilence(5);

        var buffer = new byte[10];
        Assert.Equal(1, stream.Read(buffer, 0, buffer.Length));
        Assert.Equal(0, stream.Read(buffer, 0, buffer.Length));
    }

    [Fact]
    public void Past_the_bound_the_oldest_sound_goes()
    {
        using var stream = new CaptureStream();
        var first = Counting(CaptureStream.MaxBuffered);
        stream.Append(first);
        stream.Append(Counting(10, start: 7)); // nobody read: the oldest 10 bytes go
        stream.End();

        var all = ReadAll(stream);
        Assert.Equal(CaptureStream.MaxBuffered, all.Length);
        Assert.Equal(first[10..], all[..^10]);
        Assert.Equal(Counting(10, start: 7), all[^10..]);
    }

    [Fact]
    public void One_piece_larger_than_the_bound_keeps_its_newest_part()
    {
        using var stream = new CaptureStream();
        stream.Append(Counting(100));
        var large = Counting(CaptureStream.MaxBuffered + 1000, start: 3);
        stream.Append(large);
        stream.End();

        Assert.Equal(large[1000..], ReadAll(stream));
    }

    [Fact]
    public void Sound_keeps_its_order_round_the_ring()
    {
        using var stream = new CaptureStream();
        var written = 0;
        var read = 0;
        var buffer = new byte[48_000];
        for (var round = 0; round < 60; round++) // 60 × 48 000 bytes: past the 2 MB ring more than once
        {
            stream.Append(Counting(48_000, start: written));
            written += 48_000;
            var count = stream.Read(buffer, 0, buffer.Length);
            Assert.Equal(48_000, count);
            Assert.Equal(Counting(count, start: read), buffer[..count]);
            read += count;
        }

        Assert.Equal(written, stream.Position);
    }

    [Fact]
    public void Length_position_and_seek_answer_without_throwing()
    {
        using var stream = new CaptureStream();
        Assert.True(stream.CanRead);
        Assert.False(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.Equal(-1, stream.Length); // never cuts a read short in System.Speech's wrapper
        Assert.Equal(0, stream.Position);

        stream.Append(Counting(20));
        var buffer = new byte[10];
        Assert.Equal(10, stream.Read(buffer, 0, buffer.Length));
        Assert.Equal(10, stream.Position);
        stream.Position = 0; // no going back in a microphone
        Assert.Equal(10, stream.Position);
        Assert.Equal(10, stream.Seek(0, SeekOrigin.Begin));
        Assert.Equal(10, stream.Seek(5, SeekOrigin.Current));
        Assert.Equal(10, stream.Seek(0, SeekOrigin.End));
        stream.Flush();
        Assert.Equal(0, stream.Read(buffer, 0, 0));

        Assert.Throws<NotSupportedException>(() => stream.Write([1], 0, 1));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(5));
    }

    private static byte[] ReadAll(CaptureStream stream)
    {
        using var all = new MemoryStream();
        var buffer = new byte[65_536];
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            all.Write(buffer, 0, count);
        }

        return all.ToArray();
    }
}
