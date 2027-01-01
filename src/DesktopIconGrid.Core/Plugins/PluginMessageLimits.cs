using System.Text.RegularExpressions;
using DesktopIconGrid.Core.SpecialIcons;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>What a host's message may hold.</summary>
internal static partial class PluginMessageLimits
{
    public const int MaxMenuLines = 10;
    public const int MaxMenuText = 60;
    public const int MaxFields = 40;
    public const int MaxFieldName = 32;
    public const int MaxLabel = 60;
    public const int MaxHint = 200;
    public const int MaxChoices = 50;
    public const int MaxValue = 1000;
    public const int MaxNoticeTitle = 60;
    public const int MaxNotice = 200;
    public const int MaxLog = 2000;
    public const int MaxLeftOut = 1_000_000;

    /// <summary>Why it is refused, or <see langword="null"/>.</summary>
    public static string? Refusal(HostMessage message, PluginManifest manifest, IReadOnlyDictionary<Guid, string> tiles) => message switch
    {
        HostReady ready => ready.Api is >= 1 and <= PluginManifest.CurrentApi ? null : "ready: api",
        HostPong or HostDebugged or HostFailed => null,
        HostLog log => log.LeftOut is >= 0 and <= MaxLeftOut ? null : "log: leftOut",
        HostFace face => !tiles.ContainsKey(face.Tile) ? "face: no tile of this plugin" : OfFace(face.Face),
        HostMenu menu => !tiles.ContainsKey(menu.Tile) ? "menu: no tile of this plugin" : OfMenu(menu.Lines),
        HostForm form => !manifest.Tiles.Any(tile => tile.Kind == form.Kind) ? "form: no kind of this plugin" : OfForm(form.Fields),
        HostNotice notice => !manifest.Uses.Contains(PluginUse.Notices) ? "notice: not in uses"
            : IsLine(notice.Title, MaxNoticeTitle) && IsText(notice.Text, MaxNotice, 4) ? null : "notice: text",
        HostReadBar => manifest.Uses.Contains(PluginUse.BarRead) ? null : "read-bar: not in uses",
        HostLaunch => manifest.Uses.Contains(PluginUse.BarLaunch) ? null : "launch: not in uses",
        HostOpen open => PluginOpenTarget.Of(open.Target) is null ? "open: neither a page nor a full path" : null,
        HostReadSecret secret => !tiles.ContainsKey(secret.Tile) ? "read-secret: no tile of this plugin" : IsName(secret.Name) ? null : "read-secret: name",
        _ => "unknown",
    };

    private static bool IsName(string name) => name.Length <= MaxFieldName && NameForm().IsMatch(name);

    /// <summary>A log line as the log can show it: cut, line by line, and with a mark where a character would hide or mislead.</summary>
    public static string LogText(string text)
    {
        var cut = text.Length <= MaxLog ? text : text[..(char.IsHighSurrogate(text[MaxLog - 1]) ? MaxLog - 1 : MaxLog)] + "…";
        return string.Join('\n', cut.ReplaceLineEndings("\n").Replace("\t", "    ").Split('\n').Select(line => ShowableText.Mend(line, "\uFFFD")));
    }

    private static string? OfFace(PluginFace face)
    {
        var pixels = face.Pixels.Length;
        return face.Text is not null && !IsText(face.Text, PluginFace.MaxText, 2) ? "face: text"
            : face.Caption is not null && !IsLine(face.Caption, PluginFace.MaxCaption) ? "face: caption"
            : face.Glyph is not null && !IsGlyph(face.Glyph) ? "face: glyph"
            : face.ToolTip is not null && !IsText(face.ToolTip, PluginFace.MaxToolTip, PluginFace.MaxToolTipLines) ? "face: toolTip"
            : face.Gauge is { } gauge && !(gauge is >= 0 and <= 1) ? "face: gauge"
            : !Enum.IsDefined(face.Tone) ? "face: tone"
            : face.Width == 0 && face.Height == 0 ? pixels == 0 ? null : "face: pixels without a size"
            : face.Width is < 1 or > PluginFace.MaxSide || face.Height is < 1 or > PluginFace.MaxSide ? "face: size"
            : pixels != face.Width * face.Height * 4 ? "face: pixels"
            : null;
    }

    private static string? OfMenu(IReadOnlyList<PluginMenuLine> lines) =>
        lines.Count > MaxMenuLines ? "menu: too many lines"
        : lines.Any(line => line is null || !PluginManifest.IsKind(line.Id) || !IsLine(line.Text, MaxMenuText)) ? "menu: line"
        : lines.DistinctBy(line => line.Id).Count() != lines.Count ? "menu: two lines with one id"
        : null;

    private static string? OfForm(IReadOnlyList<PluginField> fields)
    {
        if (fields.Count > MaxFields)
        {
            return "form: too many fields";
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // as the layout's settings take them
        foreach (var field in fields)
        {
            if (field is null || !IsName(field.Name) || !names.Add(field.Name))
            {
                return "form: name";
            }

            if (!IsLine(field.Label, MaxLabel) || (field.Hint is not null && !IsText(field.Hint, MaxHint, 3)))
            {
                return $"form: {field.Name}: text";
            }

            var choices = field.Choices ?? [];
            if ((field.Type == PluginFieldType.Choice) != (choices.Count > 0) || choices.Count > MaxChoices
                || choices.Any(choice => choice is null || !IsValue(choice.Value) || !IsLine(choice.Text, MaxLabel))
                || choices.DistinctBy(choice => choice.Value).Count() != choices.Count)
            {
                return $"form: {field.Name}: choices";
            }

            if ((field.Min is not null || field.Max is not null) && (field.Type != PluginFieldType.Number || !double.IsFinite(field.Min ?? 0) || !double.IsFinite(field.Max ?? 0) || field.Min > field.Max))
            {
                return $"form: {field.Name}: range";
            }

            var isDefaultRight = field.Default is not { } value || field.Type switch
            {
                PluginFieldType.Text => IsValue(value),
                PluginFieldType.Number => double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
                    && double.IsFinite(number) && !(number < field.Min) && !(number > field.Max),
                PluginFieldType.Choice => choices.Any(choice => choice.Value == value),
                PluginFieldType.Tick => value is "true" or "false",
                PluginFieldType.Color => ColorForm().IsMatch(value),
                _ => false, // a secret has none
            };
            if (!isDefaultRight)
            {
                return $"form: {field.Name}: default";
            }
        }

        return null;
    }

    private static bool IsValue(string text) => text.Length <= MaxValue && ShowableText.Is(text);

    /// <summary>One line that can be read as it is.</summary>
    private static bool IsLine(string text, int most) => text.Length <= most && !string.IsNullOrWhiteSpace(text) && ShowableText.Is(text);

    /// <summary>A few lines, parted by a line feed; may be empty.</summary>
    private static bool IsText(string text, int most, int lines) => text.Length <= most && text.Split('\n') is var parts && parts.Length <= lines && parts.All(ShowableText.Is);

    /// <summary>One character as a person counts, an emoji of several included (its joiner is no showable text by itself).</summary>
    private static bool IsGlyph(string text) =>
        text.Length is > 0 and <= PluginFace.MaxGlyph
        && System.Globalization.StringInfo.GetNextTextElementLength(text) == text.Length
        && !char.IsWhiteSpace(text[0]) && text.Replace("\u200D", string.Empty) is { Length: > 0 } shown && ShowableText.Is(shown);

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_-]*\z")]
    private static partial Regex NameForm();

    [GeneratedRegex(@"\A#[0-9A-Fa-f]{6}\z")]
    private static partial Regex ColorForm();
}
