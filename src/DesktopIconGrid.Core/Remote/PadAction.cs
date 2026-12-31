using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.SpecialIcons;

namespace DesktopIconGrid.Core.Remote;

/// <summary>
/// What a pad's button does (0.21.0 plan 55): one of these and nothing else. There is no command line and no path among them;
/// to start a program it is put on the bar, and the button names the item.
/// </summary>
public abstract record PadAction
{
    /// <summary>The most actions one button does in a row.</summary>
    public const int MaxSteps = 20;

    /// <summary>The longest text a step types.</summary>
    public const int MaxText = 500;

    /// <summary>The longest one step waits, and all of a button's together.</summary>
    public const int MaxWaitMilliseconds = 5000;
    public const int MaxWaitTogether = 10_000;

    /// <summary>The most programs a step or a pad names.</summary>
    public const int MaxPrograms = 10;

    public const int MaxProgramLength = 100;

    /// <summary>連續幾個動作.</summary>
    public sealed record Steps(IReadOnlyList<PadAction> Actions) : PadAction;

    /// <summary>按鍵: the modifiers and the key by their names in <see cref="RemoteKeys"/>, pressed together.</summary>
    public sealed record Keys(IReadOnlyList<string> Names) : PadAction;

    /// <summary>輸入一段文字.</summary>
    public sealed record Type(string Value) : PadAction
    {
        public override string ToString() => $"Type {{ {Value?.Length ?? 0} units }}";
    }

    /// <summary>
    /// 切到程式: brings forward a window of the first of these programs (file names, "chrome.exe") that has one, whose title
    /// has <paramref name="Title"/> when that is given (<see cref="PadRules.TitleHas"/>). It starts nothing.
    /// </summary>
    public sealed record SwitchTo(IReadOnlyList<string> Programs, string? Title = null) : PadAction;

    /// <summary>列上的項目, by its id: what it starts is the bar's to say, and goes through the same path as a click.</summary>
    public sealed record StartItem(Guid Item) : PadAction;

    /// <summary>工作區, by its name.</summary>
    public sealed record OpenWorkspace(string Name) : PadAction;

    /// <summary>媒體動作.</summary>
    public sealed record Media(PadMedia Command) : PadAction;

    /// <summary>等待.</summary>
    public sealed record Wait(int Milliseconds) : PadAction;

    /// <summary>One a newer version wrote, or not one at all: kept as it is, and the button does nothing.</summary>
    public sealed record Unknown : PadAction;
}

public enum PadMedia
{
    PlayPause,
    Next,
    Previous,
    Stop,
    VolumeUp,
    VolumeDown,
    Mute,
}

/// <summary>What the actions mean: whether they can run, which ticks they need, and the hash they are approved by.</summary>
public static partial class PadRules
{
    /// <summary>The action's steps in order: itself, when it is not several.</summary>
    public static IReadOnlyList<PadAction> StepsOf(PadAction action) => action is PadAction.Steps steps ? steps.Actions : [action];

    /// <summary>Whether all of it can run as it is. A button that cannot does nothing, whatever is approved or ticked.</summary>
    public static bool CanRun(PadAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var steps = StepsOf(action);
        return steps.Count is > 0 and <= PadAction.MaxSteps
            && steps.All(IsWhole)
            && steps.OfType<PadAction.Wait>().Sum(wait => (long)wait.Milliseconds) <= PadAction.MaxWaitTogether;
    }

    private static bool IsWhole(PadAction step) => step switch
    {
        // One key with any modifiers before it, or modifiers alone (Win opens Start); none twice.
        PadAction.Keys keys => keys.Names.Count is > 0 and <= 5 && keys.Names.Distinct(StringComparer.Ordinal).Count() == keys.Names.Count
            && keys.Names.Select(RemoteKeys.Find).ToList() is var found && found.All(key => key is not null) && found.SkipLast(1).All(key => key!.IsModifier),
        PadAction.Type type => type.Value.Length is > 0 and <= PadAction.MaxText && ShowableText.Is(type.Value) && IsWholeText(type.Value),
        PadAction.SwitchTo to => ArePrograms(to.Programs) && to.Programs.Count > 0 && (to.Title is null || IsTitle(to.Title)),
        PadAction.StartItem start => start.Item != Guid.Empty,
        PadAction.OpenWorkspace open => Workspaces.Same(open.Name, Workspaces.MultiLaunch) || (Workspaces.Normalize(open.Name) is not null && IsWholeText(open.Name)),
        PadAction.Media media => Enum.IsDefined(media.Command),
        PadAction.Wait wait => wait.Milliseconds is > 0 and <= PadAction.MaxWaitMilliseconds,
        _ => false, // several inside several, and what this version does not know
    };

    private static bool IsWholeText(string text) => !text.EnumerateRunes().Any(rune => rune == Rune.ReplacementChar);

    /// <summary>
    /// A program by its file name: "chrome.exe", no folder. ASCII, and the letters and digits of any script with their marks. Two
    /// names are one program by <see cref="ProgramKey"/> alone, in the hash and for the window in front (reviews 82 D5 and 83).
    /// </summary>
    public static bool IsProgram(string? name) =>
        name is { Length: > 4 and <= PadAction.MaxProgramLength } && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && name == name.Trim() && name.EnumerateRunes().All(IsInProgram) && ShowableText.Is(name) && name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) < 0;

    private static bool IsInProgram(Rune rune) => rune.Value is >= ' ' and <= '~' || Rune.IsLetterOrDigit(rune)
        || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    internal static string ProgramKey(string name) => name.ToUpperInvariant();

    internal static bool ArePrograms(IReadOnlyList<string> names) => names.Count <= PadAction.MaxPrograms && names.All(IsProgram);

    internal static bool IsTitle(string text) => text.Trim().Length > 0 && text.Length <= PadAction.MaxProgramLength && ShowableText.Is(text) && IsWholeText(text);

    /// <summary>
    /// Whether a window's title says it shows the page or document <paramref name="part"/> ends with: "Song - YouTube" has
    /// "- YouTube", and so has what Chrome and Edge make of it in English and Chinese ("… - YouTube - Google Chrome", "… - YouTube and
    /// 3 more pages - Personal - Microsoft Edge"), but not "… - YouTube Music". The title is read here and goes nowhere.
    /// </summary>
    public static bool TitleHas(string? title, string part)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(part);
        for (var at = title?.IndexOf(part, StringComparison.OrdinalIgnoreCase) ?? -1; at >= 0; at = title!.IndexOf(part, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (at + part.Length == title!.Length || AfterTheTitle().IsMatch(title[(at + part.Length)..]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>What a browser puts after the page's own title: how many more tabs, Edge's profile, and its name.</summary>
    [GeneratedRegex(@"^( and \d+ more pages?| 和其他 \d+ 個頁面| 和另外 \d+ 个页面)?( - Google Chrome|( - [^-]{1,60})? - Microsoft\u200B? Edge)$", RegexOptions.CultureInvariant)]
    private static partial Regex AfterTheTitle();

    /// <summary>
    /// The ticks a phone needs for it; <see langword="null"/> when it cannot run. Bringing a window forward needs 滑鼠與鍵盤: it
    /// decides where the owner's own next keys go.
    /// </summary>
    public static PhoneTicks? Needs(PadAction action) => !CanRun(action) ? null : StepsOf(action).Aggregate(PhoneTicks.None, (all, step) => all | step switch
    {
        PadAction.Keys or PadAction.Type or PadAction.SwitchTo => PhoneTicks.Input,
        PadAction.StartItem or PadAction.OpenWorkspace => PhoneTicks.Bar,
        PadAction.Media => PhoneTicks.Media,
        _ => PhoneTicks.None,
    });

    /// <summary>
    /// Whether a button must be approved on this PC before it does anything: it presses keys, types, or brings a window forward,
    /// which decides where the owner's own next keys go. One of items, workspaces, media actions and waits acts as a synced
    /// shortcut does.
    /// </summary>
    public static bool NeedsApproval(PadAction action) => StepsOf(action).Any(step => step is PadAction.Keys or PadAction.Type or PadAction.SwitchTo);

    /// <summary>
    /// What is approved on a PC (<see cref="CommandTrust"/>): every step, in order, as it will be done; <see langword="null"/> for an
    /// action that cannot run. Every button has one, also one that needs no approval: approved, it says that the button was made
    /// here (<see cref="RemotePads.ApproveSaved"/>). The label, the colour and the place are not in it: they do not change what is done.
    /// </summary>
    public static string? HashOf(PadAction action)
    {
        if (!CanRun(action))
        {
            return null;
        }

        // None of the texts can hold a line break (ShowableText), so a line is a step and no text can look like two.
        var lines = StepsOf(action).Select(step => step switch
        {
            PadAction.Keys keys => "keys:" + string.Join('+', keys.Names),
            PadAction.Type type => "text:" + type.Value,
            PadAction.SwitchTo to => $"switch:{string.Join('|', to.Programs.Select(ProgramKey))}|title:{to.Title}",
            PadAction.StartItem start => $"item:{start.Item:D}",
            PadAction.OpenWorkspace open => "workspace:" + open.Name.Trim(),
            PadAction.Media media => $"media:{media.Command}",
            PadAction.Wait wait => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"wait:{wait.Milliseconds}"),
            _ => throw new InvalidOperationException("Such a step cannot run"),
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines.Prepend("pad-button/1")))));
    }

    // ---- as JSON ----

    internal static PadAction Read(JsonNode? node, bool inside = false)
    {
        if (node is not JsonObject action)
        {
            return new PadAction.Unknown();
        }

        // A property this version does not know: a newer one gave the action a meaning that the hash here does not cover (review 82 D6).
        if (action.Any(member => member.Key != "kind" && !(MembersOf(PadJson.Text(action, "kind")) ?? []).Contains(member.Key)))
        {
            return new PadAction.Unknown();
        }

        switch (PadJson.Text(action, "kind"))
        {
            case "steps" when !inside && action["steps"] is JsonArray { Count: <= PadAction.MaxSteps } steps:
                return new PadAction.Steps([.. steps.Select(step => Read(step, inside: true))]);
            case "keys" when PadJson.Texts(action, "keys") is { } keys:
                return new PadAction.Keys(keys);
            case "text" when PadJson.Text(action, "text") is { } text:
                return new PadAction.Type(text);
            case "switchTo" when PadJson.Texts(action, "programs") is { } programs && (action["title"] is null || PadJson.Text(action, "title") is not null):
                return new PadAction.SwitchTo(programs, PadJson.Text(action, "title"));
            case "item" when Guid.TryParse(PadJson.Text(action, "item"), out var item):
                return new PadAction.StartItem(item);
            case "workspace" when PadJson.Text(action, "workspace") is { } workspace:
                return new PadAction.OpenWorkspace(workspace);
            case "media" when Enum.GetValues<PadMedia>().Where(m => NameOf(m) == PadJson.Text(action, "command")).ToList() is [var command]:
                return new PadAction.Media(command);
            case "wait" when PadJson.Number(action, "milliseconds") is { } milliseconds:
                return new PadAction.Wait(milliseconds);
            default:
                return new PadAction.Unknown();
        }
    }

    private static string[]? MembersOf(string? kind) => kind switch
    {
        "steps" => ["steps"],
        "keys" => ["keys"],
        "text" => ["text"],
        "switchTo" => ["programs", "title"],
        "item" => ["item"],
        "workspace" => ["workspace"],
        "media" => ["command"],
        "wait" => ["milliseconds"],
        _ => null,
    };

    /// <summary>The action as JSON; none for <see cref="PadAction.Unknown"/>, whose own JSON the button still has.</summary>
    internal static JsonObject? Write(PadAction action)
    {
        switch (action)
        {
            case PadAction.Steps steps:
                var written = steps.Actions.Select(Write).ToList();
                return written.Contains(null) ? null : new JsonObject { ["kind"] = "steps", ["steps"] = new JsonArray([.. written]) };
            case PadAction.Keys keys:
                return new JsonObject { ["kind"] = "keys", ["keys"] = PadJson.Array(keys.Names) };
            case PadAction.Type type:
                return new JsonObject { ["kind"] = "text", ["text"] = type.Value };
            case PadAction.SwitchTo to:
                var node = new JsonObject { ["kind"] = "switchTo", ["programs"] = PadJson.Array(to.Programs) };
                if (to.Title is not null)
                {
                    node["title"] = to.Title;
                }

                return node;
            case PadAction.StartItem start:
                return new JsonObject { ["kind"] = "item", ["item"] = start.Item.ToString("D") };
            case PadAction.OpenWorkspace open:
                return new JsonObject { ["kind"] = "workspace", ["workspace"] = open.Name };
            case PadAction.Media media:
                return new JsonObject { ["kind"] = "media", ["command"] = NameOf(media.Command) };
            case PadAction.Wait wait:
                return new JsonObject { ["kind"] = "wait", ["milliseconds"] = wait.Milliseconds };
            default:
                return null;
        }
    }

    private static string NameOf(PadMedia command) => JsonNamingPolicy.CamelCase.ConvertName(command.ToString());
}
