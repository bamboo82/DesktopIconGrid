using System.Text;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// The one rule of <see cref="LayoutStorage"/> in every state its files can be in (review 86): each of the four files missing,
/// readable, unreadable or held by another program, with and without the mark, with and without "start without it".
/// </summary>
public sealed class LayoutStateTests
{
    public enum State
    {
        Missing,
        Readable,
        Unreadable,
        Busy,
    }

    /// <summary>The program ended here; no operation after it is done either.</summary>
    private sealed class Ended : Exception;

    /// <summary>A disk in memory, on which another program can hold files and the program can end after any one operation.</summary>
    private sealed class Memory : LayoutFiles
    {
        private sealed record Entry(byte[] Bytes, DateTime At);

        private readonly Dictionary<string, Entry> _files = new(StringComparer.OrdinalIgnoreCase);
        private int _ticks;

        public HashSet<string> Busy { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Paths that cannot be written, nor made.</summary>
        public Func<string, bool> IsReadOnly { get; set; } = _ => false;

        public bool IsOutOfReach { get; set; }

        /// <summary>How many more operations that change something are done before the program ends; none for no end.</summary>
        public int? Left { get; set; }

        public int Done { get; private set; }

        private bool _hasEnded;

        public IEnumerable<KeyValuePair<string, string>> All => _files.Select(file => KeyValuePair.Create(file.Key, Encoding.UTF8.GetString(file.Value.Bytes)));

        public void Put(string path, string text) => _files[path] = new Entry(Encoding.UTF8.GetBytes(text), Next());

        public string? Text(string path) => _files.TryGetValue(path, out var file) ? Encoding.UTF8.GetString(file.Bytes) : null;

        public Memory Copy()
        {
            var copy = new Memory { _ticks = _ticks };
            foreach (var (path, entry) in _files)
            {
                copy._files[path] = entry;
            }

            copy.Busy.UnionWith(Busy);
            return copy;
        }

        private DateTime Next() => new DateTime(2027, 1, 2, 0, 0, 0, DateTimeKind.Utc).AddSeconds(_ticks++);

        private static IOException Sharing(string path) => new($"held: {path}", unchecked((int)0x80070020));

        private void Reach()
        {
            if (_hasEnded)
            {
                throw new Ended();
            }

            if (IsOutOfReach)
            {
                throw new IOException("not ready", unchecked((int)0x80070015));
            }
        }

        private Entry Free(string path)
        {
            Reach();
            return Busy.Contains(path) ? throw Sharing(path) : _files.TryGetValue(path, out var file) ? file : throw new FileNotFoundException(path);
        }

        private void Writable(string path)
        {
            Reach();
            if (IsReadOnly(path))
            {
                throw new UnauthorizedAccessException(path);
            }

            if (Busy.Contains(path) && _files.ContainsKey(path))
            {
                throw Sharing(path);
            }
        }

        private void Changed()
        {
            Done++;
            if (Left is { } left && Done >= left)
            {
                _hasEnded = true;
                throw new Ended();
            }
        }

        public override bool IsThere(string path)
        {
            Reach();
            return _files.ContainsKey(path);
        }

        public override byte[] Read(string path) => Free(path).Bytes;

        public override DateTime WrittenAt(string path) => _files[path].At;

        public override void WriteNew(string path, byte[] bytes)
        {
            Writable(path);
            Assert.False(_files.ContainsKey(path));
            _files[path] = new Entry(bytes, Next());
            Changed();
        }

        public override void Move(string from, string to, bool overwrite)
        {
            var file = Free(from);
            Writable(from);
            Writable(to);
            if (!overwrite && _files.ContainsKey(to))
            {
                throw new IOException("exists");
            }

            _files.Remove(from);
            _files[to] = file;
            Changed();
        }

        public override void Replace(string from, string to, string backup)
        {
            var file = Free(from);
            var old = Free(to);
            Writable(to);
            Writable(backup);
            _files.Remove(from);
            _files[backup] = old;
            _files[to] = file;
            Changed();
        }

        public override void Delete(string path)
        {
            Writable(path);
            _files.Remove(path);
            Changed();
        }

        public override void MakeFolder(string folder) => Reach();

        public override IReadOnlyList<string> List(string folder, string pattern)
        {
            Reach();
            var (start, end) = (pattern[..pattern.IndexOf('*')], pattern[(pattern.IndexOf('*') + 1)..]);
            return [.. _files.Keys.Where(path => Path.GetDirectoryName(path) == folder
                && Path.GetFileName(path).StartsWith(start, StringComparison.Ordinal) && path.EndsWith(end, StringComparison.Ordinal))];
        }
    }

    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "dig-state");
    private static readonly string Main = Path.Combine(Folder, "layout.json");
    private static readonly string Backup = Main + ".bak";
    private static readonly string Meanwhile = Main + ".meanwhile";
    private static readonly string Chosen = Main + ".chosen";
    private static readonly string Mark = Main + ".unconfirmed";
    private static readonly string[] Files = [Main, Backup, Meanwhile, Chosen];

    private static LauncherLayout Bar(string name) => new() { Items = [new ShortcutItem { Name = name, Location = "x" }] };

    private static string Json(string path) => $$"""{ "version": 1, "items": [ { "$type": "shortcut", "id": "{{Guid.NewGuid()}}", "name": "{{Path.GetFileName(path)}}", "location": "x" } ] }""";

    /// <summary>A state of the files, and the content each had.</summary>
    private sealed record Start(State[] States, bool IsMarked, bool IsAnyway)
    {
        public Dictionary<string, string> Contents { get; } = [];

        public bool IsClean => States[0] == State.Readable && States[3] == State.Missing && !IsMarked;

        public bool IsFirst => States.All(state => state == State.Missing) && !IsMarked;

        public Memory Make()
        {
            var disk = new Memory();
            for (var i = 0; i < Files.Length; i++)
            {
                if (States[i] == State.Missing)
                {
                    continue;
                }

                var text = States[i] == State.Unreadable ? $"{{ {Path.GetFileName(Files[i])}" : Json(Files[i]);
                Contents[Files[i]] = text;
                disk.Put(Files[i], text);
                if (States[i] == State.Busy)
                {
                    disk.Busy.Add(Files[i]);
                }
            }

            if (IsMarked)
            {
                disk.Put(Mark, string.Empty);
            }

            return disk;
        }

        public override string ToString() => $"main {States[0]}, bak {States[1]}, meanwhile {States[2]}, chosen {States[3]}, {(IsMarked ? "marked" : "no mark")}, {(IsAnyway ? "anyway" : "asked")}";
    }

    private static IEnumerable<Start> Starts()
    {
        for (var i = 0; i < 1024; i++)
        {
            yield return new Start([(State)(i & 3), (State)((i >> 2) & 3), (State)((i >> 4) & 3), (State)((i >> 6) & 3)], (i & 256) != 0, (i & 512) != 0);
        }
    }

    private static LayoutStorage Storage(Memory disk) => new(Main, () => new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero), disk) { Patience = TimeSpan.Zero };

    /// <summary>
    /// Every content of the start is still in its own place, at a name it was put aside under, or in the history. A backup beside a
    /// clean start is not asked for: each save of a good bar renews it, which is what it is for, and one that cannot be read most of all.
    /// </summary>
    private static void NothingIsLost(Start start, Memory disk, string when, bool isClean = false)
    {
        foreach (var (path, text) in start.Contents)
        {
            if (path == Backup && (start.IsClean || isClean))
            {
                continue;
            }

            var isKept = disk.All.Any(file => file.Value == text
                && (file.Key == path
                    || file.Key.StartsWith(path + ".corrupt-", StringComparison.Ordinal)
                    || file.Key.StartsWith(path + ".replaced-", StringComparison.Ordinal)
                    || Path.GetDirectoryName(file.Key) == Path.Combine(Folder, "history")));
            Assert.True(isKept, $"{Path.GetFileName(path)} is lost {when}. {start}\n{string.Join('\n', disk.All)}");
        }
    }

    private static void IsHeldUnlessClean(Start start, Memory disk, LoadResult load, string when)
    {
        if (!load.IsUnconfirmed && !start.IsFirst)
        {
            // Only layout.json as it was, read cleanly and alone, is no held bar.
            Assert.True(start.IsClean || (start.States[0] is State.Busy or State.Readable && disk.Text(Main) == start.Contents[Main] && disk.Text(Mark) is null && disk.Text(Chosen) is null),
                $"The bar is not held {when}. {start}");
        }
    }

    [Fact]
    public void In_every_state_nothing_is_lost_and_only_a_clean_start_is_not_held()
    {
        foreach (var start in Starts())
        {
            foreach (var isFreed in new[] { true, false })
            {
                var disk = start.Make();
                var storage = Storage(disk);
                var load = start.IsAnyway ? storage.LoadAnyway() : storage.Load();
                Assert.Equal(!(start.IsClean || start.IsFirst), load.IsUnconfirmed);
                Assert.Equal(start.IsFirst, load.IsFirstRun);
                Assert.False(start.IsAnyway && load.IsBusy);
                if (!load.IsBusy)
                {
                    Assert.Equal(Expected(start), load.Shown);
                }

                NothingIsLost(start, disk, "after the load");
                var before = disk.Text(Backup);
                storage.Save(Bar("one"));
                storage.Save(Bar("two"));
                Assert.Contains("two", disk.Text(storage.SavedTo), StringComparison.Ordinal);
                if (load.IsUnconfirmed)
                {
                    Assert.Equal(before, disk.Text(Backup)); // no save renews it while the bar is held
                }

                NothingIsLost(start, disk, "after two saves");
                if (isFreed)
                {
                    disk.Busy.Clear();
                }

                var again = Storage(disk).LoadAnyway();
                IsHeldUnlessClean(start, disk, again, "after the restart");
                NothingIsLost(start, disk, "after the restart");
            }
        }
    }

    /// <summary>layout.json; else the chosen bar; else the later of the others, which is .meanwhile here; else an empty one.</summary>
    private static LayoutFileKind? Expected(Start start) =>
        start.States[0] == State.Readable ? LayoutFileKind.Main
        : start.States[3] == State.Readable ? LayoutFileKind.Chosen
        : start.States[2] == State.Readable ? LayoutFileKind.Meanwhile
        : start.States[1] == State.Readable ? LayoutFileKind.Backup
        : null;

    /// <summary>The same with the program ended after each operation that changes the disk, one run for each.</summary>
    [Fact]
    public void Ended_after_any_one_operation_nothing_is_lost_and_the_hold_stands()
    {
        foreach (var start in Starts())
        {
            for (var left = 1; ; left++)
            {
                var disk = start.Make();
                disk.Left = left;
                var hasConfirmed = false;
                var hasEnded = false;
                try
                {
                    var storage = Storage(disk);
                    _ = start.IsAnyway ? storage.LoadAnyway() : storage.Load();
                    storage.Save(Bar("one"));
                    storage.Save(Bar("two"));
                    hasConfirmed = true;
                    storage.Confirm();
                    storage.Save(Bar("three"));
                    disk.Busy.Clear();
                    storage.Save(Bar("four")); // what was held can be moved now
                    storage.Save(Bar("five"));
                }
                catch (Ended)
                {
                    hasEnded = true;
                }

                foreach (var isFreed in new[] { true, false })
                {
                    var when = $"after operation {left}{(hasConfirmed ? ", confirmed" : string.Empty)}{(isFreed ? ", freed" : string.Empty)}";
                    var later = disk.Copy();
                    if (isFreed)
                    {
                        later.Busy.Clear();
                    }

                    NothingIsLost(start, later, when);
                    var isCleanNow = later.Busy.Count == 0 && (start.States[0] is State.Readable or State.Busy) && later.Text(Main) == start.Contents[Main]
                        && !later.All.Any(file => file.Key == Mark || file.Key == Chosen || (file.Key == Meanwhile && !file.Value.StartsWith("{ layout", StringComparison.Ordinal))); // as if the program had not been started
                    var next = Storage(later);
                    var load = next.LoadAnyway();
                    if (!hasConfirmed)
                    {
                        IsHeldUnlessClean(start, later, load, when);
                    }

                    next.Save(Bar("later"));
                    next.Save(Bar("later still"));
                    NothingIsLost(start, later, when + " and the next start", isCleanNow || (start.States[1] == State.Unreadable && !load.IsUnconfirmed));
                }

                if (!hasEnded)
                {
                    break;
                }
            }
        }
    }

    [Fact]
    public void Once_confirmed_and_free_the_bar_is_the_layout_file_and_no_longer_held()
    {
        foreach (var start in Starts())
        {
            foreach (var savesBefore in new[] { true, false })
            {
                var disk = start.Make();
                var storage = Storage(disk);
                storage.LoadAnyway();
                if (savesBefore)
                {
                    storage.Save(Bar("one"));
                }

                storage.Confirm();
                storage.Save(Bar("two"));
                disk.Busy.Clear();
                storage.Save(Bar("three"));
                Assert.Equal(Main, storage.SavedTo);
                Assert.Contains("three", disk.Text(Main), StringComparison.Ordinal);
                NothingIsLost(start, disk, "after the confirmation");
                Assert.False(Storage(disk).Load().IsUnconfirmed, start.ToString());
            }
        }
    }

    /// <summary>The history cannot be written, or the mark cannot: then what was there is not written over at all.</summary>
    [Theory]
    [InlineData("history")]
    [InlineData("unconfirmed")]
    public void What_cannot_be_kept_is_not_written_over(string what)
    {
        foreach (var start in Starts().Where(start => !start.IsClean))
        {
            var disk = start.Make();
            disk.IsReadOnly = path => what == "history" ? Path.GetDirectoryName(path)!.EndsWith("history", StringComparison.Ordinal) : path == Mark;
            var storage = Storage(disk);
            _ = start.IsAnyway ? storage.LoadAnyway() : storage.Load();
            storage.Save(Bar("one"));
            storage.Save(Bar("two"));
            NothingIsLost(start, disk, $"without the {what}");
            disk.Busy.Clear();
            IsHeldUnlessClean(start, disk, Storage(disk).LoadAnyway(), $"without the {what}");
        }
    }

    /// <summary>Files moved on a disk as it is, and held through the same seam.</summary>
    [Fact]
    public void The_same_on_a_real_disk()
    {
        foreach (var start in Starts().Where((start, i) => start.IsAnyway && i % 3 == 0))
        {
            var folder = Directory.CreateTempSubdirectory("dig-state-").FullName;
            try
            {
                var file = Path.Combine(folder, "layout.json");
                var memory = start.Make();
                foreach (var (path, text) in memory.All)
                {
                    File.WriteAllText(path.Replace(Folder, folder, StringComparison.Ordinal), text);
                }

                var held = new HeldOnDisk([.. memory.Busy.Select(path => path.Replace(Folder, folder, StringComparison.Ordinal))]);
                var storage = new LayoutStorage(file, null, held) { Patience = TimeSpan.Zero };
                storage.LoadAnyway();
                storage.Save(Bar("one"));
                storage.Save(Bar("two"));
                var again = new LayoutStorage(file) { Patience = TimeSpan.Zero }.Load();
                Assert.False(again.IsBusy);
                var all = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToHashSet();
                Assert.All(start.Contents.Where(content => !(content.Key == Backup && start.IsClean)), content => Assert.Contains(content.Value, all));
                Assert.Empty(Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories));
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private sealed class HeldOnDisk(IReadOnlyCollection<string> held) : LayoutFiles
    {
        private void Free(params string[] paths)
        {
            if (paths.FirstOrDefault(held.Contains) is { } path)
            {
                throw new IOException($"held: {path}", unchecked((int)0x80070020));
            }
        }

        public override byte[] Read(string path)
        {
            Free(path);
            return base.Read(path);
        }

        public override void Move(string from, string to, bool overwrite)
        {
            Free(from, to);
            base.Move(from, to, overwrite);
        }

        public override void Replace(string from, string to, string backup)
        {
            Free(from, to, backup);
            base.Replace(from, to, backup);
        }

        public override void Delete(string path)
        {
            Free(path);
            base.Delete(path);
        }
    }

    /// <summary>Review 86 S8: a folder that cannot be reached has no first start in it, and the bar there is not written over when it is back.</summary>
    [Fact]
    public void A_folder_out_of_reach_is_asked_about_and_keeps_its_bar()
    {
        var start = new Start([State.Readable, State.Readable, State.Missing, State.Missing], false, false);
        var disk = start.Make();
        disk.IsOutOfReach = true;
        var storage = Storage(disk);
        Assert.True(storage.Load() is { IsBusy: true, IsOutOfReach: true, IsFirstRun: false });
        Assert.True(storage.LoadAnyway() is { IsFirstRun: false, IsUnconfirmed: true });
        Assert.Throws<IOException>(() => storage.Save(Bar("one")));
        disk.IsOutOfReach = false;
        storage.Save(Bar("two"));
        Assert.Equal(start.Contents[Main], disk.Text(Main));
        NothingIsLost(start, disk, "once it is back");
    }

    /// <summary>Review 86 S1: the good backup was held, the small bar saved instead is layout.json, and the user is told of the backup.</summary>
    [Fact]
    public void A_backup_that_was_held_is_offered_at_the_next_start_and_outlives_every_save()
    {
        var start = new Start([State.Unreadable, State.Busy, State.Missing, State.Missing], false, true);
        var disk = start.Make();
        Assert.Equal(Backup, Storage(disk).Load().BusyFile);
        var storage = Storage(disk);
        var load = storage.LoadAnyway();
        Assert.Null(load.Shown);
        Assert.Equal(Backup, load.LeftAsTheyAre);
        storage.Save(Bar("small"));
        disk.Busy.Clear();
        for (var i = 0; i < 30; i++)
        {
            storage = Storage(disk);
            load = storage.Load();
            Assert.True(load is { Shown: LayoutFileKind.Main, IsUnconfirmed: true } && load.AlsoKept.SequenceEqual([LayoutFileKind.Backup]));
            Assert.Equal("{ layout.json", disk.Text(load.UnreadableKeptAt!)); // named as long as it is not answered
            storage.Save(Bar($"small {i}"));
            storage.Save(Bar($"small {i}!"));
        }

        Assert.Equal(start.Contents[Backup], disk.Text(Backup));
        NothingIsLost(start, disk, "after thirty starts");
    }

    /// <summary>Review 86 S5: cut short between the mark and the move, the next start still has the file and names where it goes.</summary>
    [Fact]
    public void The_mark_is_there_before_a_file_is_moved()
    {
        var start = new Start([State.Unreadable, State.Missing, State.Missing, State.Missing], false, false);
        var disk = start.Make();
        disk.Left = 2; // the mark's temporary file, and its name
        Assert.Throws<Ended>(() => Storage(disk).Load());
        Assert.NotNull(disk.Text(Mark));
        Assert.NotNull(disk.Text(Main));
        var load = Storage(disk.Copy()).Load();
        Assert.True(load is { IsUnconfirmed: true, IsFirstRun: false });
        Assert.Single(load.UnreadableKeptAt!.Split('\n'));
    }

    /// <summary>Review 86 S7: whatever was put aside is named, the chosen bar's own file too.</summary>
    [Fact]
    public void Every_file_put_aside_is_named()
    {
        var disk = new Start([State.Unreadable, State.Unreadable, State.Unreadable, State.Unreadable], false, false).Make();
        var load = Storage(disk).Load();
        Assert.Equal(["{ layout.json", "{ layout.json.bak", "{ layout.json.chosen", "{ layout.json.meanwhile"], load.UnreadableKeptAt!.Split('\n').Select(disk.Text).Order(StringComparer.Ordinal));
        Assert.True(Storage(new Start([State.Missing, State.Missing, State.Missing, State.Unreadable], false, false).Make()).Load() is { IsFirstRun: false, IsUnconfirmed: true, UnreadableKeptAt: not null });
    }
}
