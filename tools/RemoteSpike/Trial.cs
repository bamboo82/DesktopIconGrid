using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Windows.Media.Control;

namespace RemoteSpike;

/// <summary>
/// The phone's four buttons and what each finds out, as one line each that can be pasted: yes, no, numbers and program
/// kinds only; never a title, a name, a text or an address.
/// </summary>
internal sealed class Trial(PairCode code) : IRemoteHandler
{
    private readonly object _lock = new();
    private readonly List<string> _lines = [];
    private Task _running = Task.CompletedTask;
    private TaskCompletionSource<bool>? _answer;

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lock)
            {
                return [.. _lines];
            }
        }
    }

    public void Connected(RemoteSession session) => Console.WriteLine("手機已連線。其他的在手機上按。");

    public void Gone(RemoteSession session)
    {
        Console.WriteLine("手機已離線。要再連線，請在手機上重新整理，並輸入新的數字：");
        code.Next();
    }

    public void Message(RemoteSession session, JsonObject message)
    {
        switch (RemoteServer.Text(message, "type"))
        {
            case "ping":
                _ = session.SendAsync(new JsonObject { ["type"] = "pong", ["n"] = RemoteServer.Number(message, "n", 1000) });
                break;
            case "facts":
                Result(session, "R1 " + string.Join(' ', new[] { "android", "chrome", "secure", "standalone", "clipboardWrite", "clipboardRead", "gyroscope", "wakeLock", "serviceWorker", "install" }
                    .Select(name => $"{name}={Plain(message[name])}")) + " wss=ok");
                break;
            case "rtt":
                Result(session, string.Create(CultureInfo.InvariantCulture, $"R2 roundtrip ms median={RemoteServer.Number(message, "median", 9999):0.0} p95={RemoteServer.Number(message, "p95", 9999):0.0} worst={RemoteServer.Number(message, "worst", 9999):0.0} of 200"));
                _ = session.SayAsync("第 1 項完成");
                break;
            case "answer":
                _answer?.TrySetResult(message["yes"] is JsonValue yes && yes.GetValueKind() == JsonValueKind.True);
                break;
            case "run":
                Run(session, RemoteServer.Text(message, "test"));
                break;
            case "move" when _running.IsCompleted && Native.IsOnOurDesktop(out _):
                Native.MoveBy((int)Math.Round(RemoteServer.Number(message, "x", 500) * 1.5), (int)Math.Round(RemoteServer.Number(message, "y", 500) * 1.5));
                break;
            case "tap" when _running.IsCompleted:
                if (MaySend(session, Native.UnderPointer()))
                {
                    Native.Click();
                }

                break;
            case "text" when _running.IsCompleted:
                if (RemoteServer.Text(message, "text") is { Length: > 0 and <= 200 } text && !text.Any(char.IsControl) && MaySend(session, Native.GetForegroundWindow()))
                {
                    Native.Type(text);
                }

                break;
        }
    }

    private static bool MaySend(RemoteSession session, nint window)
    {
        if (Native.IsOnOurDesktop(out _) && Native.ReachOf(window, out _) == Reach.Ours)
        {
            return true;
        }

        _ = session.SayAsync("這個視窗不接受遙控");
        return false;
    }

    private void Run(RemoteSession session, string? test)
    {
        Func<RemoteSession, Task>? work = test switch
        {
            "input" => InputAsync,
            "windows" => WindowsAsync,
            "youtube" => YouTubeAsync,
            _ => null,
        };

        if (work is null || !_running.IsCompleted)
        {
            return;
        }

        _running = Task.Run(async () =>
        {
            try
            {
                await work(session);
                await session.SayAsync("這一項完成");
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("手機離線，這一項停止了。");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Result(session, $"{test}: stopped, {ex.GetType().Name} 0x{ex.HResult:X8}");
                await session.SayAsync("這一項沒有做完，結果裡有原因");
            }
        });
    }

    // ---- 3: input ----

    private async Task InputAsync(RemoteSession session)
    {
        var window = await TestWindow.OpenAsync();
        try
        {
            await SayAsync(session, "請在電腦上按一下剛開啟的 RemoteSpike 小視窗");
            if (!await UntilAsync(session, () => Native.IsOwn(Native.GetForegroundWindow()), 60))
            {
                Result(session, "R3a not done: the test window was not clicked");
            }
            else
            {
                await Task.Delay(500, session.Stopping);
                var middle = window.Ask(w => w.ButtonOnScreen);
                Native.SetCursorPos(middle.X, middle.Y);
                Native.GetCursorPos(out var before);
                Native.MoveBy(40, 20);
                await Task.Delay(200, session.Stopping);
                Native.GetCursorPos(out var after);

                Native.SetCursorPos(middle.X, middle.Y);
                var clicks = window.Ask(w => w.Clicks);
                Native.Click();
                await Task.Delay(300, session.Stopping);
                clicks = window.Ask(w => w.Clicks) - clicks;

                const string Text = "Abc 中文 🙂";
                window.Ask(w =>
                {
                    w.FocusTheBox();
                    return true;
                });
                Native.Type(Text);
                await Task.Delay(500, session.Stopping);
                var typed = window.Ask(w => w.Typed);

                var muted = Mute.Read();
                Native.Press(Native.VK_VOLUME_MUTE);
                await Task.Delay(400, session.Stopping);
                var then = Mute.Read();
                Native.Press(Native.VK_VOLUME_MUTE);
                await Task.Delay(400, session.Stopping);
                Result(session, $"R3a normal window: move asked 40,20 got {after.X - before.X},{after.Y - before.Y}; clicks {clicks} of 1; text {(typed == Text ? "ok" : $"different ({typed.Length} of {Text.Length} units)")}; volume key {(muted is null || then is null ? "unknown" : muted != then ? "ok" : "no effect")}, back {YesNo(Mute.Read() == muted)}");
            }
        }
        finally
        {
            window.End();
        }

        await SayAsync(session, "請以系統管理員身分開啟 PowerShell（或命令提示字元），並在它的視窗裡按一下。會試送一個 x，不會按 Enter");
        nint front = 0;
        var how = string.Empty;
        if (!await UntilAsync(session, () => (front = Native.GetForegroundWindow()) != 0 && Native.IsOnOurDesktop(out _) && Native.ReachOf(front, out how) != Reach.Ours, 120))
        {
            Result(session, "R3b administrator window: none was in front in time, or it was not recognised as one");
        }
        else
        {
            await Task.Delay(1000, session.Stopping);
            front = Native.GetForegroundWindow();
            var reach = Native.ReachOf(front, out how);
            var (sent, error) = reach == Reach.Ours ? (0, 0) : Native.Press('X');
            var arrived = await AskAsync(session, "系統管理員視窗裡有出現 x 嗎？");
            Result(session, $"R3b administrator window: seen as {reach.ToString().ToLowerInvariant()} ({how}); SendInput returned {sent} of 2, error {error}; arrived {(arrived is { } yes ? YesNo(yes) : "not answered")}");
        }

        var now = Native.IsOnOurDesktop(out var name);
        await SayAsync(session, "請按 Win+L 鎖定電腦，等 5 秒再登入");
        var locked = string.Empty;
        var seen = await UntilAsync(session, () => !Native.IsOnOurDesktop(out locked), 60);
        var back = seen && await UntilAsync(session, () => Native.IsOnOurDesktop(out _), 120);
        Result(session, $"R3c input desktop: before {(now ? "ours" : "not ours")} ({name}); locked {(seen ? $"seen ({locked})" : "not seen")}; after {(back ? "ours" : "not seen")}");
    }

    // ---- 4: a window brought forward ----

    private async Task WindowsAsync(RemoteSession session)
    {
        (string Name, Action<nint> Bring)[] ways =
        [
            ("SetForegroundWindow", window => Native.SetForegroundWindow(window)),
            ("SwitchToThisWindow", window => Native.SwitchToThisWindow(window, true)),
            ("AttachThreadInput", Native.Attached),
            ("empty SendInput first", window =>
            {
                Native.Nothing();
                Native.SetForegroundWindow(window);
            }),
        ];

        var found = new List<string>();
        for (var i = 0; i < ways.Length; i++)
        {
            // Every way starts from a real click elsewhere: Windows judges by who had the last input, and an earlier way could have been it.
            await SayAsync(session, $"（{i + 1}/{ways.Length}）請開著兩個程式的視窗（不要縮到最小），然後在電腦上按一下其中一個");
            var since = Native.LastInput();
            nint target = 0;
            var ready = await UntilAsync(
                session,
                () => Native.LastInput() != since && !IsConsoleOrOwn(Native.GetForegroundWindow()) && (target = Native.OtherWindow(Native.GetForegroundWindow())) != 0,
                90);
            if (!ready)
            {
                found.Add($"{ways[i].Name}=not done");
                continue;
            }

            await Task.Delay(1500, session.Stopping);
            target = Native.OtherWindow(Native.GetForegroundWindow());
            if (target == 0)
            {
                found.Add($"{ways[i].Name}=not done");
                continue;
            }

            ways[i].Bring(target);
            await Task.Delay(500, session.Stopping);
            found.Add($"{ways[i].Name}={YesNo(Native.GetForegroundWindow() == target)}");
        }

        Result(session, "R4 window forward without a click: " + string.Join("; ", found));
    }

    private static bool IsConsoleOrOwn(nint window) =>
        window == 0 || Native.IsOwn(window) || Native.ProgramOf(window) is "windowsterminal.exe" or "openconsole.exe" or "conhost.exe" or "cmd.exe" or "powershell.exe" or "pwsh.exe";

    // ---- 5 and 6: YouTube in Chrome ----

    private async Task YouTubeAsync(RemoteSession session)
    {
        GlobalSystemMediaTransportControlsSessionManager manager;
        try
        {
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Result(session, $"R5a media session: refused 0x{ex.HResult:X8}");
            return;
        }

        await SayAsync(session, "請在 Chrome 播放一部 YouTube 影片（播放清單裡的更好），再按一下另一個程式的視窗，讓 Chrome 不在最前面");
        GlobalSystemMediaTransportControlsSession? media = null;
        if (!await UntilAsync(session, () => (media = Browser(manager)) is not null && State(media) == "Playing" && Native.GetForegroundWindow() != 0 && !IsBrowser(Native.GetForegroundWindow()), 180) || media is null)
        {
            var all = manager.GetSessions();
            Result(session, $"R5a media session: no playing browser in time; sessions {all.Count}, browser {YesNo(Browser(manager) is not null)}");
            return;
        }

        await Task.Delay(2000, session.Stopping);
        var facts = await media.TryGetMediaPropertiesAsync();
        var time = media.GetTimelineProperties();
        var can = media.GetPlaybackInfo().Controls;
        ulong picture = 0;
        if (facts.Thumbnail is { } thumbnail)
        {
            using var stream = await thumbnail.OpenReadAsync();
            picture = stream.Size;
        }

        Result(session, $"R5a media session: listed yes ({(media.SourceAppUserModelId.Contains("edge", StringComparison.OrdinalIgnoreCase) ? "Edge" : "Chrome")}); title {YesNo(facts.Title.Length > 0)}; artist {YesNo(facts.Artist.Length > 0)}; picture {picture} bytes; position {YesNo(time.Position > TimeSpan.Zero)}; length {YesNo(time.EndTime > TimeSpan.Zero)}; offers playpause {YesNo(can.IsPlayPauseToggleEnabled)}, next {YesNo(can.IsNextEnabled)}, position {YesNo(can.IsPlaybackPositionEnabled)}");

        // Through the session, with Chrome behind.
        await SayAsync(session, "測試中，請不要動滑鼠和鍵盤…");
        var paused = await ChangesAsync(session, media, async () => await media.TryTogglePlayPauseAsync());
        var plays = await ChangesAsync(session, media, async () => await media.TryTogglePlayPauseAsync());
        var from = Position(media);
        var accepted = await media.TryChangePlaybackPositionAsync((from + TimeSpan.FromSeconds(30)).Ticks);
        await Task.Delay(2000, session.Stopping);
        var moved = Position(media) - from - TimeSpan.FromSeconds(2);
        var next = await NextAsync(session, media, async () => await media.TrySkipNextAsync());
        Result(session, string.Create(CultureInfo.InvariantCulture, $"R5b through the session, browser behind {YesNo(!IsBrowser(Native.GetForegroundWindow()))}: pause {YesNo(paused)}; play {YesNo(plays)}; +30 s accepted {YesNo(accepted)}, moved {moved.TotalSeconds:0.0} s; next {YesNo(next)}"));

        // The media keys, with Chrome behind. A key goes only where input may go.
        media = Browser(manager) ?? media;
        await PlayingAsync(session, media);
        if (!MaySend(session, Native.GetForegroundWindow()))
        {
            Result(session, "R5c media keys: not done, the window in front takes no input");
        }
        else
        {
            paused = await ChangesAsync(session, media, () => Pressed(Native.VK_MEDIA_PLAY_PAUSE));
            plays = await ChangesAsync(session, media, () => Pressed(Native.VK_MEDIA_PLAY_PAUSE));
            next = await NextAsync(session, media, () => Pressed(Native.VK_MEDIA_NEXT_TRACK));
            Result(session, $"R5c media keys, browser behind {YesNo(!IsBrowser(Native.GetForegroundWindow()))}: pause {YesNo(paused)}; play {YesNo(plays)}; next {YesNo(next)}");
        }

        await SayAsync(session, "請回到 Chrome 的 YouTube 影片，確認影片在播放且超過 20 秒，然後在影片下方的空白處按一下");
        if (!await UntilAsync(session, () => IsYouTubeInFront() && Browser(manager) is { } now && State(now) == "Playing" && Position(now) > TimeSpan.FromSeconds(15), 180))
        {
            Result(session, "R6 YouTube's keys: not done, no playing YouTube page in front in time");
            return;
        }

        await Task.Delay(2000, session.Stopping);
        media = Browser(manager) ?? media;
        await SayAsync(session, "測試中，請不要動滑鼠和鍵盤…");
        var k = await ChangesAsync(session, media, () => PressedInYouTube('K'));
        var again = await ChangesAsync(session, media, () => PressedInYouTube('K'));
        var j = await JumpAsync(session, media, 'J');
        var l = await JumpAsync(session, media, 'L');
        var page = Native.GetForegroundWindow();
        await PressedInYouTube('F');
        await Task.Delay(2000, session.Stopping);
        var full = Native.FillsItsScreen(page);
        await PressedInYouTube('F');
        await Task.Delay(2000, session.Stopping);
        Result(session, string.Create(CultureInfo.InvariantCulture, $"R6 YouTube's keys, browser in front: k pause {YesNo(k)}, k play {YesNo(again)}; j {j:0.0} s; l {l:0.0} s; f full {YesNo(full)}, back {YesNo(!Native.FillsItsScreen(page))}"));
    }

    private static Task Pressed(ushort key)
    {
        Native.Press(key);
        return Task.CompletedTask;
    }

    /// <summary>A letter goes only into the YouTube page: anywhere else it would be typed.</summary>
    private static Task PressedInYouTube(char key)
    {
        if (IsYouTubeInFront() && Native.IsOnOurDesktop(out _) && Native.ReachOf(Native.GetForegroundWindow(), out _) == Reach.Ours)
        {
            Native.Press(key);
        }

        return Task.CompletedTask;
    }

    private static bool IsBrowser(nint window) => Native.ProgramOf(window) is "chrome.exe" or "msedge.exe";

    private static bool IsYouTubeInFront()
    {
        var front = Native.GetForegroundWindow();
        return IsBrowser(front) && Native.TitleOf(front).Contains("- YouTube", StringComparison.Ordinal);
    }

    private static GlobalSystemMediaTransportControlsSession? Browser(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        var browsers = manager.GetSessions().Where(s => s.SourceAppUserModelId.Contains("chrome", StringComparison.OrdinalIgnoreCase) || s.SourceAppUserModelId.Contains("edge", StringComparison.OrdinalIgnoreCase)).ToList();
        return browsers.FirstOrDefault(s => State(s) == "Playing") ?? browsers.FirstOrDefault();
    }

    private static string State(GlobalSystemMediaTransportControlsSession media) => media.GetPlaybackInfo().PlaybackStatus.ToString();

    /// <summary>Where it is now: the browser tells its place only when something changes, and it plays on from there.</summary>
    private static TimeSpan Position(GlobalSystemMediaTransportControlsSession media)
    {
        var time = media.GetTimelineProperties();
        return State(media) == "Playing" ? time.Position + (DateTimeOffset.UtcNow - time.LastUpdatedTime) : time.Position;
    }

    private static async Task<bool> ChangesAsync(RemoteSession session, GlobalSystemMediaTransportControlsSession media, Func<Task> act)
    {
        var before = State(media);
        await act();
        var changed = await UntilAsync(session, () => State(media) != before, 4);
        await Task.Delay(1000, session.Stopping);
        return changed;
    }

    private static async Task PlayingAsync(RemoteSession session, GlobalSystemMediaTransportControlsSession media)
    {
        if (!await UntilAsync(session, () => State(media) == "Playing", 8))
        {
            await media.TryPlayAsync();
            await Task.Delay(1500, session.Stopping);
        }
    }

    /// <summary>Another title afterwards; the titles are compared here and go nowhere.</summary>
    private static async Task<bool> NextAsync(RemoteSession session, GlobalSystemMediaTransportControlsSession media, Func<Task> act)
    {
        var before = (await media.TryGetMediaPropertiesAsync()).Title;
        await act();
        for (var i = 0; i < 16; i++)
        {
            await Task.Delay(500, session.Stopping);
            try
            {
                if ((await media.TryGetMediaPropertiesAsync()).Title is { Length: > 0 } title && title != before)
                {
                    return true;
                }
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // The session is being changed for the next video.
            }
        }

        return false;
    }

    private static async Task<double> JumpAsync(RemoteSession session, GlobalSystemMediaTransportControlsSession media, char key)
    {
        var before = Position(media);
        await PressedInYouTube(key);
        await Task.Delay(2000, session.Stopping);
        return (Position(media) - before).TotalSeconds - 2;
    }

    // ---- around them ----

    private static async Task SayAsync(RemoteSession session, string text)
    {
        Console.WriteLine("→ " + text);
        await session.SayAsync(text);
    }

    private async Task<bool?> AskAsync(RemoteSession session, string text)
    {
        var answer = _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Console.WriteLine($"→ {text}（在手機上回答）");
        await session.SendAsync(new JsonObject { ["type"] = "ask", ["text"] = text });
        try
        {
            return await answer.Task.WaitAsync(TimeSpan.FromMinutes(2), session.Stopping);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            _answer = null;
        }
    }

    private static async Task<bool> UntilAsync(RemoteSession session, Func<bool> holds, int seconds)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds;)
        {
            session.Stopping.ThrowIfCancellationRequested();
            if (holds())
            {
                return true;
            }

            await Task.Delay(200, session.Stopping);
        }

        return false;
    }

    private void Result(RemoteSession session, string line)
    {
        lock (_lock)
        {
            _lines.Add(line);
        }

        Console.WriteLine(line);
        _ = session.SendAsync(new JsonObject { ["type"] = "result", ["text"] = line });
    }

    private static string YesNo(bool yes) => yes ? "yes" : "no";

    /// <summary>A word or number the phone said: short, letters, digits and dashes only.</summary>
    private static string Plain(JsonNode? value)
    {
        var text = value is JsonValue ? value.ToString() : "?";
        return text.Length is > 0 and <= 30 && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? text.ToLowerInvariant() : "?";
    }
}
