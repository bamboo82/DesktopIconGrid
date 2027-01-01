using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Tests;

/// <summary>An import that fails leaves the target as it was, and one that is cut short leaves nothing unfindable (review 87 C2, C9).</summary>
public sealed class DataImportCutShortTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private readonly string _root = Directory.CreateTempSubdirectory("dig-import-").FullName;
    private int _count;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>The program ended.</summary>
    private sealed class Ended : Exception;

    /// <summary>The disk as it is, on which one operation fails, or is the last one.</summary>
    private sealed class Cut(int at, bool ends) : LayoutFiles
    {
        private int _done;

        public bool HasCut { get; private set; }

        private void Before()
        {
            if (ends && HasCut)
            {
                throw new Ended();
            }

            if (!ends && ++_done == at)
            {
                HasCut = true;
                throw new IOException("the disk is full");
            }
        }

        private void After()
        {
            if (ends && ++_done == at)
            {
                HasCut = true;
                throw new Ended();
            }
        }

        private void Do(Action action)
        {
            Before();
            action();
            After();
        }

        public override void WriteNew(string path, byte[] bytes) => Do(() => base.WriteNew(path, bytes));

        public override void Copy(string from, string to) => Do(() => base.Copy(from, to));

        public override void Move(string from, string to, bool overwrite) => Do(() => base.Move(from, to, overwrite));

        public override void Replace(string from, string to, string backup) => Do(() => base.Replace(from, to, backup));

        public override void Delete(string path) => Do(() => base.Delete(path));

        public override void DeleteFolder(string folder) => Do(() => base.DeleteFolder(folder));
    }

    private static string Text(string name) => $$"""{ "version": 1, "items": [ { "$type": "shortcut", "id": "{{Guid.NewGuid()}}", "name": "{{name}}", "location": "x" } ] }""";

    private string Folder(params (string Name, string Text)[] files)
    {
        var folder = Path.Combine(_root, $"{++_count}");
        foreach (var (name, text) in files)
        {
            var path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        return folder;
    }

    private static Dictionary<string, string> Files(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(path => Path.GetRelativePath(folder, path), File.ReadAllText);

    /// <summary>A held bar with files put aside, or a clean one, into a folder with another bar in several states, or an empty one.</summary>
    public static TheoryData<bool, string> Cases => new()
    {
        { true, "held" }, { true, "clean" }, { true, "empty" }, { false, "held" }, { false, "clean" }, { false, "empty" },
    };

    private (string Source, string Target) Make(bool isSourceHeld, string target)
    {
        var source = Folder(
            ("layout.json", isSourceHeld ? "{ no json" : Text("new")), ("layout.json.bak", Text("new backup")), ("usage.json", "new usage"), (Path.Combine("icons", "a.png"), "new picture"));
        if (isSourceHeld)
        {
            new LayoutStorage(Path.Combine(source, "layout.json")).Load();
        }

        (string, string)[] others = [("usage.json", "old usage"), (Path.Combine("icons", "a.png"), "old picture"), ("layout.json", Text("old")), ("layout.json.bak", Text("old backup"))];
        var there = target switch
        {
            "held" => Folder([.. others, ("layout.json.chosen", Text("old chosen")), ("layout.json.meanwhile", Text("old meanwhile")), ("layout.json.corrupt-1", "{ old"), ("layout.json.unconfirmed", "layout.json.corrupt-1")]),
            "clean" => Folder(others),
            _ => Folder(("readme.txt", "mine")),
        };
        return (source, there);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_step_that_fails_puts_the_targets_files_back(bool isSourceHeld, string state)
    {
        for (var at = 1; ; at++)
        {
            var (source, target) = Make(isSourceHeld, state);
            var (sourceBefore, targetBefore) = (Files(source), Files(target));
            var files = new Cut(at, ends: false);
            var result = DataImport.Run(source, target, null, Now, null, null, files);
            Assert.Equal(sourceBefore, Files(source));
            if (result.Problem is not null)
            {
                Assert.True(files.HasCut);
                Assert.Empty(result.Copied);
                Assert.Empty(result.KeptAside);
                Assert.Equal(targetBefore.OrderBy(file => file.Key), Files(target).OrderBy(file => file.Key));
            }
            else
            {
                Assert.Contains("layout.json", result.Copied);
                Assert.Equal(isSourceHeld, new LayoutStorage(Path.Combine(target, "layout.json")).Load().IsUnconfirmed);
            }

            if (!files.HasCut)
            {
                Assert.True(at > 5);
                break;
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Ended_after_any_step_everything_is_there_and_the_next_start_is_held_or_as_it_should_be(bool isSourceHeld, string state)
    {
        for (var at = 1; ; at++)
        {
            var (source, target) = Make(isSourceHeld, state);
            var (sourceBefore, targetBefore) = (Files(source), Files(target));
            var files = new Cut(at, ends: true);
            try
            {
                DataImport.Run(source, target, null, Now, null, null, files);
            }
            catch (Ended)
            {
            }

            Assert.Equal(sourceBefore, Files(source));
            var load = new LayoutStorage(Path.Combine(target, "layout.json")).Load();
            var all = Files(target).Values.ToHashSet();
            Assert.All(targetBefore.Where(file => file.Key != "layout.json.unconfirmed"), file => Assert.Contains(file.Value, all));
            if (!load.IsUnconfirmed && !load.IsFirstRun)
            {
                Assert.Contains(Assert.Single(load.Layout.Items).Name, state == "clean" ? ["old", "new"] : (string[])["new"]); // one whole bar
                Assert.False(isSourceHeld && load.Layout.Items[0].Name == "new");
            }

            if (state == "held" && !load.IsUnconfirmed)
            {
                Assert.False(isSourceHeld); // only a clean bar in full ends that folder's own question
            }

            if (!files.HasCut)
            {
                break;
            }
        }
    }
}
