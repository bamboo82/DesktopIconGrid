using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Tests;

public sealed class LocalSaveQueueTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    [Fact]
    public void A_slow_write_lands_before_a_later_one_and_only_the_newest_of_those_that_wait_is_written()
    {
        using var release = new ManualResetEventSlim();
        using var begun = new ManualResetEventSlim();
        var written = new List<string?>();
        var queue = new LocalSaveQueue(settings =>
        {
            begun.Set();
            release.Wait(Long);
            written.Add(settings.VoiceHotkey);
            return true;
        }, () => { });
        queue.Add(new LocalSettings { VoiceHotkey = "1" });
        Assert.True(begun.Wait(Long));
        queue.Add(new LocalSettings { VoiceHotkey = "2" }); // nobody waits here
        queue.Add(new LocalSettings { VoiceHotkey = "3" });
        Assert.False(queue.Finish(TimeSpan.Zero));
        release.Set();
        Assert.True(queue.Finish(Long));
        Assert.Equal(["1", "3"], written);
        queue.Add(new LocalSettings { VoiceHotkey = "4" });
        Assert.True(queue.Finish(Long));
        Assert.Equal("4", written[^1]);
        Assert.False(queue.HasFailed);
    }

    [Fact]
    public void A_write_that_fails_is_told_and_ends_nothing()
    {
        var (told, fails) = (0, true);
        var queue = new LocalSaveQueue(_ => fails ? throw new InvalidOperationException("no") : true, () => told++);
        queue.Add(new LocalSettings());
        Assert.True(queue.Finish(Long));
        Assert.Equal((1, true), (told, queue.HasFailed));
        fails = false;
        queue.Add(new LocalSettings());
        Assert.True(queue.Finish(Long));
        Assert.Equal((1, false), (told, queue.HasFailed));
    }

    /// <summary>Review 94 Y5.</summary>
    [Fact]
    public void Trouble_with_telling_keeps_nothing_later_from_being_written()
    {
        var written = 0;
        var queue = new LocalSaveQueue(_ => ++written > 1, () => throw new InvalidOperationException("nobody is there"));
        queue.Add(new LocalSettings());
        Assert.True(queue.Finish(Long));
        queue.Add(new LocalSettings());
        Assert.True(queue.Finish(Long));
        Assert.Equal((2, false), (written, queue.HasFailed));
    }

    [Theory]
    [InlineData(@"C:\Users\somebody\AppData\Local\Plugins", 60, @"C:\Users\somebody\AppData\Local\Plugins")]
    [InlineData(@"C:\Users\somebody\AppData\Local\Plugins", 20, @"C:\Users\so…\Plugins")]
    [InlineData(@"C:\Users\somebody\Plugins\", 14, @"C:\U…\Plugins\")]
    [InlineData(@"\\server\share\Very long name", 10, "…long name")]
    [InlineData("no separator at all", 5, "…t all")]
    [InlineData("", 0, "")]
    public void A_path_is_shortened_in_its_middle(string path, int room, string shown) =>
        Assert.Equal(shown, PathShortener.Shorten(path, text => text.Length <= room + (path.StartsWith("no", StringComparison.Ordinal) ? 1 : 0)));

    [Fact]
    public void No_character_is_cut_in_half()
    {
        const string Path = @"C:\😀😀😀😀\😀😀😀";
        for (var room = 1; room <= Path.Length; room++)
        {
            var shown = PathShortener.Shorten(Path, text => text.Length <= room);
            Assert.DoesNotContain('\uFFFD', System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(shown)));
            Assert.True(shown.Length <= room);
        }
    }
}
