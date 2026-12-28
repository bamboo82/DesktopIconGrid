using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Core.Drives;

/// <summary>
/// Windows' own calls for drive letters (0.20.0 plan 52 WP1); the app has them, tests a fake. Each may hang on a dead
/// server, so only <see cref="DriveDesk"/> calls them, on a thread of their own. They return Windows' error code, 0 when
/// done. No process is started, and a password is only ever an argument.
/// </summary>
public interface IDriveMaker
{
    /// <summary>What is behind the letter now.</summary>
    DriveLook Look(char letter);

    /// <summary>Makes the drive: for a network path as <paramref name="user"/> with <paramref name="password"/>, or as the Windows sign-in with neither.</summary>
    int Make(DriveMapping mapping, string? user, string? password);

    /// <summary>Removes the drive the mapping made: its own definition only. <paramref name="force"/> although files are open.</summary>
    int Remove(DriveMapping mapping, bool force);

    /// <summary>Gives the mapping's drive its label for this Windows user, or with an empty one takes the list's own away. Never fails a drive.</summary>
    void Label(DriveMapping mapping, string label);
}

/// <summary>
/// Makes and removes the list's drives off the caller's thread, each call given <see cref="Limit"/>. A call that has not
/// returned keeps its letter busy: nothing else is tried there until it does. Only a drive that is the mapping's own is
/// removed, and none is made over another.
/// </summary>
public sealed class DriveDesk(IDriveMaker maker, TimeSpan? limit = null)
{
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(15);

    private readonly object _lock = new();
    private readonly HashSet<char> _busy = [];

    public TimeSpan Limit { get; } = limit ?? DefaultLimit;

    /// <summary>
    /// A drive was made or removed (its root, <c>Y:\</c>), also by a call that returned after its limit: what was known of
    /// the letter is old. Raised on the call's thread.
    /// </summary>
    public event EventHandler<string>? Changed;

    /// <summary>Makes the mapping's drive; one that is there already is done.</summary>
    public Task<DriveResult> ConnectAsync(DriveMapping mapping, string? password = null)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        return RunAsync(mapping, "made", () =>
        {
            switch (DriveState.Of(mapping, maker.Look(mapping.Letter)).Kind)
            {
                case DriveStateKind.Connected:
                    maker.Label(mapping, mapping.Label); // it may have been changed
                    return (DriveResult.Done, false);
                case DriveStateKind.Taken:
                    return (new DriveResult(DriveFailure.LetterTaken), false);
            }

            var user = mapping.Kind == DriveKind.Network && mapping.User.Length > 0 ? mapping.User : null;
            var result = DriveResult.FromCode(mapping.Kind, maker.Make(mapping, user, user is null ? null : password));
            if (result.Ok)
            {
                maker.Label(mapping, mapping.Label);
            }

            return (result, result.Ok);
        });
    }

    /// <summary>Removes the mapping's own drive; one that is not there is done, one that is something else's is left.</summary>
    public Task<DriveResult> DisconnectAsync(DriveMapping mapping, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        return RunAsync(mapping, "removed", () =>
        {
            switch (DriveState.Of(mapping, maker.Look(mapping.Letter)).Kind)
            {
                case DriveStateKind.NotConnected:
                    maker.Label(mapping, string.Empty); // one left from an earlier sign-in
                    return (DriveResult.Done, false);
                case DriveStateKind.Taken:
                    return (new DriveResult(DriveFailure.LetterTaken), false);
            }

            var result = DriveResult.FromCode(mapping.Kind, maker.Remove(mapping, force));
            if (result.Ok)
            {
                maker.Label(mapping, string.Empty);
            }

            return (result, result.Ok);
        });
    }

    /// <summary>What is behind each letter A–Z now, or <see langword="null"/> when Windows did not say within the limit.</summary>
    public async Task<IReadOnlyDictionary<char, DriveLook>?> LookAsync()
    {
        var look = Start(() => Enumerable.Range('A', 26).ToDictionary(letter => (char)letter, letter => maker.Look((char)letter)));
        if (await Task.WhenAny(look, Task.Delay(Limit)).ConfigureAwait(false) == look && look.IsCompletedSuccessfully)
        {
            return look.Result;
        }

        Observe(look);
        AppLog.Default.Warning("Drives", "Windows did not say which drives there are");
        return null;
    }

    private async Task<DriveResult> RunAsync(DriveMapping mapping, string what, Func<(DriveResult Result, bool Changed)> call)
    {
        lock (_lock)
        {
            if (!_busy.Add(mapping.Letter))
            {
                return new DriveResult(DriveFailure.NoAnswer); // the call before has not returned yet
            }
        }

        var run = Start(() =>
        {
            try
            {
                var (result, changed) = call();
                if (changed)
                {
                    Changed?.Invoke(this, mapping.Drive + "\\");
                }

                return result;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The type alone: a message could quote what was passed.
                AppLog.Default.Warning("Drives", $"{mapping.Drive} could not be {what}: {ex.GetType().Name}");
                return new DriveResult(DriveFailure.Other);
            }
            finally
            {
                lock (_lock)
                {
                    _busy.Remove(mapping.Letter);
                }
            }
        });

        var inTime = await Task.WhenAny(run, Task.Delay(Limit)).ConfigureAwait(false) == run;
        var ended = inTime ? await run.ConfigureAwait(false) : new DriveResult(DriveFailure.NoAnswer);
        if (ended.Ok)
        {
            AppLog.Default.Info("Drives", $"{mapping.Drive} is {what} ({mapping.Kind})");
        }
        else
        {
            AppLog.Default.Warning("Drives", $"{mapping.Drive} was not {what} ({mapping.Kind}): {ended}");
        }

        return ended;
    }

    private static Task<T> Start<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private static void Observe(Task task) => _ = task.ContinueWith(ended => _ = ended.Exception, TaskScheduler.Default);
}
