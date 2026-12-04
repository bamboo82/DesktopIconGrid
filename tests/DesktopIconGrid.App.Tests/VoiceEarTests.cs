using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Voice;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using Xunit.Abstractions;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.17.0 WP3: the ear with the chosen microphone, through its seams: which device it opens, and that every way a
/// listening ends stops the capture and ends the stream before the recogniser goes, so no read is left waiting. CI has no
/// recording device; where the runner has a desktop recogniser and a voice, a phrase spoken by Windows' synthesizer goes
/// through the stream to the real recogniser.
/// </summary>
public sealed class VoiceEarTests(ITestOutputHelper output)
{
    private static readonly CaptureDevice Realtek = new("{0.0.1.00000000}.{aaaa}", "麥克風 (Realtek(R) Audio)");
    private static readonly CaptureDevice Headset = new("{0.0.1.00000000}.{bbbb}", "Headset Microphone (USB Audio)");

    private static readonly string[] Phrases = ["Notepad", "Calculator", "Paint"];

    /// <summary>What happened, in order, from every thread.</summary>
    private sealed class Journal
    {
        private readonly List<string> _lines = [];

        public void Add(string line)
        {
            lock (_lines)
            {
                _lines.Add(line);
            }
        }

        public List<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        /// <summary>Where <paramref name="start"/> first is; fails when it never happened.</summary>
        public int IndexOf(string start)
        {
            var lines = Lines;
            var at = lines.FindIndex(line => line.StartsWith(start, StringComparison.Ordinal));
            Assert.True(at >= 0, $"\"{start}\" never happened: {string.Join(" | ", lines)}");
            return at;
        }
    }

    private sealed class Devices(CaptureDevice? windowsDefault, params CaptureDevice[] active) : ICaptureDevices
    {
        public CaptureDevice? Default() => windowsDefault;

        public IReadOnlyList<CaptureDevice> Active() => active;

        public CaptureDevice? ActiveById(string id) => active.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A device opened for one listening: its sound is what a test appends.</summary>
    private sealed class FakeCapture(Journal journal) : IMicrophoneCapture
    {
        public CaptureStream Stream { get; } = new();

        public void Stop()
        {
            journal.Add("capture stopped");
            Stream.End();
        }

        public void Dispose()
        {
            Stop();
            journal.Add("capture closed");
        }
    }

    /// <summary>
    /// The recogniser as SAPI behaves towards the ear: it reads the stream it was given on a thread of its own until the
    /// stream ends (a short read is the end of its input), and a cancel alone does not free a read that waits.
    /// </summary>
    private sealed class FakeEngine(Journal journal) : IRecognitionEngine
    {
        private Thread? _reader;

        public CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("en-US");

        /// <summary>How many of the phrases it takes; all of them when <see langword="null"/>.</summary>
        public int? Takes { get; set; }

        /// <summary>What it answers once it has read <see cref="AnswerAfter"/> bytes (with the default microphone, at once).</summary>
        public IReadOnlyList<VoiceHeard>? Answer { get; set; }

        public int AnswerAfter { get; set; } = 3200;

        /// <summary>It gives up as at its silence limit after this long, its read still waiting.</summary>
        public TimeSpan? SilenceAfter { get; set; }

        public Exception? Failure { get; set; }

        public Exception? StreamRefused { get; set; }

        public Stream? Sound { get; private set; }

        public bool UsedDefault { get; private set; }

        /// <summary>Set once its reader is waiting in its first read.</summary>
        public ManualResetEventSlim Reading { get; } = new();

        public int Load(IReadOnlyList<string> phrases)
        {
            journal.Add("load");
            return Takes ?? phrases.Count;
        }

        public void UseDefaultMicrophone()
        {
            journal.Add("default microphone");
            UsedDefault = true;
        }

        public void UseStream(Stream sound)
        {
            journal.Add("stream");
            if (StreamRefused is { } refused)
            {
                throw refused;
            }

            Sound = sound;
        }

        public Task<IReadOnlyList<VoiceHeard>> RecognizeOnceAsync(TimeSpan silenceLimit, int maxAlternates)
        {
            journal.Add("listen");
            if (Failure is { } failure)
            {
                return Task.FromException<IReadOnlyList<VoiceHeard>>(failure);
            }

            if (Sound is not { } sound)
            {
                return Task.FromResult(Answer ?? []);
            }

            var done = new TaskCompletionSource<IReadOnlyList<VoiceHeard>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _reader = new Thread(() =>
            {
                var buffer = new byte[3200];
                var total = 0;
                while (true)
                {
                    Reading.Set();
                    var count = sound.Read(buffer, 0, buffer.Length);
                    total += count;
                    if (Answer is { } answer && total >= AnswerAfter)
                    {
                        done.TrySetResult(answer);
                        return;
                    }

                    if (count < buffer.Length)
                    {
                        journal.Add("read to the end");
                        done.TrySetResult([]); // the end of its input: nothing heard
                        return;
                    }
                }
            }) { IsBackground = true, Name = "Fake recogniser" };
            _reader.Start();
            if (SilenceAfter is { } after)
            {
                _ = Task.Delay(after).ContinueWith(_ => done.TrySetResult([]), TaskScheduler.Default);
            }

            return done.Task;
        }

        public void Cancel() => journal.Add("cancel");

        /// <summary>SAPI waits for its reader as it goes: a read still waiting here would keep it.</summary>
        public void Dispose()
        {
            var readerDone = _reader?.Join(TimeSpan.FromSeconds(2)) ?? true;
            journal.Add($"engine disposed; stream ended: {(Sound as CaptureStream)?.HasEnded ?? true}; reads done: {readerDone}");
        }
    }

    private sealed record Setup(VoiceEar Ear, FakeEngine Engine, Journal Journal, List<string> Opened, Func<FakeCapture?> Capture);

    private static Setup Ear(Action<FakeEngine>? engine = null, Func<string, IMicrophoneCapture>? open = null, Action<FakeCapture>? filled = null)
    {
        var journal = new Journal();
        var fake = new FakeEngine(journal);
        engine?.Invoke(fake);
        var opened = new List<string>();
        FakeCapture? capture = null;
        var ear = new VoiceEar(
            new Devices(Realtek, Realtek, Headset),
            open ?? (id =>
            {
                opened.Add(id);
                journal.Add("capture opened");
                capture = new FakeCapture(journal);
                filled?.Invoke(capture);
                return capture;
            }),
            _ => fake);
        return new Setup(ear, fake, journal, opened, () => capture);
    }

    /// <summary>The capture stopped, and its stream ended, before the recogniser went; no read left waiting.</summary>
    private static void EndedInOrder(Journal journal)
    {
        Assert.True(journal.IndexOf("capture stopped") < journal.IndexOf("engine disposed"), string.Join(" | ", journal.Lines));
        Assert.True(journal.IndexOf("capture closed") < journal.IndexOf("engine disposed"), string.Join(" | ", journal.Lines));
        Assert.EndsWith("stream ended: True; reads done: True", journal.Lines[journal.IndexOf("engine disposed")]);
    }

    private static Task<VoiceListenResult> Listen(Setup setup, VoiceMicrophone microphone, CancellationToken cancellation = default) =>
        setup.Ear.ListenAsync("en-US", Phrases, microphone, cancellation).WaitAsync(TimeSpan.FromSeconds(10));

    [Fact]
    public async Task The_chosen_device_is_found_by_its_id_opened_and_what_it_records_is_what_the_recogniser_hears()
    {
        var setup = Ear(engine => engine.Answer = [new VoiceHeard(1, 0.91), new VoiceHeard(1, 0.85), new VoiceHeard(0, 0.40)], filled: capture => capture.Stream.Append(new byte[6400]));

        var microphone = setup.Ear.FindMicrophone(Headset.Id.ToUpperInvariant(), "the name it had when chosen");
        Assert.Equal(new VoiceMicrophone(Headset.Id, Headset.Name), microphone);
        var result = await Listen(setup, microphone);

        Assert.Null(result.Problem);
        Assert.Equal([new VoiceHeard(1, 0.91), new VoiceHeard(0, 0.40)], result.Heard); // one per phrase, its best, best first
        Assert.Equal([Headset.Id], setup.Opened);
        Assert.Same(setup.Capture()!.Stream, setup.Engine.Sound);
        Assert.False(setup.Engine.UsedDefault);
        Assert.True(setup.Journal.IndexOf("load") < setup.Journal.IndexOf("capture opened")); // the list first: nothing to hear opens nothing
        EndedInOrder(setup.Journal);
    }

    [Fact]
    public async Task None_chosen_listens_with_Windows_default_as_before_and_opens_no_device()
    {
        var setup = Ear(engine => engine.Answer = [new VoiceHeard(2, 0.9)]);

        var microphone = setup.Ear.FindMicrophone(null, null);
        Assert.Equal(new VoiceMicrophone(null, Realtek.Name), microphone);
        var result = await Listen(setup, microphone);

        Assert.Equal([new VoiceHeard(2, 0.9)], result.Heard);
        Assert.True(setup.Engine.UsedDefault);
        Assert.Empty(setup.Opened);
        Assert.Null(setup.Engine.Sound);
    }

    [Fact]
    public async Task A_chosen_device_that_is_not_connected_gives_way_to_Windows_default_and_is_named()
    {
        var setup = Ear(engine => engine.Answer = []);
        var ear = new VoiceEar(new Devices(Realtek, Realtek), _ => throw new InvalidOperationException("no device is opened"), _ => setup.Engine);

        var microphone = ear.FindMicrophone(Headset.Id, Headset.Name);
        Assert.Equal(new VoiceMicrophone(null, Realtek.Name, Headset.Name), microphone); // the window names both
        var result = await ear.ListenAsync("en-US", Phrases, microphone, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(result.Problem);
        Assert.True(setup.Engine.UsedDefault);
    }

    public static TheoryData<string> WaysToEnd => ["an answer", "silence", "the time limit", "Cancel", "letting go of the hotkey", "an error", "the device going away"];

    [Theory]
    [MemberData(nameof(WaysToEnd))]
    public async Task Every_way_a_listening_ends_stops_the_capture_and_ends_the_stream_before_the_recogniser_goes(string how)
    {
        var setup = Ear(engine =>
        {
            switch (how)
            {
                case "an answer":
                    engine.Answer = [new VoiceHeard(0, 0.95)];
                    break;
                case "silence":
                    engine.SilenceAfter = TimeSpan.FromMilliseconds(150); // its read still waits for sound that never comes
                    break;
                case "an error":
                    engine.Failure = new InvalidOperationException("The recogniser failed.");
                    break;
            }
        }, filled: capture =>
        {
            if (how == "an answer")
            {
                capture.Stream.Append(new byte[3200]);
            }
        });
        using var cancellation = how switch
        {
            "the time limit" => new CancellationTokenSource(TimeSpan.FromMilliseconds(150)), // as VoiceLaunch's 15 seconds
            "letting go of the hotkey" => new CancellationTokenSource(VoiceLaunch.ReleaseGrace), // as VoiceLaunch.Release
            _ => new CancellationTokenSource(),
        };

        var microphone = setup.Ear.FindMicrophone(Headset.Id, Headset.Name);
        var listening = Listen(setup, microphone, cancellation.Token);
        if (how is "Cancel" or "the device going away")
        {
            Assert.True(setup.Engine.Reading.Wait(TimeSpan.FromSeconds(5)), "the recogniser never read");
            await Task.Delay(50); // its read waits for sound
            if (how == "Cancel")
            {
                await cancellation.CancelAsync();
            }
            else
            {
                setup.Capture()!.Stream.End(Strings.Voice_MicrophoneGone); // as the capture does on AUDCLNT_E_DEVICE_INVALIDATED
            }
        }

        var clock = Stopwatch.StartNew();
        var result = await listening;
        output.WriteLine($"{how}: ended {clock.ElapsedMilliseconds} ms after; {string.Join(" | ", setup.Journal.Lines)}");

        switch (how)
        {
            case "an answer":
                Assert.Equal([new VoiceHeard(0, 0.95)], result.Heard);
                Assert.Null(result.Problem);
                break;
            case "an error":
                Assert.Equal("The recogniser failed.", result.Problem);
                break;
            case "the device going away":
                Assert.Empty(result.Heard);
                Assert.Equal(Strings.Voice_MicrophoneGone, result.Problem); // said in the window as a problem, not as silence
                break;
            default:
                Assert.Empty(result.Heard);
                Assert.Null(result.Problem);
                break;
        }

        if (how is "the time limit" or "Cancel" or "letting go of the hotkey")
        {
            Assert.True(setup.Journal.IndexOf("capture stopped") < setup.Journal.IndexOf("cancel")); // the stream ends first: a cancel alone may wait on a read
            Assert.True(setup.Journal.IndexOf("read to the end") < setup.Journal.IndexOf("engine disposed")); // the stream's end freed the read
        }

        Assert.Equal([Headset.Id], setup.Opened);
        EndedInOrder(setup.Journal);
    }

    /// <summary>
    /// Review 50 M1: a chosen device that cannot be opened is said in the program's language where Windows' reason is a
    /// known one, and as Windows gives it otherwise; the log keeps Windows' own words. Each case is the exception the open
    /// throws: Windows' codes as <c>Marshal.ThrowExceptionForHR</c> makes them (the privacy switch's E_ACCESSDENIED becomes
    /// an <see cref="UnauthorizedAccessException"/>, "Access is denied."), and the capture's own two. Nothing is listened to.
    /// </summary>
    [Theory]
    [InlineData("privacy switch", nameof(Strings.Voice_MicrophoneBlocked))]
    [InlineData("in exclusive use", nameof(Strings.Voice_MicrophoneInUse))]
    [InlineData("device invalidated", nameof(Strings.Voice_MicrophoneGone))]
    [InlineData("not found", nameof(Strings.Voice_MicrophoneGone))]
    [InlineData("no device for the id", nameof(Strings.Voice_MicrophoneGone))]
    [InlineData("no answer within 5 s", nameof(Strings.Voice_MicrophoneNoAnswer))]
    [InlineData("another reason", null)]
    public async Task A_device_that_cannot_be_opened_is_said_in_the_programs_words_where_Windows_reason_is_a_known_one(string reason, string? said)
    {
        var thrown = reason switch
        {
            "privacy switch" => Marshal.GetExceptionForHR(unchecked((int)0x80070005))!,
            "in exclusive use" => Marshal.GetExceptionForHR(unchecked((int)0x8889000A))!,
            "device invalidated" => Marshal.GetExceptionForHR(unchecked((int)0x88890004))!,
            "not found" => Marshal.GetExceptionForHR(unchecked((int)0x80070490))!,
            "no device for the id" => MicrophoneCapture.NoSuchDevice(),
            "no answer within 5 s" => MicrophoneCapture.NoAnswer(),
            _ => new COMException("The audio service is not running.", unchecked((int)0x88890010)),
        };
        var zhHant = CultureInfo.GetCultureInfo("zh-Hant");
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = zhHant; // the ear says it on a thread of its own: the language flows there
        try
        {
            var since = DateTimeOffset.Now;
            var setup = Ear(open: _ => throw thrown);

            var result = await Listen(setup, setup.Ear.FindMicrophone(Headset.Id, Headset.Name));

            Assert.Equal(said is null ? thrown.Message : Strings.ResourceManager.GetString(said, zhHant), result.Problem);
            Assert.Equal(MicrophoneCapture.ProblemOf(thrown), result.Problem); // the same words as a failure while listening
            Assert.Empty(result.Heard);
            Assert.DoesNotContain(setup.Journal.Lines, line => line is "stream" or "listen" or "default microphone");
            setup.Journal.IndexOf("engine disposed");
            Assert.Contains(AppLog.Default.Snapshot(), entry =>
                entry.Time >= since && entry.Level == LogLevel.Warning && entry.Category == "Voice"
                && entry.Message.Contains(Headset.Name, StringComparison.Ordinal)
                && entry.Message.EndsWith($"{thrown.GetType().Name} 0x{thrown.HResult:X8}: {thrown.Message}", StringComparison.Ordinal));
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void Windows_reasons_are_said_in_the_programs_words_in_each_language()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-Hant");
            Assert.Equal("Windows 不允許桌面應用程式使用麥克風：Windows 設定 → 隱私權與安全性 → 麥克風。", MicrophoneCapture.ProblemOf(new UnauthorizedAccessException()));
            Assert.Equal("另一個程式正在獨占使用這個麥克風。", MicrophoneCapture.ProblemOf(Marshal.GetExceptionForHR(unchecked((int)0x8889000A))!));
            Assert.Equal("麥克風在 5 秒內沒有回應。", MicrophoneCapture.ProblemOf(MicrophoneCapture.NoAnswer()));
            Assert.Equal("麥克風已中斷連接。", MicrophoneCapture.ProblemOf(MicrophoneCapture.NoSuchDevice()));

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-Hans");
            Assert.Equal("Windows 不允许桌面应用使用麦克风：Windows 设置 → 隐私和安全性 → 麦克风。", MicrophoneCapture.ProblemOf(new UnauthorizedAccessException()));
            Assert.Equal("另一个程序正在独占使用这个麦克风。", MicrophoneCapture.ProblemOf(Marshal.GetExceptionForHR(unchecked((int)0x8889000A))!));
            Assert.Equal("麦克风在 5 秒内没有响应。", MicrophoneCapture.ProblemOf(MicrophoneCapture.NoAnswer()));

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("Windows does not let desktop apps use the microphone: Windows Settings → Privacy & security → Microphone.", MicrophoneCapture.ProblemOf(new UnauthorizedAccessException()));
            Assert.Equal("Another program is using this microphone on its own.", MicrophoneCapture.ProblemOf(Marshal.GetExceptionForHR(unchecked((int)0x8889000A))!));
            Assert.Equal("The microphone did not respond within 5 seconds.", MicrophoneCapture.ProblemOf(MicrophoneCapture.NoAnswer()));
            Assert.Equal("The microphone was disconnected.", MicrophoneCapture.ProblemOf(Marshal.GetExceptionForHR(unchecked((int)0x88890004))!));
            Assert.Equal("Exception from HRESULT: 0x88890008", MicrophoneCapture.ProblemOf(new COMException("Exception from HRESULT: 0x88890008", unchecked((int)0x88890008))));
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public async Task A_stream_the_recogniser_refuses_closes_the_device_before_the_recogniser_goes()
    {
        var setup = Ear(engine => engine.StreamRefused = new ArgumentException("The audio format is not supported."));

        var result = await Listen(setup, setup.Ear.FindMicrophone(Headset.Id, Headset.Name));

        Assert.Equal("The audio format is not supported.", result.Problem);
        Assert.True(setup.Journal.IndexOf("capture closed") < setup.Journal.IndexOf("engine disposed"));
    }

    [Fact]
    public async Task With_nothing_the_recogniser_can_hear_no_device_is_opened()
    {
        var setup = Ear(engine => engine.Takes = 0);

        var result = await Listen(setup, setup.Ear.FindMicrophone(Headset.Id, Headset.Name));

        Assert.Equal(Strings.Voice_NoNamesTaken, result.Problem);
        Assert.Empty(setup.Opened);
    }

    /// <summary>A "microphone" that plays a recording at real-time pace in 20 ms pieces, then silence until it is stopped.</summary>
    private sealed class PlayedCapture : IMicrophoneCapture
    {
        private const int Piece = 640; // 20 ms of 16 kHz, 16-bit mono
        private readonly Thread _thread;
        private volatile bool _stopped;

        public PlayedCapture(byte[] sound)
        {
            _thread = new Thread(() =>
            {
                var clock = Stopwatch.StartNew();
                for (var at = 0L; !_stopped && clock.Elapsed < TimeSpan.FromSeconds(30); at += Piece)
                {
                    var due = TimeSpan.FromMilliseconds(at / Piece * 20.0);
                    if (due > clock.Elapsed)
                    {
                        Thread.Sleep(due - clock.Elapsed);
                    }

                    if (at < sound.Length)
                    {
                        Stream.Append(sound.AsSpan((int)at, (int)Math.Min(Piece, sound.Length - at)));
                    }
                    else
                    {
                        Stream.AppendSilence(Piece);
                    }
                }
            }) { IsBackground = true, Name = "Played microphone" };
            _thread.Start();
        }

        public CaptureStream Stream { get; } = new();

        public void Stop()
        {
            _stopped = true;
            Stream.End();
        }

        public void Dispose()
        {
            Stop();
            _thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    /// <summary>The real recogniser, with the sizes it reads the stream in written down.</summary>
    private sealed class ReadSizes(IRecognitionEngine inner) : IRecognitionEngine
    {
        public List<int> Asked { get; } = [];

        public CultureInfo Culture => inner.Culture;

        public int Load(IReadOnlyList<string> phrases) => inner.Load(phrases);

        public void UseDefaultMicrophone() => inner.UseDefaultMicrophone();

        public void UseStream(Stream sound) => inner.UseStream(new Counted(sound, Asked));

        public Task<IReadOnlyList<VoiceHeard>> RecognizeOnceAsync(TimeSpan silenceLimit, int maxAlternates) => inner.RecognizeOnceAsync(silenceLimit, maxAlternates);

        public void Cancel() => inner.Cancel();

        public void Dispose() => inner.Dispose();

        private sealed class Counted(Stream inner, List<int> asked) : Stream
        {
            public override bool CanRead => inner.CanRead;

            public override bool CanSeek => inner.CanSeek;

            public override bool CanWrite => inner.CanWrite;

            public override long Length => inner.Length;

            public override long Position { get => inner.Position; set => inner.Position = value; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                lock (asked)
                {
                    asked.Add(count);
                }

                return inner.Read(buffer, offset, count);
            }

            public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

            public override void Flush() => inner.Flush();

            public override void SetLength(long value) => inner.SetLength(value);

            public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        }
    }

    [Fact]
    public async Task A_phrase_played_through_the_stream_is_heard_by_Windows_recogniser_where_the_runner_has_one()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Which recogniser and voice this PC has: both are needed, in one language.
        IReadOnlyList<RecognizerInfo> recognisers;
        IReadOnlyList<InstalledVoice> voices;
        try
        {
            recognisers = SpeechRecognitionEngine.InstalledRecognizers();
            using var probe = new SpeechSynthesizer();
            voices = probe.GetInstalledVoices().Where(v => v.Enabled).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            output.WriteLine($"Returned early: no speech on this runner ({ex.GetType().Name}: {ex.Message})");
            return;
        }

        output.WriteLine($"Recognisers: {string.Join(", ", recognisers.Select(r => r.Culture.Name))}; voices: {string.Join(", ", voices.Select(v => $"{v.VoiceInfo.Name} ({v.VoiceInfo.Culture.Name})"))}");
        var pair = recognisers
            .Select(r => (Recogniser: r, Voice: voices.FirstOrDefault(v => v.VoiceInfo.Culture.Name == r.Culture.Name)))
            .OrderByDescending(p => p.Recogniser.Culture.Name == "en-US")
            .FirstOrDefault(p => p.Voice is not null);
        if (pair.Voice is null)
        {
            output.WriteLine("Returned early: no recogniser with a voice of its language on this runner");
            return;
        }

        // "Calculator" in the voice, as 16 kHz, 16-bit mono PCM, with a moment of silence before it.
        byte[] sound;
        using (var synthesizer = new SpeechSynthesizer())
        using (var spoken = new MemoryStream())
        {
            synthesizer.SelectVoice(pair.Voice.VoiceInfo.Name);
            synthesizer.SetOutputToAudioStream(spoken, new SpeechAudioFormatInfo(MicrophoneCapture.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            synthesizer.Speak("Calculator");
            synthesizer.SetOutputToNull();
            sound = [.. new byte[9600], .. spoken.ToArray()];
        }

        output.WriteLine($"{pair.Recogniser.Culture.Name}: {pair.Voice.VoiceInfo.Name} said it in {sound.Length / 32} ms");
        var engine = new ReadSizes(new SapiEngine(pair.Recogniser.Culture));
        PlayedCapture? played = null;
        var ear = new VoiceEar(
            new Devices(null, new CaptureDevice("{test}", "A recording")),
            _ => played = new PlayedCapture(sound),
            _ => engine);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var clock = Stopwatch.StartNew();
        var result = await ear.ListenAsync(pair.Recogniser.Culture.Name, Phrases, new VoiceMicrophone("{test}", "A recording"), limit.Token).WaitAsync(TimeSpan.FromSeconds(40));
        output.WriteLine($"Heard {string.Join(", ", result.Heard.Select(h => $"{Phrases[h.Phrase]} at {h.Confidence:0.00}"))} after {clock.ElapsedMilliseconds} ms; problem: {result.Problem ?? "none"}; reads asked for {string.Join(", ", engine.Asked.Distinct())} bytes ({engine.Asked.Count} reads)");

        Assert.Null(result.Problem);
        Assert.False(limit.IsCancellationRequested, "heard nothing within 20 seconds");
        Assert.NotEmpty(result.Heard);
        Assert.Equal(1, result.Heard[0].Phrase);
        Assert.True(played!.Stream.HasEnded); // closed with the listening
    }
}
