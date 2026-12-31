namespace DesktopIconGrid.Core.Remote;

/// <summary>The labels of the YouTube pad; the window gives each its words in the owner's language.</summary>
public enum YouTubeLabel
{
    Back10,
    PlayPause,
    Forward10,
    Previous,
    FullScreen,
    Next,
    Mute,
    Captions,
    Theatre,
    Slower,
    Back5,
    Faster,
    JumpTo,
    Start,
    At20,
    At40,
    At60,
    At80,
}

/// <summary>Pads that come ready made (plan 55, review 80: what the owner wants most is YouTube in the browser).</summary>
public static class ReadyMadePads
{
    /// <summary>What YouTube's page ends its title with.</summary>
    public const string YouTubeTitle = "- YouTube";

    public static readonly IReadOnlyList<string> Browsers = ["chrome.exe", "msedge.exe"];

    /// <summary>
    /// YouTube's own keys, each after bringing the browser's window with a YouTube page forward, so that a button works while
    /// another program is in front. Nothing is typed when there is no such window: the step before did not succeed.
    /// </summary>
    public static RemotePad YouTube(Func<YouTubeLabel, string> label)
    {
        ArgumentNullException.ThrowIfNull(label);
        PadButton Button(int cell, YouTubeLabel name, params string[] keys) =>
            new(Guid.NewGuid(), cell, label(name), new PadAction.Steps([new PadAction.SwitchTo(Browsers, YouTubeTitle), new PadAction.Keys(keys)]));

        return new RemotePad(
            Guid.NewGuid(),
            "YouTube",
            Columns: 3,
            [
                Button(0, YouTubeLabel.Back10, "J"), Button(1, YouTubeLabel.PlayPause, "K"), Button(2, YouTubeLabel.Forward10, "L"),
                Button(3, YouTubeLabel.Previous, "Shift", "P"), Button(4, YouTubeLabel.FullScreen, "F"), Button(5, YouTubeLabel.Next, "Shift", "N"),
                Button(6, YouTubeLabel.Mute, "M"), Button(7, YouTubeLabel.Captions, "C"), Button(8, YouTubeLabel.Theatre, "T"),
                Button(9, YouTubeLabel.Slower, "Shift", "Comma"), Button(10, YouTubeLabel.Back5, "Left"), Button(11, YouTubeLabel.Faster, "Shift", "Period"),
            ],
            Browsers,
            YouTubeTitle,
            label(YouTubeLabel.JumpTo),
            [
                Button(0, YouTubeLabel.Start, "0"), Button(1, YouTubeLabel.At20, "2"), Button(2, YouTubeLabel.At40, "4"),
                Button(3, YouTubeLabel.At60, "6"), Button(4, YouTubeLabel.At80, "8"),
            ]);
    }
}
