using System.Globalization;
using System.Text.RegularExpressions;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Infrastructure;
using DesktopIconGrid.Resources;
using DesktopIconGrid.SpecialIcons;

namespace DesktopIconGrid.ViewModels;

/// <summary>
/// Backs the Properties of a plugin's tile (0.21.0 plan 56): its name, its looks, and the form its plugin gave, or without a running plugin
/// the settings' names and texts, to read only. What the user did not touch is not written: the settings of a tile have only what was
/// chosen, as the contract says.
/// </summary>
public sealed class PluginTileViewModel : ObservableObject, Services.ILookedWidget
{
    private readonly IReadOnlyDictionary<string, string> _before;
    private string _name;
    private Func<bool>? _confirmSettings;
    private GaugeStyleChoice _selectedStyle;

    /// <param name="form">The plugin's; <see langword="null"/> while it does not run here.</param>
    /// <param name="kept">The secret fields of which one is kept.</param>
    /// <param name="hasGauge">The tile shows a gauge, or has: then its style can be chosen.</param>
    public PluginTileViewModel(SpecialIconItem item, string kindName, IReadOnlyList<PluginField>? form, IReadOnlyList<string> kept, bool hasGauge)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(kept);
        Title = string.Format(Strings.Monitor_Title, kindName);
        ItemId = item.Id;
        _name = item.Name;
        TextLook = item.TextLook;
        NameLook = item.NameLook;
        HasGauge = hasGauge;
        _selectedStyle = MonitorIconViewModel.StyleChoices.First(choice => choice.Style == PluginTileSession.StyleOf(item));
        _before = new Dictionary<string, string>(item.Settings, StringComparer.OrdinalIgnoreCase);
        RawSettings = string.Join(Environment.NewLine, PluginTile.Sent(item.Settings).OrderBy(setting => setting.Key, StringComparer.Ordinal)
            .Select(setting => $"{ShowableText.Mend(setting.Key, "\uFFFD")} = {ShowableText.Mend(setting.Value, "\uFFFD")}"));
        if (form is not null)
        {
            TakeForm(form, kept);
        }
    }

    /// <summary>Asks for the form while the window is open without one: the plugin may just be starting. True once it is there.</summary>
    public Func<bool>? LookForForm { get; set; }

    /// <summary>The plugin has said its form: rows in place of the settings as they are.</summary>
    public void TakeForm(IReadOnlyList<PluginField> form, IReadOnlyList<string> kept)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(kept);
        HasForm = true;
        Rows = [.. form.Select(field => RowOf(field, _before.GetValueOrDefault(field.Name), kept.Contains(field.Name, StringComparer.OrdinalIgnoreCase)))];
        foreach (var row in Rows)
        {
            row.PropertyChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(Problem));
                OnPropertyChanged(nameof(HasProblem));
                OnPropertyChanged(nameof(CanConfirm));
            };
        }

        OnAllPropertiesChanged();
    }

    /// <summary>Gives the plugin what is kept, with the settings shown; <see langword="null"/> while nothing is held back (review 92).</summary>
    public Func<bool>? ConfirmSettings
    {
        get => _confirmSettings;
        set
        {
            _confirmSettings = value;
            OnPropertyChanged(nameof(IsHeld));
            OnPropertyChanged(nameof(CanConfirm));
        }
    }

    /// <summary>A password is kept that the plugin is not given, as the settings are not those it was typed with.</summary>
    public bool IsHeld => _confirmSettings is not null;

    /// <summary>Only the settings that arrived, as they are shown; what was typed since goes with OK.</summary>
    public bool CanConfirm => IsHeld && !Rows.Any(row => row.IsTouched);

    public void Confirm()
    {
        if (CanConfirm && _confirmSettings!())
        {
            ConfirmSettings = null;
        }
    }

    public string Title { get; }

    public Guid ItemId { get; }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(CanSave));
            }
        }
    }

    public TextLook? TextLook { get; set; }

    public TextLook? NameLook { get; set; }

    public bool HasGauge { get; }

    public IReadOnlyList<GaugeStyleChoice> Styles => MonitorIconViewModel.StyleChoices;

    public GaugeStyleChoice SelectedStyle
    {
        get => _selectedStyle;
        set
        {
            if (value is not null)
            {
                SetProperty(ref _selectedStyle, value);
            }
        }
    }

    public bool HasForm { get; private set; }

    public IReadOnlyList<PluginRow> Rows { get; private set; } = [];

    /// <summary>The settings as they are, a line each, for reading only.</summary>
    public string RawSettings { get; }

    public bool ShowsRaw => !HasForm && RawSettings.Length > 0;

    public string? Note => !HasForm ? Strings.Plugin_OnlyWhileRunning : Rows.Count == 0 ? Strings.Plugin_NoSettings : null;

    public bool HasNote => Note is not null;

    public string? Problem => Rows.All(row => row.Problem is null) && Rows.Any(row => row.IsTouched) && !PluginTile.Fits(PluginTile.Sent(Settings())) ? Strings.Plugin_SettingsTooLong : null;

    public bool HasProblem => Problem is not null;

    public bool CanSave => _name.Trim().Length > 0 && Rows.All(row => row.Problem is null) && Problem is null;

    /// <summary>The secrets typed or to be forgotten (an empty text), with their labels.</summary>
    public IEnumerable<(string Field, string Label, string Value)> Secrets => Rows.OfType<PluginSecretRow>().Where(row => row.NewValue is not null).Select(row => (row.Name, row.Label, row.NewValue!));

    public void Apply(SpecialIconItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Name = _name.Trim();
        item.TextLook = TextLook;
        item.NameLook = NameLook;
        var settings = Settings();
        item.Settings.Clear();
        foreach (var (name, value) in settings)
        {
            item.Settings[name] = value;
        }
    }

    /// <summary>What was there, with what was changed here; a setting the form does not have stays.</summary>
    private Dictionary<string, string> Settings()
    {
        var settings = new Dictionary<string, string>(_before, StringComparer.OrdinalIgnoreCase);
        foreach (var row in Rows.Where(row => row is not PluginSecretRow && row.IsTouched && row.Problem is null))
        {
            settings[row.Name] = row.Value;
        }

        if (HasGauge && (settings.ContainsKey(PluginTile.GaugeStyleSetting) || _selectedStyle.Style != GaugeStyle.Ring))
        {
            settings[PluginTile.GaugeStyleSetting] = _selectedStyle.Style.ToString().ToLowerInvariant();
        }

        return settings;
    }

    private static PluginRow RowOf(PluginField field, string? value, bool isKept) => field.Type switch
    {
        PluginFieldType.Number => new PluginNumberRow(field, value),
        PluginFieldType.Choice => new PluginChoiceRow(field, value),
        PluginFieldType.Tick => new PluginTickRow(field, value),
        PluginFieldType.Color => new PluginColorRow(field, value),
        PluginFieldType.Secret => new PluginSecretRow(field, isKept),
        _ => new PluginTextRow(field, value),
    };
}

/// <summary>One row of a plugin's form.</summary>
public abstract class PluginRow : ObservableObject
{
    private protected PluginRow(PluginField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        Form = field;
    }

    public string Name => Form.Name;

    public string Label => Form.Label;

    public string? Hint => string.IsNullOrWhiteSpace(Form.Hint) ? null : Form.Hint;

    public bool HasHint => Hint is not null;

    /// <summary>As the plugin gave it.</summary>
    private protected PluginField Form { get; }

    /// <summary>The user changed it here; otherwise it is not written.</summary>
    public bool IsTouched { get; private set; }

    /// <summary>As it is saved: always a text.</summary>
    public abstract string Value { get; }

    /// <summary>Why it cannot be saved so, or <see langword="null"/>. One that was not touched is no problem of this window's.</summary>
    public string? Problem => IsTouched ? Check() : null;

    public bool HasProblem => Problem is not null;

    protected virtual string? Check() => null;

    protected void Touch()
    {
        IsTouched = true;
        OnAllPropertiesChanged();
    }
}

/// <summary>A row that is typed.</summary>
public class PluginTextRow(PluginField form, string? value) : PluginRow(form)
{
    public const int MaxLength = 1000;

    private string _text = value ?? form.Default ?? string.Empty;

    public string Text
    {
        get => _text;
        set
        {
            if (_text != (value ?? string.Empty))
            {
                _text = value ?? string.Empty;
                Touch();
            }
        }
    }

    public override string Value => _text;

    protected override string? Check() => _text.Length <= MaxLength && ShowableText.Is(_text) ? null : Strings.Plugin_TextNotShowable;
}

public sealed class PluginNumberRow(PluginField form, string? value) : PluginTextRow(form, Here(value ?? form.Default))
{
    public override string Value => Number?.ToString("R", CultureInfo.InvariantCulture) ?? Text;

    /// <summary>
    /// As Windows writes numbers here, or else with a point. One that could be meant two ways is none: where the comma is for decimals, "1.500" is
    /// a thousand and a half to one reader and one and a half to another (review 91 L5).
    /// </summary>
    private double? Number
    {
        get
        {
            var here = Read(NumberStyles.Float, CultureInfo.CurrentCulture);
            var point = Read(NumberStyles.Float, CultureInfo.InvariantCulture);
            var number = here ?? point;
            return new[] { point, Read(NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture) }.All(other => other is null || other == number) ? number : null;
        }
    }

    private double? Read(NumberStyles styles, CultureInfo culture) => double.TryParse(Text, styles, culture, out var number) && double.IsFinite(number) ? number : null;

    /// <summary>A setting as the user's Windows writes it.</summary>
    private static string? Here(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number.ToString("R", CultureInfo.CurrentCulture) : value;

    protected override string? Check() => Number is not { } number ? Strings.Plugin_NotANumber
        : !(number < Form.Min) && !(number > Form.Max) ? null
        : (Form.Min, Form.Max) switch
        {
            ({ } min, { } max) => string.Format(CultureInfo.CurrentCulture, Strings.Plugin_NumberBetween, min, max),
            ({ } min, _) => string.Format(CultureInfo.CurrentCulture, Strings.Plugin_NumberAtLeast, min),
            _ => string.Format(CultureInfo.CurrentCulture, Strings.Plugin_NumberAtMost, Form.Max),
        };
}

public sealed class PluginChoiceRow : PluginRow
{
    private readonly string _before;
    private PluginChoice? _selected;

    public PluginChoiceRow(PluginField field, string? value)
        : base(field)
    {
        _before = value ?? field.Default ?? string.Empty;
        _selected = Choices.FirstOrDefault(choice => choice.Value == _before); // none for one the form no longer has
    }

    public IReadOnlyList<PluginChoice> Choices => Form.Choices ?? [];

    public PluginChoice? Selected
    {
        get => _selected;
        set
        {
            if (value is not null && value != _selected)
            {
                _selected = value;
                Touch();
            }
        }
    }

    public override string Value => _selected?.Value ?? _before;
}

public sealed class PluginTickRow(PluginField form, string? value) : PluginRow(form)
{
    private bool _isTicked = (value ?? form.Default) == "true";

    public bool IsTicked
    {
        get => _isTicked;
        set
        {
            if (_isTicked != value)
            {
                _isTicked = value;
                Touch();
            }
        }
    }

    public override string Value => _isTicked ? "true" : "false";
}

public sealed partial class PluginColorRow(PluginField form, string? value) : PluginTextRow(form, value)
{
    public override string Value => Text.Trim().ToUpperInvariant();

    public bool IsColor => ColorForm().IsMatch(Text.Trim());

    /// <summary>For the swatch; nothing for what is no colour.</summary>
    public string? Shown => IsColor ? Text.Trim() : null;

    protected override string? Check() => IsColor ? null : Strings.Plugin_ColorForm;

    [GeneratedRegex(@"\A#[0-9A-Fa-f]{6}\z")]
    private static partial Regex ColorForm();
}

/// <summary>
/// A password or key, by plan 52's rules: the box is never filled back, a kept one shows as an empty box with 已記住, and typing takes its
/// place. Nothing of it goes into the settings.
/// </summary>
public sealed class PluginSecretRow(PluginField form, bool isKept) : PluginRow(form)
{
    private bool _isForgotten;

    /// <summary>What was typed, or an empty text to forget it; <see langword="null"/> to leave it as it is.</summary>
    public string? NewValue { get; private set; }

    public bool CanForget => isKept && NewValue is null;

    /// <summary>In the empty box.</summary>
    public string? BoxHint => NewValue is { Length: > 0 } ? null : _isForgotten ? Strings.Plugin_WillBeForgotten : isKept ? Strings.Drives_Remembered : null;

    public override string Value => string.Empty;

    protected override string? Check() => NewValue?.Length > PluginSecrets.MaxLength ? string.Format(CultureInfo.CurrentCulture, Strings.Plugin_SecretTooLong, PluginSecrets.MaxLength) : null;

    public void Type(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        NewValue = text.Length > 0 ? text : _isForgotten ? string.Empty : null;
        Touch();
    }

    public void Forget()
    {
        _isForgotten = true;
        NewValue = string.Empty;
        Touch();
    }
}
