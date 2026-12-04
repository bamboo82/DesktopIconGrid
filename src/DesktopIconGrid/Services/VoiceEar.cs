using System.Globalization;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Voice;

namespace DesktopIconGrid.Services;

/// <summary>What one listening gave: the answers, best first, or why it could not listen.</summary>
public sealed record VoiceListenResult(IReadOnlyList<VoiceHeard> Heard, string? Problem = null);

/// <summary>The recogniser behind voice launch, so tests can stand in for it.</summary>
public interface IVoiceEar
{
    /// <summary>The culture names (<c>zh-TW</c>) of the recognisers this PC has.</summary>
    IReadOnlyList<string> InstalledLanguages();

    /// <summary>
    /// The microphone a listening would use now (0.17.0 WP3): the chosen one when it is connected, else Windows' default.
    /// It only reads names and states: no device is opened.
    /// </summary>
    VoiceMicrophone FindMicrophone(string? chosenId, string? chosenName);

    /// <summary>
    /// Listens with <paramref name="microphone"/> for one of <paramref name="phrases"/>, once, until something was said,
    /// the silence limit, or <paramref name="cancellation"/>; each answer names its phrase by its index in
    /// <paramref name="phrases"/>.
    /// </summary>
    Task<VoiceListenResult> ListenAsync(string language, IReadOnlyList<string> phrases, VoiceMicrophone microphone, CancellationToken cancellation);
}

/// <summary>The recogniser as <see cref="VoiceEar"/> drives it, so tests can stand in for SAPI.</summary>
public interface IRecognitionEngine : IDisposable
{
    /// <summary>The recogniser's language.</summary>
    CultureInfo Culture { get; }

    /// <summary>Gives it the phrases, each to be answered by its index; returns how many it took.</summary>
    int Load(IReadOnlyList<string> phrases);

    /// <summary>Listens with Windows' default recording device, as before 0.17.0.</summary>
    void UseDefaultMicrophone();

    /// <summary>Listens to <paramref name="sound"/>: 16 kHz, 16-bit mono PCM.</summary>
    void UseStream(Stream sound);

    /// <summary>
    /// Listens for one utterance. Its answers, in any order and maybe more than once each; none for silence, for the end
    /// of the sound, or after <see cref="Cancel"/>. Fails with the recogniser's error.
    /// </summary>
    Task<IReadOnlyList<VoiceHeard>> RecognizeOnceAsync(TimeSpan silenceLimit, int maxAlternates);

    /// <summary>Stops a listening under way: its task ends with no answer.</summary>
    void Cancel();
}

/// <summary>
/// The ear of voice launch: Windows' desktop recogniser (<see cref="SapiEngine"/>), one utterance from the chosen
/// microphone or Windows' default, matched against a list of phrases only. Everything runs off the UI thread: making the
/// recogniser, loading the list and opening a microphone take a moment.
/// </summary>
public sealed class VoiceEar : IVoiceEar
{
    /// <summary>How long it waits for speech to begin.</summary>
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(6);

    /// <summary>The most answers taken from one utterance.</summary>
    private const int MaxAlternates = 5;

    private static readonly object CacheGate = new();
    private static IReadOnlyList<string>? _installed;
    private static DateTime _installedAt;

    private readonly ICaptureDevices _devices;
    private readonly Func<string, IMicrophoneCapture> _open;
    private readonly Func<CultureInfo, IRecognitionEngine> _recogniser;

    public VoiceEar()
        : this(new CaptureDevices(), MicrophoneCapture.Open, culture => new SapiEngine(culture))
    {
    }

    /// <summary>With the recording devices, the capture of one of them and the recogniser given (tests).</summary>
    internal VoiceEar(ICaptureDevices devices, Func<string, IMicrophoneCapture> open, Func<CultureInfo, IRecognitionEngine> recogniser)
    {
        _devices = devices;
        _open = open;
        _recogniser = recogniser;
    }

    /// <summary>Read from Windows at most once a minute: a tooltip asks too, and speech packs come and go rarely.</summary>
    public IReadOnlyList<string> InstalledLanguages()
    {
        lock (CacheGate)
        {
            if (_installed is null || DateTime.UtcNow - _installedAt > TimeSpan.FromMinutes(1))
            {
                _installed = ReadInstalledLanguages();
                _installedAt = DateTime.UtcNow;
            }

            return _installed;
        }
    }

    private static IReadOnlyList<string> ReadInstalledLanguages()
    {
        try
        {
            return SpeechRecognitionEngine.InstalledRecognizers().Select(r => r.Culture.Name).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No SAPI on this Windows, or its registry entries are damaged: voice launch says there is no recogniser.
            AppLog.Default.Warning("Voice", $"The speech recognisers could not be listed: {ex.Message}");
            return [];
        }
    }

    public VoiceMicrophone FindMicrophone(string? chosenId, string? chosenName) => VoiceMicrophone.Find(chosenId, chosenName, _devices);

    public Task<VoiceListenResult> ListenAsync(string language, IReadOnlyList<string> phrases, VoiceMicrophone microphone, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(phrases);
        ArgumentNullException.ThrowIfNull(microphone);
        return Task.Run(() => ListenCoreAsync(language, phrases, microphone, cancellation), CancellationToken.None);
    }

    private async Task<VoiceListenResult> ListenCoreAsync(string language, IReadOnlyList<string> phrases, VoiceMicrophone microphone, CancellationToken cancellation)
    {
        IMicrophoneCapture? capture = null;
        try
        {
            using var engine = _recogniser(CultureInfo.GetCultureInfo(language));
            try
            {
                var culture = engine.Culture;
                if (engine.Load(phrases) == 0)
                {
                    return new VoiceListenResult([], DesktopIconGrid.Resources.Strings.Voice_NoNamesTaken);
                }

                if (microphone.Id is { } id)
                {
                    try
                    {
                        capture = _open(id);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // Said in the program's words where Windows' reason is a known one (review 50 M1); the log keeps Windows' own.
                        AppLog.Default.Warning("Voice", $"The chosen microphone \"{microphone.Name}\" could not be opened: {ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
                        return new VoiceListenResult([], MicrophoneCapture.ProblemOf(ex));
                    }

                    engine.UseStream(capture.Stream);
                }
                else
                {
                    engine.UseDefaultMicrophone();
                }

                AppLog.Default.Info("Voice", $"Listening in {culture.Name} with {microphone.Described}");
                var listening = engine.RecognizeOnceAsync(SilenceLimit, MaxAlternates);
                IReadOnlyList<VoiceHeard> answers;
                using (cancellation.Register(() =>
                {
                    capture?.Stop(); // the stream ends first: a cancel alone may wait on a read that waits for sound
                    engine.Cancel();
                }))
                {
                    answers = await listening.ConfigureAwait(false);
                }

                if (capture?.Stream.Problem is { } problem)
                {
                    return new VoiceListenResult([], problem); // the device went away: the end of its sound was no silence
                }

                var heard = answers
                    .GroupBy(a => a.Phrase)
                    .Select(group => new VoiceHeard(group.Key, group.Max(a => a.Confidence)))
                    .OrderByDescending(a => a.Confidence)
                    .ToList();
                AppLog.Default.Info("Voice", $"Heard {heard.Count} answer(s) in {culture.Name}, the best at {(heard.Count > 0 ? heard[0].Confidence : 0):0.00}");
                return new VoiceListenResult(heard);
            }
            finally
            {
                capture?.Dispose(); // every way a listening ends: the capture stopped and the stream ended before the recogniser goes
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No recogniser for the language after all, no default recording device or one in use (SAPI's own words, as
            // before 0.17.0), the audio service stopped, a COM failure: said to the user as it is, never thrown at the bar.
            AppLog.Default.Warning("Voice", $"Listening failed: {ex.GetType().Name}: {ex.Message}");
            return new VoiceListenResult([], ex.Message);
        }
    }
}

/// <summary>
/// Windows' desktop speech recogniser (SAPI, through <c>System.Speech</c>) behind <see cref="IRecognitionEngine"/>: on the
/// device, no online service, matched against a list of phrases only (FEATURES §6.1 has the trial that chose it).
/// </summary>
internal sealed class SapiEngine(CultureInfo culture) : IRecognitionEngine
{
    private readonly SpeechRecognitionEngine _engine = new(culture);

    public CultureInfo Culture => _engine.RecognizerInfo.Culture;

    /// <summary>
    /// Gives the recogniser the phrases as one list, each with its index as its semantic value (review 27 B3a); when it
    /// refuses the list (a phrase it has no pronunciation for, as a recogniser of one language may with another
    /// language's words), each phrase on its own, leaving out the ones it refuses. Returns how many it took.
    /// </summary>
    public int Load(IReadOnlyList<string> phrases)
    {
        if (phrases.Count == 0)
        {
            return 0;
        }

        var culture = Culture;
        try
        {
            var choices = new Choices();
            for (var i = 0; i < phrases.Count; i++)
            {
                choices.Add(new SemanticResultValue(phrases[i], i).ToGrammarBuilder());
            }

            _engine.LoadGrammar(new Grammar(new GrammarBuilder(choices) { Culture = culture }));
            return phrases.Count;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Default.Debug("Voice", $"The list as a whole was refused ({ex.Message}); loading the names one by one");
        }

        _engine.UnloadAllGrammars();
        var taken = 0;
        for (var i = 0; i < phrases.Count; i++)
        {
            try
            {
                _engine.LoadGrammar(new Grammar(new GrammarBuilder(new SemanticResultValue(phrases[i], i)) { Culture = culture }));
                taken++;
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                // Not sayable in this language: it needs an Also say phrase.
            }
        }

        AppLog.Default.Info("Voice", $"{taken} of {phrases.Count} names can be heard in {culture.Name}");
        return taken;
    }

    public void UseDefaultMicrophone() => _engine.SetInputToDefaultAudioDevice();

    public void UseStream(Stream sound) =>
        _engine.SetInputToAudioStream(sound, new SpeechAudioFormatInfo(MicrophoneCapture.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));

    public Task<IReadOnlyList<VoiceHeard>> RecognizeOnceAsync(TimeSpan silenceLimit, int maxAlternates)
    {
        _engine.MaxAlternates = maxAlternates;
        _engine.InitialSilenceTimeout = silenceLimit;
        var done = new TaskCompletionSource<IReadOnlyList<VoiceHeard>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _engine.RecognizeCompleted += (_, e) =>
        {
            if (e.Error is not null)
            {
                done.TrySetException(e.Error);
            }
            else
            {
                done.TrySetResult(e.Cancelled || e.Result is null ? [] : Answers(e.Result));
            }
        };
        _engine.RecognizeAsync(RecognizeMode.Single);
        return done.Task;
    }

    public void Cancel()
    {
        try
        {
            _engine.RecognizeAsyncCancel();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Already finished.
        }
    }

    public void Dispose() => _engine.Dispose();

    /// <summary>
    /// The alternates include the best answer; without any, the answer itself. Each names its phrase by the semantic value
    /// it was loaded with, its index: how the recogniser writes the words does not matter.
    /// </summary>
    private static List<VoiceHeard> Answers(RecognitionResult result) =>
        result.Alternates.Count > 0
            ? result.Alternates.Select(a => new VoiceHeard(IndexOf(a), a.Confidence)).ToList()
            : [new VoiceHeard(IndexOf(result), result.Confidence)];

    /// <summary>The index a phrase was loaded with (<see cref="Load"/>), or -1 for an answer without one.</summary>
    private static int IndexOf(RecognizedPhrase phrase) => phrase.Semantics?.Value is int index ? index : -1;
}
