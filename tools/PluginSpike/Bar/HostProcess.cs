using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json.Nodes;

namespace PluginSpike;

/// <summary>The bar's side of one host: starts it, asks it, hears it, and ends it.</summary>
internal sealed class HostProcess : IDisposable
{
    private readonly AnonymousPipeServerStream _to = new(PipeDirection.Out, HandleInheritability.Inheritable, 64 * 1024);
    private readonly AnonymousPipeServerStream _from = new(PipeDirection.In, HandleInheritability.Inheritable, 64 * 1024);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> _asked = [];
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly long _started;
    private long _hostBegan;
    private int _number;

    /// <param name="job">The job it is in from its first instant.</param>
    /// <param name="look">Called while the process is made and has not run yet.</param>
    /// <param name="listHandles">False only for the check's comparison: then every inheritable handle goes along.</param>
    public HostProcess(Job? job, string main, string[] more, Action<Launched, IntPtr[]>? look = null, bool listHandles = true)
    {
        string[] arguments = [Program.HostArgument, _to.GetClientHandleAsString(), _from.GetClientHandleAsString(), main, .. more];
        IntPtr[] handles = [_to.ClientSafePipeHandle.DangerousGetHandle(), _from.ClientSafePipeHandle.DangerousGetHandle()];
        _started = Stopwatch.GetTimestamp();
        Process = Launched.Start(Environment.ProcessPath!, arguments, handles, job, look is null ? null : made => look(made, handles), listHandles);
        _to.DisposeLocalCopyOfClientHandle();
        _from.DisposeLocalCopyOfClientHandle();
        new Thread(Listen) { IsBackground = true, Name = "From a host" }.Start();
    }

    public Launched Process { get; }

    /// <summary>Its pipe ended: it is gone or going.</summary>
    public Task Closed => _closed.Task;

    /// <summary>A face, as it came; on the reading thread.</summary>
    public Action<byte[]>? Face { get; set; }

    public double MillisecondsToMain => Stopwatch.GetElapsedTime(_started, _hostBegan).TotalMilliseconds;

    public double MillisecondsSinceStart => Stopwatch.GetElapsedTime(_started).TotalMilliseconds;

    /// <summary>The answer, "ERROR …", "GONE" when the host ended instead, or "NO ANSWER" after <paramref name="milliseconds"/>.</summary>
    public string Ask(string what, string text = "", int milliseconds = 15_000)
    {
        var number = Interlocked.Increment(ref _number);
        var answer = _asked[number] = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _to.Write(Wire.Pack(new JsonObject { ["do"] = what, ["n"] = number, ["text"] = text }));
        }
        catch (IOException)
        {
            return "GONE";
        }

        return Task.WaitAny([answer.Task, Closed], milliseconds) switch
        {
            0 => (string?)answer.Task.Result["text"] ?? "ERROR " + (string?)answer.Task.Result["error"],
            1 => answer.Task.IsCompleted ? (string?)answer.Task.Result["text"] ?? "ERROR " + (string?)answer.Task.Result["error"] : "GONE",
            _ => "NO ANSWER",
        };
    }

    public void Dispose()
    {
        _to.Dispose(); // the host ends by itself at this
        if (!Process.HasEnded(2000))
        {
            Process.End();
            Process.HasEnded(5000);
        }

        _from.Dispose();
    }

    private void Listen()
    {
        try
        {
            while (Wire.Read(_from) is { } raw)
            {
                // A face is known by its first bytes, before its JSON is read: what the limiter drops costs no more than the reading.
                if (raw.AsSpan(4).StartsWith("{\"is\":\"face\""u8))
                {
                    Face?.Invoke(raw);
                    continue;
                }

                var (message, _) = Wire.Unpack(raw);
                switch ((string?)message["is"])
                {
                    case "here":
                        _hostBegan = (long)message["at"]!;
                        break;
                    case "answer" when _asked.TryRemove((int)message["n"]!, out var asked):
                        asked.TrySetResult(message);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidDataException)
        {
            // It ended, or it does not speak as it should: both are the end.
        }

        _closed.TrySetResult();
    }
}
