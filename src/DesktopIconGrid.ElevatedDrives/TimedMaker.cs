using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.ElevatedDrives;

/// <summary>
/// Windows' calls with 15 s each and 90 s together, inside the task's two minutes: a dead server must not cost the other
/// drives theirs. A call that has not returned ends with the program.
/// </summary>
internal sealed class TimedMaker : IDriveMaker
{
    private const int NoAnswer = 121;
    private static readonly TimeSpan Each = TimeSpan.FromSeconds(15);
    private readonly DateTime _end = DateTime.UtcNow.AddSeconds(90);

    public DriveLook Look(char letter) => WindowsDriveCalls.Look(letter);

    public int Make(DriveMapping mapping, string? user, string? password) => Timed(() => WindowsDriveCalls.Make(mapping, user, password));

    public int Remove(DriveMapping mapping, bool force) => Timed(() => WindowsDriveCalls.Remove(mapping, force));

    /// <summary>The label is the user's own setting, which the bar writes.</summary>
    public void Label(DriveMapping mapping, string label)
    {
    }

    private int Timed(Func<int> call)
    {
        var left = _end - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            return NoAnswer;
        }

        var code = NoAnswer;
        var thread = new Thread(() =>
        {
            try
            {
                Volatile.Write(ref code, call());
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Volatile.Write(ref code, 1);
            }
        }) { IsBackground = true };
        thread.Start();
        return thread.Join(left < Each ? left : Each) ? Volatile.Read(ref code) : NoAnswer;
    }
}
