namespace DesktopIconGrid.Plugin;

/// <summary>A row of the form in a tile's Properties. The bar draws it, checks what is typed and keeps it.</summary>
/// <param name="Name">The setting's name: a letter, then letters, digits, hyphens and underscores, at most 32. Names that differ only in capitals are one.</param>
/// <param name="Label">At most 60 characters.</param>
public abstract record FormField(string Name, string Label)
{
    /// <summary>A line below the row, at most 200 characters in 3 lines.</summary>
    public string? Hint { get; init; }
}

/// <summary>One line of text.</summary>
/// <param name="Name">The setting's name.</param>
/// <param name="Label">The row's label.</param>
/// <param name="Default">Shown before something was typed. The settings do not have it.</param>
public sealed record TextField(string Name, string Label, string? Default = null) : FormField(Name, Label);

/// <summary>A number.</summary>
/// <param name="Name">The setting's name.</param>
/// <param name="Label">The row's label.</param>
/// <param name="Default">Shown before something was typed. The settings do not have it.</param>
/// <param name="Min">The least, or none.</param>
/// <param name="Max">The most, or none.</param>
public sealed record NumberField(string Name, string Label, double? Default = null, double? Min = null, double? Max = null) : FormField(Name, Label);

/// <summary>One of several.</summary>
/// <param name="Name">The setting's name.</param>
/// <param name="Label">The row's label.</param>
/// <param name="Options">From 1 to 50, each with a value of its own.</param>
/// <param name="Default">The value of one of them, chosen before the user chose. The settings do not have it.</param>
public sealed record ChoiceField(string Name, string Label, IReadOnlyList<ChoiceOption> Options, string? Default = null) : FormField(Name, Label);

/// <summary>One of a <see cref="ChoiceField"/>'s options.</summary>
/// <param name="Value">What the setting then is.</param>
/// <param name="Text">What the user sees.</param>
public sealed record ChoiceOption(string Value, string Text);

/// <summary>A box to tick.</summary>
/// <param name="Name">The setting's name.</param>
/// <param name="Label">The row's label.</param>
/// <param name="Default">Ticked before the user changed it. The settings do not have it.</param>
public sealed record TickField(string Name, string Label, bool Default = false) : FormField(Name, Label);

/// <summary>A colour.</summary>
/// <param name="Name">The setting's name.</param>
/// <param name="Label">The row's label.</param>
/// <param name="Default">As <c>#RRGGBB</c>. The settings do not have it.</param>
public sealed record ColorField(string Name, string Label, string? Default = null) : FormField(Name, Label);

/// <summary>
/// A password or key. It stays on this PC, protected for the Windows user, and is in no setting: <see cref="ITileSite.GetSecretAsync"/>
/// gives it. On each other PC it is typed once.
/// </summary>
/// <param name="Name">The secret's name.</param>
/// <param name="Label">The row's label.</param>
public sealed record SecretField(string Name, string Label) : FormField(Name, Label);
