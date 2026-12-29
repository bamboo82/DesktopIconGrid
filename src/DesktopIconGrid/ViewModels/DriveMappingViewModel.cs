using System.Collections.ObjectModel;
using DesktopIconGrid.Core.Drives;
using DesktopIconGrid.Infrastructure;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.ViewModels;

/// <summary>
/// A row of the window's list: one of this PC's mappings, one other software made (read only), or the last, 新增磁碟機…
/// (review 72 F1).
/// </summary>
public sealed class DriveRow(char letter, bool isOther) : ObservableObject
{
    private string _title = string.Empty;
    private string _path = string.Empty;
    private string _glyph = string.Empty;
    private DriveStanding _standing;

    public char Letter { get; } = letter;

    public bool IsOther { get; } = isOther;

    /// <summary>The last row, which empties the fields for a new entry.</summary>
    public bool IsNew { get; private init; }

    public static DriveRow New() => new('\0', isOther: false) { IsNew = true, _title = Strings.Drives_New, _glyph = "\uE710" };

    /// <summary><c>Y: (CG)</c>.</summary>
    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string Path
    {
        get => _path;
        private set => SetProperty(ref _path, value);
    }

    public string Glyph
    {
        get => _glyph;
        private set => SetProperty(ref _glyph, value);
    }

    public string State => _standing.Text ?? string.Empty;

    /// <summary>How the drive stands for programs run as administrator, where it differs (plan 53 WP7).</summary>
    public string ElevatedState { get; private set; } = string.Empty;

    public bool HasElevatedState => ElevatedState.Length > 0;

    /// <summary>This PC's own drive, there now: a double-click or Enter opens it (review 72 F3).</summary>
    public bool CanOpen => !IsOther && !IsNew && _standing.IsConnected;

    /// <summary>The whole path, and how to open the drive while it is there; none for the last row.</summary>
    public string? Tip => IsNew ? null : CanOpen ? Path + Environment.NewLine + Strings.Drives_OpenHint : Path;

    public bool HasFailed => _standing.HasFailed;

    /// <summary>For a screen reader: everything the row shows.</summary>
    public string Spoken => IsNew ? Title : $"{Title}, {Path}, {State}" + (HasElevatedState ? $", {ElevatedState}" : string.Empty);

    public void Show(string label, string? path, bool isNetwork, DriveStanding standing, string elevated = "")
    {
        Title = label.Length > 0 ? $"{Letter}: ({label})" : $"{Letter}:";
        Path = path ?? string.Empty;
        Glyph = isNetwork ? "\uE8CE" : "\uE8B7";
        _standing = standing;
        ElevatedState = elevated;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(ElevatedState));
        OnPropertyChanged(nameof(HasElevatedState));
        OnPropertyChanged(nameof(HasFailed));
        OnPropertyChanged(nameof(Spoken));
        OnPropertyChanged(nameof(CanOpen));
        OnPropertyChanged(nameof(Tip));
    }
}

/// <summary>
/// The 磁碟機對應 window (0.20.0 plan 52 WP3): this PC's list, the fields of the chosen entry or a new one, and the three
/// boxes. A typed password is only ever in the box and here while the window is open; a remembered one is never shown,
/// not even as dots (<see cref="ShowsRemembered"/> is a hint in the empty box).
/// </summary>
public sealed class DriveMappingViewModel : ObservableObject
{
    private readonly DriveService _drives;
    private readonly Func<string, string, bool> _confirm;
    private readonly DriveRow _new = DriveRow.New();
    private DriveRow _selected;
    private IReadOnlyList<char> _letters = [];
    private char? _letter;
    private string _label = string.Empty;
    private string _path = string.Empty;
    private string _user = string.Empty;
    private string _password = string.Empty;
    private bool _remember;
    private bool _isRemembered;
    private string _status = string.Empty;
    private bool _isBusy;
    private bool _reloading;

    /// <param name="confirm">Asks a question (title, message); true for yes.</param>
    public DriveMappingViewModel(DriveService drives, Func<string, string, bool> confirm)
    {
        _drives = drives ?? throw new ArgumentNullException(nameof(drives));
        _confirm = confirm ?? throw new ArgumentNullException(nameof(confirm));
        _selected = _new;
        _drives.Changed += OnDrivesChanged;
        if (_drives.ForAdministrators is { } administrators)
        {
            administrators.Changed += OnAdministratorsChanged;
        }

        Reload();
        LoadFields();
    }

    public ObservableCollection<DriveRow> Rows { get; } = [];

    /// <summary>The chosen entry, or the last row: the fields are a new one's. Choosing none (Ctrl+click) chooses that row.</summary>
    public DriveRow Selected
    {
        get => _selected;
        set
        {
            var chosen = value ?? _new;
            if (_reloading || ReferenceEquals(_selected, chosen) || chosen.IsOther)
            {
                return;
            }

            _selected = chosen;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsNewChosen));
            Status = string.Empty;
            ReloadLetters();
            LoadFields();
        }
    }

    /// <summary>The fields are a new entry's: 新增 is the default button.</summary>
    public bool IsNewChosen => _selected.IsNew;

    /// <summary>The letters with nothing behind them and no entry, from Z down, and the chosen entry's own.</summary>
    public IReadOnlyList<char> Letters
    {
        get => _letters;
        private set => SetProperty(ref _letters, value);
    }

    public char? Letter
    {
        get => _letter;
        set
        {
            if (!_reloading && SetProperty(ref _letter, value))
            {
                RefreshButtons();
            }
        }
    }

    public string Label
    {
        get => _label;
        set
        {
            if (SetProperty(ref _label, value ?? string.Empty))
            {
                RefreshButtons();
            }
        }
    }

    public string Path
    {
        get => _path;
        set
        {
            if (SetProperty(ref _path, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsNetwork));
                LookForRemembered();
                RefreshButtons();
            }
        }
    }

    /// <summary>The path is a network one: the account's fields show.</summary>
    public bool IsNetwork => DrivePaths.KindOf(Path) == DriveKind.Network;

    public string User
    {
        get => _user;
        set
        {
            if (SetProperty(ref _user, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasUser));
                LookForRemembered();
                RefreshButtons();
            }
        }
    }

    public bool HasUser => !string.IsNullOrWhiteSpace(User);

    /// <summary>What was typed in the password box; the box tells it, and is emptied by <see cref="PasswordCleared"/>, never filled.</summary>
    public string Password
    {
        get => _password;
        set
        {
            _password = value ?? string.Empty;
            OnPropertyChanged(nameof(ShowsRemembered));
            OnPropertyChanged(nameof(RememberedHint));
        }
    }

    public event EventHandler? PasswordCleared;

    public bool Remember
    {
        get => _remember;
        set => SetProperty(ref _remember, value);
    }

    public bool ShowsRemembered => _isRemembered && _password.Length == 0;

    /// <summary>已記住 over the empty box, and for a screen reader; empty when nothing is remembered.</summary>
    public string RememberedHint => ShowsRemembered ? Strings.Drives_Remembered : string.Empty;

    /// <summary>How the last thing asked for failed, or that it was saved; else empty.</summary>
    public string Status
    {
        get => _status;
        private set
        {
            IsStatusFailure = value.Length > 0;
            OnPropertyChanged(nameof(IsStatusFailure));
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    /// <summary>The status is a failure, in the colour of one.</summary>
    public bool IsStatusFailure { get; private set; }

    private void Say(string words)
    {
        Status = words;
        IsStatusFailure = false;
        OnPropertyChanged(nameof(IsStatusFailure));
    }

    public bool HasStatus => Status.Length > 0;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                RefreshButtons();
            }
        }
    }

    public bool IsIdle => !IsBusy;

    public bool CanAdd => !IsBusy && Described() is { } mapping && _drives.List.Find(mapping.Letter) is null && _drives.List.Mappings.Count < DriveMappings.MaxMappings;

    public bool CanSave => !IsBusy && Entry is { } entry && Described() is { } mapping
        && (mapping.Letter == entry.Letter || _drives.List.Find(mapping.Letter) is null);

    public bool CanRemove => !IsBusy && Entry is not null;

    public bool CanConnect => !IsBusy && Entry is not null;

    /// <summary>連線, or 中斷連線 while the chosen entry's drive is there.</summary>
    public string ConnectText => Entry is { } entry && _drives.IsConnected(entry) ? Strings.Drives_Disconnect : Strings.Drives_Connect;

    public bool CreateAtStart
    {
        get => _drives.List.CreateAtStart;
        set => SetBox(list => list with { CreateAtStart = value });
    }

    public bool NotifyFailures
    {
        get => _drives.List.NotifyFailures;
        set => SetBox(list => list with { NotifyFailures = value });
    }

    public bool HideOthers
    {
        get => _drives.List.HideOthers;
        set => SetBox(list => list with { HideOthers = value });
    }

    /// <summary>The chosen entry as the list has it.</summary>
    private DriveMapping? Entry => _selected.IsNew ? null : _drives.List.Find(_selected.Letter);

    /// <summary>The fourth box is offered at all (plan 53).</summary>
    public bool HasElevated => _drives.ForAdministrators is not null;

    /// <summary>The fourth box: what the registered task says, not what was last wished. Windows asks before it changes.</summary>
    public bool Elevated
    {
        get => _drives.ForAdministrators?.IsOn == true;
        set => _ = SetElevatedAsync(value);
    }

    public bool CanChangeElevated => _drives.ForAdministrators?.CanChange == true;

    public string ElevatedNote => _drives.ForAdministrators?.Note ?? string.Empty;

    /// <summary>The note is a link that registers this version, or plain text, or nothing.</summary>
    public bool CanUpdateElevated => _drives.ForAdministrators?.CanUpdate == true;

    public bool HasElevatedNote => ElevatedNote.Length > 0 && !CanUpdateElevated;

    public Task SetElevatedAsync(bool on) => _drives.ForAdministrators?.SetAsync(on) ?? Task.CompletedTask;

    public void Close()
    {
        _drives.Changed -= OnDrivesChanged;
        if (_drives.ForAdministrators is { } administrators)
        {
            administrators.Changed -= OnAdministratorsChanged;
        }
    }

    /// <summary>Chooses the entry of <paramref name="letter"/> (a notice's click).</summary>
    public void Select(char letter) => Selected = RowOf(char.ToUpperInvariant(letter)) ?? Selected;

    private DriveRow? RowOf(char letter) => Rows.FirstOrDefault(row => !row.IsOther && !row.IsNew && row.Letter == letter);

    public Task AddAsync() => CanAdd ? StoreAsync(null) : Task.CompletedTask;

    public Task SaveAsync() => CanSave ? StoreAsync(Entry) : Task.CompletedTask;

    /// <summary>Asks, removes the drive and the entry, and forgets a password of a server no other entry uses.</summary>
    public async Task RemoveAsync()
    {
        if (!CanRemove || Entry is not { } entry || !_confirm(Strings.Special_Drives_Name, string.Format(Strings.Drives_RemoveQuestion, entry.Drive)))
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (!await TakeAwayAsync(entry))
            {
                return;
            }

            if (!_drives.Update(list => list with { Mappings = list.Mappings.Where(mapping => mapping.Letter != entry.Letter).ToList() }))
            {
                Status = Strings.Drives_NotSaved;
                return;
            }

            if (DrivePaths.ServerOf(entry.Path) is { } server
                && !_drives.List.Mappings.Any(mapping => string.Equals(DrivePaths.ServerOf(mapping.Path), server, StringComparison.OrdinalIgnoreCase)))
            {
                _drives.Accounts.Forget(server);
            }

            _selected = _new; // the list's change took its row away already
            OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(IsNewChosen));
            ReloadLetters();
            LoadFields();
            Status = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The right button: the chosen entry's drive made or removed, as the list has it.</summary>
    public async Task ConnectOrDisconnectAsync()
    {
        if (!CanConnect || Entry is not { } entry)
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (_drives.IsConnected(entry))
            {
                if (await TakeAwayAsync(entry))
                {
                    Status = string.Empty;
                }
            }
            else
            {
                await MakeAsync(entry);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The accounts window closed: what it forgot is not said to be remembered any more.</summary>
    public void LookForRemembered()
    {
        var remembered = IsNetwork && _drives.RememberedPassword(Path, User) is not null;
        if (remembered != _isRemembered)
        {
            _isRemembered = remembered;
            Remember = remembered; // an account already remembered stays so unless the box is unticked
        }

        OnPropertyChanged(nameof(ShowsRemembered));
        OnPropertyChanged(nameof(RememberedHint));
    }

    private DriveMapping? Described()
    {
        if (Letter is not { } letter || (IsNetwork && HasUser && !IsKept(User, DriveMapping.MaxUser)) || !IsKept(Label, DriveMapping.MaxLabel))
        {
            return null;
        }

        return DriveMapping.Make(letter, Path, Label, User, Entry?.ConnectAtStart ?? true);
    }

    /// <summary>The text would be kept as it was typed: not cut, and nothing in it that would not be shown.</summary>
    private static bool IsKept(string text, int max) => text.Trim().Length <= max && Core.SpecialIcons.CommandTileSettings.IsShowable(text.Trim());

    /// <summary>新增 and 儲存 store and nothing more (the owner's word, review 76); only a changed target's old drive is taken away. 連線 makes the drive.</summary>
    private async Task StoreAsync(DriveMapping? old)
    {
        if (Described() is not { } mapping)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var another = old is not null
                && (old.Letter != mapping.Letter || !DrivePaths.Same(old.Path, mapping.Path) || !string.Equals(old.User, mapping.User, StringComparison.OrdinalIgnoreCase));
            if (another && !await TakeAwayAsync(old!))
            {
                return; // its files are open and the user kept it: the entry stays as it was
            }

            var written = _drives.Update(list => list with
            {
                Mappings = old is null
                    ? [.. list.Mappings, mapping]
                    : list.Mappings.Select(entry => entry.Letter == old.Letter ? mapping : entry).ToList(),
            });
            if (!written)
            {
                Status = Strings.Drives_NotSaved;
                return;
            }

            _selected = RowOf(mapping.Letter) ?? _new;
            OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(IsNewChosen));
            _letter = null; // the entry's own again: the list's change had offered another free one
            ReloadLetters();
            await _drives.SavedAsync(mapping);
            if (StorePassword(mapping))
            {
                Say(old is null ? Strings.Drives_Added : Strings.Drives_Saved);
            }
            else
            {
                Status = Strings.Drives_PasswordNotKept;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// The password part of a save (review 76): an unticked box forgets, a ticked one keeps what was typed, untried. False
    /// when it could not be kept. What was typed without the tick stays in the box for 連線.
    /// </summary>
    private bool StorePassword(DriveMapping mapping)
    {
        if (mapping.User.Length == 0 || DrivePaths.ServerOf(mapping.Path) is not { } server)
        {
            return true;
        }

        if (!Remember)
        {
            _drives.Accounts.Forget(server);
        }
        else if (Password.Length > 0)
        {
            if (!_drives.Remember(mapping, Password))
            {
                return false;
            }

            ClearPassword();
        }

        LookForRemembered();
        return true;
    }

    /// <summary>連線: makes the entry's drive, and keeps what was typed when the box says so and the server did not refuse it.</summary>
    private async Task MakeAsync(DriveMapping mapping)
    {
        Status = string.Empty;
        var typed = mapping.Kind == DriveKind.Network && mapping.User.Length > 0 ? Password : string.Empty;
        var remember = Remember;
        var result = await _drives.ConnectAsync(mapping, typed.Length > 0 ? typed : null, byUser: true);
        Status = result.Words;
        if (remember && typed.Length > 0 && result.Failure != DriveFailure.WrongAccount && !_drives.Remember(mapping, typed))
        {
            Status = Strings.Drives_PasswordNotKept;
        }

        if (result.Ok)
        {
            ClearPassword();
        }

        LookForRemembered();
        if (result.Failure == DriveFailure.PasswordForgotten)
        {
            Remember = true; // the one entered again is to be remembered too
        }
    }

    /// <summary>Removes the entry's drive, asking before it is forced; true when the letter is free of it.</summary>
    private async Task<bool> TakeAwayAsync(DriveMapping entry)
    {
        var result = await _drives.DisconnectAsync(entry);
        if (result.Failure == DriveFailure.FilesOpen && _confirm(Strings.Special_Drives_Name, string.Format(Strings.Drives_ForceQuestion, entry.Drive)))
        {
            result = await _drives.DisconnectAsync(entry, force: true);
        }

        if (result.Ok || result.Failure == DriveFailure.LetterTaken)
        {
            return true; // something else's drive on the letter is not this entry's to remove
        }

        Status = result.Words;
        return false;
    }

    private void SetBox(Func<DriveList, DriveList> change)
    {
        Status = _drives.Update(change) ? string.Empty : Strings.Drives_NotSaved;
        OnPropertyChanged(nameof(CreateAtStart));
        OnPropertyChanged(nameof(NotifyFailures));
        OnPropertyChanged(nameof(HideOthers));
    }

    private void OnAdministratorsChanged(object? sender, EventArgs e)
    {
        Reload();
        OnPropertyChanged(nameof(Elevated));
        OnPropertyChanged(nameof(CanChangeElevated));
        OnPropertyChanged(nameof(ElevatedNote));
        OnPropertyChanged(nameof(CanUpdateElevated));
        OnPropertyChanged(nameof(HasElevatedNote));
    }

    private void OnDrivesChanged(object? sender, EventArgs e)
    {
        Reload();
        RefreshButtons();
    }

    /// <summary>The list as it is now: the rows there keep their place (and the keyboard); what is typed in the fields stays.</summary>
    private void Reload()
    {
        var list = _drives.List;
        var others = list.HideOthers
            ? []
            : _drives.Looks.Where(pair => pair.Value.Owner is DriveOwner.Subst or DriveOwner.Network && list.Find(pair.Key) is null).OrderBy(pair => pair.Key).ToList();
        var wanted = list.Mappings.Select(mapping => (mapping.Letter, IsOther: false)).Concat(others.Select(pair => (Letter: pair.Key, IsOther: true))).ToList();
        if (Rows.Count == 0 || !Rows.Where(row => !row.IsNew).Select(row => (row.Letter, row.IsOther)).SequenceEqual(wanted))
        {
            var chosen = _selected.Letter;
            _reloading = true;
            Rows.Clear();
            foreach (var (letter, isOther) in wanted)
            {
                Rows.Add(new DriveRow(letter, isOther));
            }

            Rows.Add(_new); // always last, whatever the boxes hide
            _reloading = false;
            _selected = RowOf(chosen) ?? _new;
            OnPropertyChanged(nameof(IsNewChosen));
        }

        foreach (var row in Rows.Where(row => !row.IsNew))
        {
            if (row.IsOther)
            {
                var look = _drives.Looks[row.Letter];
                row.Show(string.Empty, look.Target, look.Owner == DriveOwner.Network, new DriveStanding(Strings.Drives_OtherSoftware, false, false));
            }
            else if (list.Find(row.Letter) is { } mapping)
            {
                row.Show(mapping.Label, mapping.Path, mapping.Kind == DriveKind.Network, _drives.Standing(mapping), _drives.ForAdministrators?.Words(mapping) ?? string.Empty);
            }
        }

        OnPropertyChanged(nameof(Selected));
        ReloadLetters();
    }

    private void ReloadLetters()
    {
        char? own = _selected.IsNew ? null : _selected.Letter;
        var letters = Enumerable.Range('A', 26).Select(code => (char)code).Reverse()
            .Where(letter => letter == own || (_drives.Looks.GetValueOrDefault(letter).Owner == DriveOwner.None && _drives.List.Find(letter) is null))
            .ToList();
        if (!letters.SequenceEqual(_letters))
        {
            _reloading = true;
            Letters = letters;
            _reloading = false;
        }

        if (_letter is not { } chosen || !letters.Contains(chosen))
        {
            _letter = own ?? (letters.Count > 0 ? letters[0] : null);
        }

        OnPropertyChanged(nameof(Letter)); // the box forgot its choice when its list was replaced
    }

    private void LoadFields()
    {
        var entry = Entry;
        ClearPassword();
        _isRemembered = false;
        Remember = false;
        Letter = entry?.Letter ?? (Letters.Count > 0 ? Letters[0] : null);
        Label = entry?.Label ?? string.Empty;
        User = entry?.User ?? string.Empty;
        Path = entry?.Path ?? string.Empty;
        RefreshButtons();
    }

    private void ClearPassword()
    {
        Password = string.Empty;
        PasswordCleared?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshButtons()
    {
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(ConnectText));
    }
}
