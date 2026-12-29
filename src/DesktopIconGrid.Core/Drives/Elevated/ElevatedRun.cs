namespace DesktopIconGrid.Core.Drives.Elevated;

/// <summary>
/// What the elevated helper does with the letters (0.20.0 plan 53 WP6). The list is what any program of the user may have
/// written, so it only ever makes a drive on a free letter and removes one it made itself, still to the same path.
/// </summary>
/// <param name="maker">Windows' calls, each answering within its time.</param>
/// <param name="passwordOf">The remembered password of a mapping with a user name; none when there is none.</param>
/// <param name="isPlainFolder">A folder that is there and is not itself a link.</param>
/// <param name="save">Writes the state down: before a drive is made, so one made just before a stop is still known as the helper's.</param>
public sealed class ElevatedRun(IDriveMaker maker, Func<DriveMapping, string?> passwordOf, Func<string, bool> isPlainFolder, Action<ElevatedState> save)
{
    public ElevatedState Run(DriveList list, ElevatedState before)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(before);
        var wanted = list.Mappings.Where(mapping => list.Elevated.Contains(mapping.Letter)).ToList();
        var now = new SortedDictionary<char, ElevatedDrive>();
        foreach (var made in before.Drives.Where(drive => drive.Made))
        {
            if (Remains(made, wanted) is { } left)
            {
                now[made.Letter] = left;
            }
        }

        save(new ElevatedState([.. now.Values]));
        foreach (var mapping in wanted)
        {
            var mine = now.GetValueOrDefault(mapping.Letter);
            if (mine is not null && !DrivePaths.Same(mine.Path, mapping.Path))
            {
                continue; // the one before is still there (its files are open) and still the helper's: that is what is told
            }

            now[mapping.Letter] = Make(mapping, mine is not null, intent =>
            {
                now[mapping.Letter] = intent;
                save(new ElevatedState([.. now.Values]));
            });
        }

        return new ElevatedState([.. now.Values]);
    }

    /// <summary>Removes every drive the helper made, for when the option is turned off; what could not be removed.</summary>
    public IReadOnlyList<ElevatedDrive> RemoveAll(ElevatedState before) =>
        before.Drives.Where(drive => drive.Made).Select(drive => Remains(drive, [])).OfType<ElevatedDrive>().ToList();

    /// <summary>A drive made earlier: kept while the list wants it, else removed; none when it is not the helper's any more.</summary>
    private ElevatedDrive? Remains(ElevatedDrive made, IReadOnlyList<DriveMapping> wanted)
    {
        if (DriveMapping.Make(made.Letter, made.Path) is not { } drive
            || DriveState.Of(drive, maker.Look(drive.Letter)).Kind != DriveStateKind.Connected)
        {
            return null; // gone (a new sign-in), or something else is on the letter now
        }

        if (wanted.Any(mapping => mapping.Letter == drive.Letter && DrivePaths.Same(mapping.Path, drive.Path)))
        {
            return made with { Failure = DriveFailure.None, Code = 0 };
        }

        var result = DriveResult.FromCode(drive.Kind, maker.Remove(drive, force: false));
        return result.Ok ? null : made with { Failure = result.Failure, Code = result.Code };
    }

    private ElevatedDrive Make(DriveMapping mapping, bool isMine, Action<ElevatedDrive> intend)
    {
        ElevatedDrive Failed(DriveFailure failure, int code = 0, bool made = false) => new(mapping.Letter, mapping.Path, made, failure, code);

        switch (DriveState.Of(mapping, maker.Look(mapping.Letter)).Kind)
        {
            case DriveStateKind.Connected:
                return new ElevatedDrive(mapping.Letter, mapping.Path, isMine); // made by something else to the same place: there, but not the helper's
            case DriveStateKind.Taken:
                return Failed(DriveFailure.LetterTaken);
        }

        if (mapping.Kind == DriveKind.Subst && !isPlainFolder(mapping.Path))
        {
            return Failed(DriveFailure.NoFolder);
        }

        var user = mapping.Kind == DriveKind.Network && mapping.User.Length > 0 ? mapping.User : null;
        var password = user is null ? null : passwordOf(mapping);
        if (user is not null && password is null)
        {
            return Failed(DriveFailure.PasswordNeeded);
        }

        intend(new ElevatedDrive(mapping.Letter, mapping.Path, Made: true));
        var result = DriveResult.FromCode(mapping.Kind, maker.Make(mapping, user, password));

        // No answer in time: the call may still make it, so it stays the helper's.
        return result.Ok ? new ElevatedDrive(mapping.Letter, mapping.Path, Made: true) : Failed(result.Failure, result.Code, result.Failure == DriveFailure.NoAnswer);
    }
}
