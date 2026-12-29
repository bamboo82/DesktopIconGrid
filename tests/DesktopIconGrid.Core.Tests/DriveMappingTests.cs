using System.Globalization;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Resources;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.20.0 plan 52 WP1: the kinds, this PC's list and its file, the letters' states, the words and the desk.</summary>
public sealed class DriveMappingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-drives-").FullName;

    private string File1 => Path.Combine(_folder, DriveMappings.FileName);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private DriveMappings Store(string? pc = "pc-a") => new(File1, () => pc);

    private static DriveMapping Subst(char letter = 'Y') => DriveMapping.Make(letter, @"D:\Work\CG", "Work")!;

    private static DriveMapping Share(char letter = 'Z') => DriveMapping.Make(letter, @"\\nas\d$\CG", "CG", "admin")!;

    [Theory]
    [InlineData(@"D:\Work\CG", DriveKind.Subst)]
    [InlineData(@"d:\", DriveKind.Subst)]
    [InlineData(@"D:/Work/", DriveKind.Subst)]
    [InlineData(@" D:\My work ", DriveKind.Subst)]
    [InlineData(@"\\server\share", DriveKind.Network)]
    [InlineData(@"\\server\share\deep\er\", DriveKind.Network)]
    [InlineData(@"\\10.66.1.168\d$\CG", DriveKind.Network)]
    [InlineData(@"\\server", DriveKind.Refused)]
    [InlineData(@"\\server\", DriveKind.Refused)]
    [InlineData(@"\\server\\deep", DriveKind.Refused)]
    [InlineData(@"\\?\D:\Work", DriveKind.Refused)]
    [InlineData(@"\\.\PhysicalDrive0", DriveKind.Refused)]
    [InlineData(@"\\.\pipe\x", DriveKind.Refused)]
    [InlineData(@"\??\D:\Work", DriveKind.Refused)]
    [InlineData(@"Work\CG", DriveKind.Refused)]
    [InlineData(@"D:Work", DriveKind.Refused)]
    [InlineData(@"\Work", DriveKind.Refused)]
    [InlineData(@"D:\Work\..\CG", DriveKind.Refused)]
    [InlineData(@"D:\NUL", DriveKind.Refused)]
    [InlineData(@"D:\com1.txt", DriveKind.Refused)]
    [InlineData("D:\\Wo\"rk", DriveKind.Refused)]
    [InlineData("D:\\Wo\nrk", DriveKind.Refused)]
    [InlineData(@"D:\a:b", DriveKind.Refused)]
    [InlineData("", DriveKind.Refused)]
    [InlineData(null, DriveKind.Refused)]
    public void The_kind_is_told_by_the_path_alone(string? path, DriveKind kind) => Assert.Equal(kind, DrivePaths.KindOf(path));

    [Fact]
    public void A_mapping_keeps_only_what_its_rules_allow()
    {
        Assert.Equal(new DriveMapping('Y', @"D:\Work", "", "", true), DriveMapping.Make('y', @"D:\Work\", "a\u202eb", "admin")); // no user for a folder
        Assert.Equal(32, DriveMapping.Make('Y', @"D:\Work", new string('x', 50))!.Label.Length);
        Assert.Null(DriveMapping.Make('1', @"D:\Work"));
        Assert.Null(DriveMapping.Make('D', @"d:\Work")); // a folder on the letter itself
        Assert.Equal(@"\\nas", DrivePaths.ServerOf(@"\\NAS\d$\CG"));
        Assert.Null(DrivePaths.ServerOf(@"D:\Work"));
    }

    [Fact]
    public void The_list_reads_back_and_belongs_to_this_PC()
    {
        Assert.True(Store().Update(_ => new DriveList([Subst(), Share()], CreateAtStart: false, NotifyFailures: false, HideOthers: true)));

        var read = Store().Load();
        Assert.Equal([Subst(), Share()], read.Mappings);
        Assert.Equal((false, false, true), (read.CreateAtStart, read.NotifyFailures, read.HideOthers));
        Assert.Empty(Store("pc-b").Load().Mappings); // a portable copy on another PC
        Assert.True(Store("pc-b").Load().CreateAtStart);
        Assert.True(Store("pc-b").Update(list => list with { Mappings = [Subst('X')] }));
        Assert.Equal(2, Store().Load().Mappings.Count);
        Assert.False(Store(null).Update(list => list)); // no key of its own: nothing is written
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void What_this_version_cannot_read_goes_back_as_it_was()
    {
        File.WriteAllText(File1, """
            {"version":3,"later":{"a":1},"pcs":{"pc-a":{"mood":"x","drives":[
              {"letter":"Y","path":"D:\\Work\\CG","label":"Work","later":7},
              {"letter":"?","path":"D:\\Else"}, 5]}}}
            """);
        var store = Store();
        Assert.Equal('Y', Assert.Single(store.Load().Mappings).Letter);
        Assert.True(store.Update(list => list with { Mappings = [list.Mappings[0] with { Letter = 'X' }, Share()] }));

        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(File1))!;
        Assert.Equal((3, 1, "x"), ((int)root["version"]!, (int)root["later"]!["a"]!, (string)root["pcs"]!["pc-a"]!["mood"]!));
        var drives = root["pcs"]!["pc-a"]!["drives"]!.AsArray();
        Assert.Equal(("X", 7), ((string)drives[0]!["letter"]!, (int)drives[0]!["later"]!)); // the letter changed, the rest went along
        Assert.Equal(("?", 5), ((string)drives[2]!["letter"]!, (int)drives[3]!));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"pcs\":5}")]
    [InlineData("{\"pcs\":{\"pc-a\":{\"x\":1,\"x\":2}}}")]
    public void A_file_that_is_not_this_apps_is_kept_beside_it(string content)
    {
        File.WriteAllText(File1, content);
        Assert.Empty(Store().Load().Mappings);
        Assert.Equal(content, File.ReadAllText(Assert.Single(Directory.GetFiles(_folder, "drives.json.corrupt-*"))));
        Assert.True(Store().Update(_ => new DriveList([Subst()])));
        Assert.Single(Store().Load().Mappings);
    }

    [Fact]
    public void Two_of_one_letter_are_not_written()
    {
        Assert.False(Store().Update(_ => new DriveList([Subst('Y'), Share('Y')])));
        Assert.False(File.Exists(File1));
    }

    public static TheoryData<string?, string?, bool, DriveStateKind, DriveOwner> States => new()
    {
        { null, null, false, DriveStateKind.Free, DriveOwner.None },
        { null, null, true, DriveStateKind.NotConnected, DriveOwner.None },
        { @"\??\D:\Work\CG", null, true, DriveStateKind.Connected, DriveOwner.Subst },
        { @"\??\d:\work\cg", null, true, DriveStateKind.Connected, DriveOwner.Subst },
        { @"\??\D:\Else", null, true, DriveStateKind.Taken, DriveOwner.Subst },
        { @"\??\D:\Work\CG", null, false, DriveStateKind.Taken, DriveOwner.Subst },
        { @"\Device\HarddiskVolume3", null, true, DriveStateKind.Taken, DriveOwner.Disk },
        { @"\Device\LanmanRedirector\;Y:0\nas\x", @"\\nas\x", true, DriveStateKind.Taken, DriveOwner.Network },
    };

    [Theory]
    [MemberData(nameof(States))]
    public void A_letters_state(string? device, string? network, bool mapped, DriveStateKind kind, DriveOwner owner)
    {
        var state = DriveState.Of(mapped ? Subst() : null, DriveLook.From(device, network));
        Assert.Equal((kind, owner), (state.Kind, state.Look.Owner));
    }

    [Fact]
    public void A_network_drive_is_the_lists_own_only_while_it_is_connected()
    {
        Assert.Equal(DriveStateKind.Connected, DriveState.Of(Share(), DriveLook.From(@"\Device\Mup\x", @"\\NAS\d$\cg")).Kind);
        Assert.Equal(DriveStateKind.NotConnected, DriveState.Of(Share(), DriveLook.From(null, @"\\nas\d$\CG")).Kind); // only remembered by Windows
        Assert.Equal(DriveStateKind.Taken, DriveState.Of(Share(), DriveLook.From(@"\??\UNC\nas\d$\CG", null)).Kind); // a subst to the share
    }

    [Theory]
    [InlineData(53, DriveFailure.NotFound)]
    [InlineData(67, DriveFailure.NotFound)]
    [InlineData(86, DriveFailure.WrongAccount)]
    [InlineData(1326, DriveFailure.WrongAccount)]
    [InlineData(5, DriveFailure.Denied)]
    [InlineData(85, DriveFailure.LetterTaken)]
    [InlineData(1219, DriveFailure.OtherAccount)]
    [InlineData(1222, DriveFailure.NoNetwork)]
    [InlineData(1231, DriveFailure.NoNetwork)]
    [InlineData(2401, DriveFailure.FilesOpen)]
    [InlineData(31337, DriveFailure.Other)]
    public void A_code_becomes_words_and_the_code_stays_in_the_log(int code, DriveFailure failure)
    {
        var result = DriveResult.FromCode(DriveKind.Network, code);
        Assert.Equal(failure, result.Failure);
        Assert.DoesNotContain(code.ToString(CultureInfo.InvariantCulture), result.Words, StringComparison.Ordinal);
        Assert.Contains(code.ToString(CultureInfo.InvariantCulture), result.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_failure_has_its_own_words_in_three_languages()
    {
        foreach (var language in new[] { "en", "zh-Hant", "zh-Hans" })
        {
            var names = Enum.GetNames<DriveFailure>().Where(name => name != nameof(DriveFailure.None)).ToList();
            var words = names.Select(name => CoreStrings.ResourceManager.GetString("Drives_" + name, CultureInfo.GetCultureInfo(language))).ToList();
            Assert.All(words, text => Assert.False(string.IsNullOrEmpty(text)));
            Assert.Equal(names.Count, words.Distinct().Count());
        }

        Assert.Equal(DriveFailure.NoFolder, DriveResult.FromCode(DriveKind.Subst, 3).Failure);
    }

    [Fact]
    public async Task The_desk_makes_and_removes_only_its_own()
    {
        var maker = new FakeDriveMaker();
        var desk = new DriveDesk(maker);
        var changed = new List<string>();
        desk.Changed += (_, root) => changed.Add(root);

        Assert.True((await desk.ConnectAsync(Share(), "secret")).Ok);
        Assert.Equal(("admin", "secret"), maker.LastAccount);
        Assert.Equal("CG", maker.Labels['Z']);
        Assert.True((await desk.ConnectAsync(Share(), "secret")).Ok); // there already
        Assert.True((await desk.ConnectAsync(Share('W') with { User = "" }, "secret")).Ok);
        Assert.Equal((null, null), maker.LastAccount); // the Windows sign-in takes no password
        Assert.Equal(2, maker.Made);

        maker.Drives['Y'] = new DriveLook(DriveOwner.Subst, @"D:\Else"); // another program's
        Assert.Equal(DriveFailure.LetterTaken, (await desk.ConnectAsync(Subst())).Failure);
        Assert.Equal(DriveFailure.LetterTaken, (await desk.DisconnectAsync(Subst())).Failure);
        Assert.Equal(DriveFailure.LetterTaken, (await desk.DisconnectAsync(Subst(), force: true)).Failure);
        Assert.Equal(0, maker.Removed);

        maker.Open = true;
        Assert.Equal(DriveFailure.FilesOpen, (await desk.DisconnectAsync(Share())).Failure);
        Assert.True((await desk.DisconnectAsync(Share(), force: true)).Ok);
        Assert.True((await desk.DisconnectAsync(Share())).Ok); // gone already
        Assert.Equal(string.Empty, maker.Labels['Z']); // taken away with the drive
        Assert.False(maker.Labels.ContainsKey('Y')); // the other program's is left alone
        Assert.Equal([@"Z:\", @"W:\", @"Z:\"], changed);
        Assert.Equal(26, (await desk.LookAsync())!.Count);
    }

    [Fact]
    public async Task A_dead_server_holds_only_its_letter_and_a_late_answer_is_told()
    {
        using var gate = new ManualResetEventSlim();
        var maker = new FakeDriveMaker { Hold = gate };
        var desk = new DriveDesk(maker, TimeSpan.FromMilliseconds(100));
        var late = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        desk.Changed += (_, root) => late.TrySetResult(root);

        Assert.Equal(DriveFailure.NoAnswer, (await desk.ConnectAsync(Share(), "p")).Failure);
        Assert.Equal(DriveFailure.NoAnswer, (await desk.ConnectAsync(Share(), "p")).Failure); // still hanging: not tried twice
        Assert.False(late.Task.IsCompleted);
        gate.Set();
        Assert.Equal(@"Z:\", await late.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(1, maker.Made);
    }

    [Fact]
    public async Task A_call_that_throws_is_a_failure_and_never_logs_what_it_said()
    {
        var desk = new DriveDesk(new FakeDriveMaker { Throw = "secret-word" });
        Assert.Equal(DriveFailure.Other, (await desk.ConnectAsync(Share(), "secret-word")).Failure);
        Assert.DoesNotContain(Diagnostics.AppLog.Default.Snapshot(), entry => entry.Message.Contains("secret-word", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_label_goes_to_a_drive_that_is_there_and_makes_none()
    {
        var maker = new FakeDriveMaker();
        var desk = new DriveDesk(maker);
        var mapping = DriveMapping.Make('X', @"D:\Work", "One")!;
        Assert.True((await desk.LabelAsync(mapping)).Ok);
        Assert.Equal((0, 0), (maker.Made, maker.Labels.Count));
        maker.Drives['X'] = new(DriveOwner.Subst, @"D:\Work");
        Assert.True((await desk.LabelAsync(mapping with { Label = "Two" })).Ok);
        Assert.Equal((0, "Two"), (maker.Made, maker.Labels['X']));
        maker.Drives['X'] = new(DriveOwner.Subst, @"D:\Other");
        await desk.LabelAsync(mapping);
        Assert.Equal("Two", maker.Labels['X']); // something else's drive
    }

    private sealed class FakeDriveMaker : IDriveMaker
    {
        public Dictionary<char, DriveLook> Drives { get; } = [];

        public (string? User, string? Password) LastAccount { get; private set; }

        public int Made { get; private set; }

        public int Removed { get; private set; }

        public bool Open { get; set; }

        public ManualResetEventSlim? Hold { get; init; }

        public string? Throw { get; init; }

        public Dictionary<char, string> Labels { get; } = [];

        public void Label(DriveMapping mapping, string label) => Labels[mapping.Letter] = label;

        public DriveLook Look(char letter)
        {
            lock (Drives)
            {
                return Drives.GetValueOrDefault(letter);
            }
        }

        public int Make(DriveMapping mapping, string? user, string? password)
        {
            Hold?.Wait();
            if (Throw is not null)
            {
                throw new InvalidOperationException(Throw);
            }

            Made++;
            LastAccount = (user, password);
            lock (Drives)
            {
                Drives[mapping.Letter] = new DriveLook(mapping.Kind == DriveKind.Subst ? DriveOwner.Subst : DriveOwner.Network, mapping.Path);
            }

            return 0;
        }

        public int Remove(DriveMapping mapping, bool force)
        {
            if (Open && !force)
            {
                return 2401;
            }

            Removed++;
            lock (Drives)
            {
                Drives.Remove(mapping.Letter);
            }

            return 0;
        }
    }
}
