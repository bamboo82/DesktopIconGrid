using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Core.Drives.Elevated;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.20.0 plan 53: what the elevated drive helper refuses, makes and removes, and how its task is told.</summary>
public sealed class ElevatedDrivesTests
{
    private const string Me = "S-1-5-21-1-2-3-1001";
    private const string Pf = @"C:\Program Files";
    private const string Folder = @"C:\Users\me\AppData\Roaming\DesktopIconGrid";
    private const string Exe = @"C:\Program Files\DesktopIconGrid\ElevatedDrives\0.20.0\DesktopIconGrid.ElevatedDrives.exe";

    private static readonly ElevatedFacts Right = new(true, Exe, Pf, "0.20.0", Me, Folder, Me, @"C:\Users\me");

    private static DriveMapping Work(char letter) => DriveMapping.Make(letter, @"D:\Work\" + letter)!;

    private static DriveMapping Share(char letter, string user = "") => DriveMapping.Make(letter, @"\\nas\" + letter, user: user)!;

    private static DriveList List(params DriveMapping[] mappings) => new(mappings, Elevated: string.Concat(mappings.Select(mapping => mapping.Letter)));

    [Fact]
    public void A_run_is_refused_unless_elevated_from_the_copy_for_the_folders_own_user()
    {
        Assert.Equal(ElevatedExit.Done, Right.Check());
        Assert.Equal(ElevatedExit.NotElevated, (Right with { IsElevated = false }).Check());
        Assert.Equal(ElevatedExit.WrongPlace, (Right with { Exe = @"D:\Bar\DesktopIconGrid.ElevatedDrives.exe" }).Check());
        Assert.Equal(ElevatedExit.WrongPlace, (Right with { Exe = Exe.Replace("0.20.0", "0.19.0", StringComparison.Ordinal) }).Check());
        Assert.Equal(ElevatedExit.WrongPlace, (Right with { Exe = null }).Check());
        Assert.Equal(ElevatedExit.Done, (Right with { FolderOwner = "S-1-5-32-544" }).Check()); // in the user's profile
        Assert.Equal(ElevatedExit.Done, (Right with { Folder = @"E:\Bar\data" }).Check()); // owned by them
        Assert.Equal(ElevatedExit.WrongFolder, (Right with { Folder = @"E:\Bar\data", FolderOwner = "S-1-5-32-544" }).Check());
        Assert.Equal(ElevatedExit.WrongFolder, (Right with { Folder = @"C:\Users\me2\data", FolderOwner = null }).Check()); // not a longer name's
        Assert.Equal(ElevatedExit.WrongFolder, (Right with { Folder = @"C:\Users\you\data", FolderOwner = "S-1-5-21-1-2-3-1002" }).Check());
        Assert.Equal(ElevatedExit.BadArguments, (Right with { Folder = @"C:\Users\me\..\you" }).Check());
        Assert.Equal(ElevatedExit.BadArguments, (Right with { Folder = "data" }).Check());
    }

    [Theory]
    [InlineData(@"C:\Data", "--run \"C:\\Data\"")]
    [InlineData(@"D:\", "--run \"D:\\\\\"")]
    [InlineData(@"C:\資料 夾\", "--run \"C:\\資料 夾\"")]
    [InlineData(@"C:\%TEMP%\x", null)]
    [InlineData(@"C:\$(Arg0)", null)]
    [InlineData("C:\\a\" --register \"b", null)]
    [InlineData("relative", null)]
    public void The_tasks_argument_is_literal(string folder, string? expected) => Assert.Equal(expected, ElevatedNames.RunArguments(folder));

    [Theory]
    [InlineData(Exe, "0.20.0")]
    [InlineData(@"C:\Program Files\DesktopIconGrid\ElevatedDrives\DesktopIconGrid.ElevatedDrives.exe", null)]
    [InlineData(@"C:\Program Files\DesktopIconGrid\ElevatedDrives\..\DesktopIconGrid.ElevatedDrives.exe", null)]
    [InlineData(@"C:\Program Files\DesktopIconGrid\ElevatedDrives\1.0\x\DesktopIconGrid.ElevatedDrives.exe", null)]
    [InlineData(@"C:\Program Files\DesktopIconGrid\ElevatedDrives\1.0\cmd.exe", null)]
    [InlineData(@"C:\Bar\DesktopIconGrid.ElevatedDrives.exe", null)]
    [InlineData(null, null)]
    public void A_copy_is_told_from_its_place(string? exe, string? version) => Assert.Equal(version, ElevatedNames.VersionOf(Pf, exe));

    [Fact]
    public void The_task_is_told_from_its_own_text()
    {
        var arguments = ElevatedNames.RunArguments(@"C:\Users\me\R&D")!;
        var xml = ElevatedTask.Xml(Exe, arguments, Me);
        ElevatedTaskCheck Check(string? text, string version = "0.20.0") => ElevatedTaskCheck.Of(text, Pf, version, arguments, Me);

        Assert.Equal(new(ElevatedTaskKind.Current, "0.20.0"), Check(xml));
        Assert.Equal(new(ElevatedTaskKind.OtherVersion, "0.20.0"), Check(xml, "0.21.0"));
        Assert.Equal(ElevatedTaskKind.None, Check(null).Kind);
        foreach (var (from, to) in new[]
        {
            (Exe, @"C:\Users\me\evil.exe"),
            (Exe, Exe.Replace(@"C:\Program Files", "%ProgramFiles%", StringComparison.Ordinal)),
            ("R&amp;D", "Other"),
            ("HighestAvailable", "LeastPrivilege"),
            ("InteractiveToken", "S4U"),
            (Me, "S-1-5-18"),
            ("<Triggers />", "<Triggers><LogonTrigger /></Triggers>"),
            ("</Exec>", "</Exec><Exec><Command>cmd.exe</Command></Exec>"),
            ("</Arguments>", "</Arguments><WorkingDirectory>C:\\Users\\me</WorkingDirectory>"),
            ("</Task>", ""),
        })
        {
            Assert.Contains(from, xml, StringComparison.Ordinal);
            Assert.Equal(ElevatedTaskKind.Changed, Check(xml.Replace(from, to, StringComparison.Ordinal)).Kind);
        }

        Assert.Contains($"(A;;GRGX;;;{Me})", xml, StringComparison.Ordinal); // the user reads and starts it, no more
    }

    [Fact]
    public void It_makes_what_is_wanted_and_removes_only_what_it_made()
    {
        var maker = new Machine();
        maker.Letters['V'] = new(DriveOwner.Subst, @"D:\Work\V"); // there already, by something else, to the same place
        maker.Letters['T'] = new(DriveOwner.Disk);
        var saved = new List<ElevatedState>();
        var run = maker.Helper(saved);

        var list = List(Work('X'), Share('Y', "admin"), Work('V'), Work('T')) with { Mappings = [Work('X'), Share('Y', "admin"), Work('V'), Work('T'), Work('U')] };
        var first = run.Run(list, ElevatedState.Empty);
        Assert.Equal(['X', 'Y'], maker.Made.Select(made => made.Letter));
        Assert.Equal(("admin", "secret"), (maker.Made[1].User, maker.Made[1].Password));
        Assert.Equal([('T', false, false), ('V', true, false), ('X', true, true), ('Y', true, true)], first.Drives.Select(drive => (drive.Letter, drive.IsThere, drive.Made)));
        Assert.Equal(DriveFailure.LetterTaken, first.Find('T')!.Failure);
        Assert.Null(first.Find('U')); // in the list, but not connected in the bar
        Assert.Contains(saved, state => state.Find('Y') is { Made: true } && !state.Drives.Any(drive => !drive.IsThere)); // written down before it is made

        var second = run.Run(List(Share('Y', "admin")), first);
        Assert.Equal(['X'], maker.Removed); // not V: and not T:
        Assert.Equal(2, maker.Made.Count);
        Assert.Equal(['Y'], second.Drives.Select(drive => drive.Letter));

        Assert.Empty(run.RemoveAll(second));
        Assert.Equal(['X', 'Y'], maker.Removed);
        Assert.Equal(['C', 'T', 'V'], maker.Letters.Keys.Order());
    }

    [Fact]
    public void A_changed_or_forged_entry_never_takes_another_drive_away()
    {
        // Made X: earlier; since then something else is on it.
        var maker = new Machine();
        maker.Letters['X'] = new(DriveOwner.Subst, @"C:\Other");
        var before = new ElevatedState([new('X', @"D:\Work\X", Made: true)]);
        Assert.Empty(maker.Helper().Run(List(), before).Drives);
        Assert.Empty(maker.Removed);

        // The system's drive in the list.
        var forged = maker.Helper().Run(List(DriveMapping.Make('C', @"D:\Evil")!), ElevatedState.Empty);
        Assert.Equal((DriveFailure.LetterTaken, false), (forged.Find('C')!.Failure, forged.Find('C')!.Made));
        Assert.Empty(maker.Made);
    }

    [Fact]
    public void Failures_are_told_and_a_drive_whose_files_are_open_stays_the_helpers()
    {
        var maker = new Machine { Links = { @"D:\Work\W" } };
        maker.Codes['Z'] = 121; // no answer in time
        maker.Codes['Q'] = 1326;
        var state = maker.Helper().Run(List(Work('W'), Share('P', "nobody"), Share('Z'), Share('Q')), ElevatedState.Empty);
        Assert.Equal((DriveFailure.NoFolder, false), (state.Find('W')!.Failure, state.Find('W')!.Made));
        Assert.Equal(DriveFailure.PasswordNeeded, state.Find('P')!.Failure);
        Assert.Equal((DriveFailure.NoAnswer, true), (state.Find('Z')!.Failure, state.Find('Z')!.Made)); // it may still come
        Assert.Equal((DriveFailure.WrongAccount, 1326, false), (state.Find('Q')!.Failure, state.Find('Q')!.Code, state.Find('Q')!.Made));

        maker = new Machine();
        state = maker.Helper().Run(List(Share('Y')), ElevatedState.Empty);
        maker.FilesOpen = true;
        state = maker.Helper().Run(List(DriveMapping.Make('Y', @"\\nas\new")!), state);
        Assert.Equal((@"\\nas\Y", DriveFailure.FilesOpen, true), (state.Find('Y')!.Path, state.Find('Y')!.Failure, state.Find('Y')!.Made));
        maker.FilesOpen = false;
        state = maker.Helper().Run(List(DriveMapping.Make('Y', @"\\nas\new")!), state);
        Assert.Equal((@"\\nas\new", true, true), (state.Find('Y')!.Path, state.Find('Y')!.IsThere, state.Find('Y')!.Made));
    }

    [Theory]
    [InlineData("[1", null)]
    [InlineData("""{"accounts":7}""", null)]
    [InlineData("""{"accounts":[{"target":"\\\\nas","user":"other","password":"p"}]}""", null)]
    [InlineData("""{"accounts":[{"target":"\\\\nas","user":"ADMIN","password":7}]}""", null)]
    [InlineData("""{"accounts":[3,{"target":"\\\\NAS","user":"ADMIN","password":"p"}]}""", "opened p")]
    public void A_password_is_the_servers_for_the_mappings_own_user(string file, string? expected)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(file);
        Assert.Equal(expected, ElevatedAccounts.PasswordOf(bytes, Share('Y', "admin"), kept => "opened " + kept));
        Assert.Null(ElevatedAccounts.PasswordOf(null, Share('Y', "admin"), kept => kept));
        Assert.Null(ElevatedAccounts.PasswordOf(bytes, Work('X'), kept => kept));
    }

    [Fact]
    public void A_list_that_is_not_one_changes_nothing_and_another_PCs_is_not_taken()
    {
        static DriveList? Of(string text, string? pc = "me") => ElevatedAccounts.ListOf(System.Text.Encoding.UTF8.GetBytes(text), pc);

        const string file = """{"pcs":{"me":{"elevated":"XC","drives":[{"letter":"X","path":"D:\\x"},{"letter":"Q","path":"\\\\.\\pipe"},{"letter":"1","path":"D:\\y"}]}}}""";
        Assert.Equal('X', Assert.Single(Of(file)!.Mappings).Letter);
        Assert.Equal("CX", Of(file)!.Elevated);
        Assert.Empty(Of(file, "you")!.Mappings);
        Assert.Null(Of("[]"));
        Assert.Null(Of("""{"pcs":[]}"""));
        Assert.Null(Of("{"));
        Assert.Null(Of(file, null));
        Assert.Null(ElevatedAccounts.ListOf(null, "me"));
    }

    [Fact]
    public void The_state_is_written_and_read_and_a_broken_one_is_none()
    {
        var state = new ElevatedState([new('X', @"D:\工作", true), new('Y', @"\\nas\y", false, DriveFailure.Denied, 5)], "0:1a2b", 638_000);
        var read = ElevatedState.From(state.ToBytes());
        Assert.Equal(state.Drives, read.Drives);
        Assert.Equal((state.Session, state.Finished), (read.Session, read.Finished));
        Assert.Empty(ElevatedState.From("not json"u8).Drives);
        Assert.Empty(ElevatedState.From("""{"drives":[{"letter":"X","path":"..\\x","made":true},{"letter":"XY","path":"D:\\x"},7]}"""u8).Drives);
    }

    [Fact]
    public void The_lists_letters_for_the_helper_go_with_it_and_only_letters()
    {
        var folder = Directory.CreateTempSubdirectory("dig-elevated-").FullName;
        try
        {
            var file = Path.Combine(folder, DriveMappings.FileName);
            var mappings = new DriveMappings(file, () => "pc");
            Assert.True(mappings.Update(list => list with { Mappings = [Work('X')] }));
            Assert.DoesNotContain("elevated", File.ReadAllText(file), StringComparison.Ordinal); // nothing of it while the option is off
            Assert.True(mappings.Update(list => list with { Elevated = "XY" }));
            Assert.True(mappings.Update(list => list with { HideOthers = true }));
            Assert.Equal("XY", new DriveMappings(file, () => "pc").Load().Elevated);
            Assert.Equal("BX", DriveListJson.ListOf(JsonNode.Parse("""{"elevated":"X:b\\B X"}""") as JsonObject).Elevated);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class Machine : IDriveMaker
    {
        public SortedDictionary<char, DriveLook> Letters { get; } = new() { ['C'] = new(DriveOwner.Disk) };

        public Dictionary<char, int> Codes { get; } = [];

        public HashSet<string> Links { get; } = [];

        public List<(char Letter, string? User, string? Password)> Made { get; } = [];

        public List<char> Removed { get; } = [];

        public bool FilesOpen { get; set; }

        public ElevatedRun Helper(List<ElevatedState>? saved = null) =>
            new(this, mapping => mapping.User == "admin" ? "secret" : null, path => !Links.Contains(path), state => saved?.Add(state));

        public DriveLook Look(char letter) => Letters.GetValueOrDefault(letter);

        public int Make(DriveMapping mapping, string? user, string? password)
        {
            Made.Add((mapping.Letter, user, password));
            if (Codes.TryGetValue(mapping.Letter, out var code))
            {
                return code;
            }

            Letters[mapping.Letter] = new(mapping.Kind == DriveKind.Network ? DriveOwner.Network : DriveOwner.Subst, mapping.Path);
            return 0;
        }

        public int Remove(DriveMapping mapping, bool force)
        {
            Assert.False(force);
            if (FilesOpen)
            {
                return 2401;
            }

            Removed.Add(mapping.Letter);
            Letters.Remove(mapping.Letter);
            return 0;
        }

        public void Label(DriveMapping mapping, string label) => Assert.Fail("the helper writes no labels");
    }
}
