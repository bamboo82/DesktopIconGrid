using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;

namespace DesktopIconGrid.Core.Remote;

/// <summary>One button of a pad.</summary>
/// <param name="Cell">Its place, counted along the rows from 0; in a strip its order.</param>
/// <param name="Symbol">The text or symbol over the label, as an icon's (<see cref="TextIcon"/>).</param>
/// <param name="Colour"><c>#RRGGBB</c>, or <see langword="null"/> for the page's own.</param>
public sealed record PadButton(Guid Id, int Cell, string Label, PadAction Action, TextIcon? Symbol = null, string? Colour = null)
{
    /// <summary>
    /// The button this one was copied from in the editor; not saved. A copy of a button that arrived and was not approved is
    /// no more approved than that one, also after an edit (<see cref="RemotePads.ApproveSaved"/>).
    /// </summary>
    public Guid? CopyOf { get; init; }

    /// <summary>As it was read, with what this version does not know.</summary>
    internal JsonObject? Raw { get; init; }
}

/// <summary>One 按鈕板: a grid of buttons, and under it at most one row of small ones.</summary>
/// <param name="Programs">When one of these is in front, the phone changes to this pad; none: it follows nothing.</param>
/// <param name="Title">Follows only while the window's title has this too (<see cref="PadRules.TitleHas"/>).</param>
public sealed record RemotePad(
    Guid Id, string Name, int Columns, IReadOnlyList<PadButton> Buttons,
    IReadOnlyList<string>? Programs = null, string? Title = null, string? StripName = null, IReadOnlyList<PadButton>? Strip = null)
{
    internal JsonObject? Raw { get; init; }

    /// <summary>Entries of the two lists that are no button this version can place; written back behind the others.</summary>
    internal IReadOnlyList<JsonNode?> OtherButtons { get; init; } = [];

    internal IReadOnlyList<JsonNode?> OtherStrip { get; init; } = [];

    /// <summary>
    /// What the pad follows was not understood: it follows nothing, and its <c>programs</c> and <c>title</c> stay as they were until
    /// the editor gives it others.
    /// </summary>
    internal bool KeepsItsRule { get; init; }

    public IEnumerable<PadButton> AllButtons => Buttons.Concat(Strip ?? []);

    /// <summary>A copy for the editor's 複製: new ids, and each button knows the one it came from.</summary>
    public RemotePad Duplicate(string name)
    {
        static PadButton Copy(PadButton button) => button with { Id = Guid.NewGuid(), CopyOf = button.CopyOf ?? button.Id };
        return this with { Id = Guid.NewGuid(), Name = name, Buttons = [.. Buttons.Select(Copy)], Strip = Strip is null ? null : [.. Strip.Select(Copy)] };
    }
}

/// <summary>
/// The pads (0.21.0 plan 55), kept in the layout's own section <c>pads</c>, so they travel with the bar. Read leniently: one odd
/// value costs a button at most and never the bar, and what this version does not know, or has no room for, is written back as it was.
/// </summary>
public static class RemotePads
{
    public const int MaxPads = 20;
    public const int MaxColumns = 6;
    public const int MaxRows = 8;
    public const int MaxStrip = 10;
    public const int MaxNameLength = 40;
    public const int MaxLabelLength = 24;

    // ---- the section of the layout ----

    public static IReadOnlyList<RemotePad> Read(JsonElement? section)
    {
        return [.. ReadAll(section).Select(entry => entry.Pad).OfType<RemotePad>()];
    }

    /// <summary>
    /// Every entry with the pad it is, or none: it is something else, there is no room for it, or its id is used by an earlier one. A
    /// button's id counts across all pads (review 82 D1): the later of two is no button.
    /// </summary>
    private static List<(JsonNode? Node, RemotePad? Pad)> ReadAll(JsonElement? section)
    {
        var all = new List<(JsonNode?, RemotePad?)>();
        var pads = new HashSet<Guid>();
        var buttons = new HashSet<Guid>();
        foreach (var node in Nodes(section))
        {
            all.Add((node, pads.Count < MaxPads ? ReadPad(node, pads, buttons) : null));
        }

        return all;
    }

    /// <summary>The section with these pads, and what <paramref name="before"/> held that this version could not read behind them.</summary>
    public static JsonElement? Write(IReadOnlyList<RemotePad> pads, JsonElement? before)
    {
        ArgumentNullException.ThrowIfNull(pads);
        var array = new JsonArray([.. pads.Take(MaxPads).Select(WritePad)]);
        foreach (var (node, pad) in ReadAll(before))
        {
            if (pad is null)
            {
                array.Add(node?.DeepClone());
            }
        }

        // A section that is no list is a newer version's: it is not written over with nothing.
        return array.Count == 0 ? (before is { ValueKind: not JsonValueKind.Array } ? before : null) : JsonSerializer.SerializeToElement(array);
    }

    private static List<JsonNode?> Nodes(JsonElement? section)
    {
        if (section is not { ValueKind: JsonValueKind.Array } array)
        {
            return [];
        }

        return PadJson.NodeOf(array) is JsonArray nodes ? [.. nodes] : [];
    }

    private static RemotePad? ReadPad(JsonNode? node, HashSet<Guid> pads, HashSet<Guid> seen)
    {
        if (node is not JsonObject pad || !Guid.TryParse(PadJson.Text(pad, "id"), out var id) || id == Guid.Empty || !pads.Add(id))
        {
            return null;
        }

        var columns = Math.Clamp(PadJson.Number(pad, "columns") ?? 3, 1, MaxColumns);
        var programs = pad["programs"] is null ? [] : PadJson.Texts(pad, "programs");
        var title = PadJson.Text(pad, "title");

        // A rule that is not understood whole must not make the pad follow more than it says (review 82 D4).
        var isRule = programs is not null && PadRules.ArePrograms(programs) && (pad["title"] is null || (title is not null && PadRules.IsTitle(title)));
        var buttons = ReadButtons(pad["buttons"], columns * MaxRows, seen, out var others);
        var strip = ReadButtons(pad["strip"], MaxStrip, seen, out var otherStrip);
        return new RemotePad(
            id, Shown(PadJson.Text(pad, "name"), MaxNameLength), columns, buttons, isRule && programs!.Count > 0 ? programs : null, isRule ? title : null,
            Shown(PadJson.Text(pad, "stripName"), MaxLabelLength) is { Length: > 0 } name ? name : null, strip.Count == 0 ? null : strip)
        { Raw = pad, OtherButtons = others, OtherStrip = otherStrip, KeepsItsRule = !isRule };
    }

    private static List<PadButton> ReadButtons(JsonNode? node, int cells, HashSet<Guid> seen, out List<JsonNode?> others)
    {
        var buttons = new List<PadButton>();
        others = [];
        foreach (var entry in node as JsonArray ?? [])
        {
            if (entry is JsonObject button && Guid.TryParse(PadJson.Text(button, "id"), out var id) && id != Guid.Empty
                && PadJson.Number(button, "cell") is { } cell && cell >= 0 && cell < cells && buttons.All(b => b.Cell != cell) && seen.Add(id))
            {
                var colour = PadJson.Text(button, "colour");
                buttons.Add(new PadButton(id, cell, Shown(PadJson.Text(button, "label"), MaxLabelLength), PadRules.Read(button["action"]), PadJson.Symbol(button["symbol"]), LauncherSettings.IsValidColor(colour) ? colour!.ToUpperInvariant() : null) { Raw = button });
            }
            else
            {
                others.Add(entry);
            }
        }

        return buttons;
    }

    private static JsonNode WritePad(RemotePad pad)
    {
        var node = pad.Raw?.DeepClone().AsObject() ?? new JsonObject();
        node["id"] = pad.Id.ToString("D");
        node["name"] = Shown(pad.Name, MaxNameLength);
        node["columns"] = Math.Clamp(pad.Columns, 1, MaxColumns);
        if (!pad.KeepsItsRule || pad.Programs is not null || pad.Title is not null)
        {
            PadJson.Put(node, "programs", pad.Programs is { Count: > 0 } programs ? PadJson.Array(programs) : null);
            PadJson.Put(node, "title", pad.Title);
        }

        PadJson.Put(node, "stripName", pad.StripName);
        PadJson.Put(node, "strip", WriteButtons(pad.Strip ?? [], pad.OtherStrip));
        node["buttons"] = WriteButtons(pad.Buttons, pad.OtherButtons) ?? [];
        return node;
    }

    private static JsonArray? WriteButtons(IReadOnlyList<PadButton> buttons, IReadOnlyList<JsonNode?> others)
    {
        var array = new JsonArray();
        foreach (var button in buttons)
        {
            var node = button.Raw?.DeepClone().AsObject() ?? new JsonObject();
            node["id"] = button.Id.ToString("D");
            node["cell"] = button.Cell;
            node["label"] = Shown(button.Label, MaxLabelLength);
            if (PadRules.Write(button.Action) is { } action)
            {
                node["action"] = action;
            }

            PadJson.Put(node, "symbol", button.Symbol?.Normalized() is { } symbol ? JsonSerializer.SerializeToNode(symbol, PadJson.Options) : null);
            PadJson.Put(node, "colour", button.Colour);
            array.Add(node);
        }

        foreach (var entry in others)
        {
            array.Add(entry?.DeepClone());
        }

        return array.Count == 0 ? null : array;
    }

    /// <summary>A name or a label on one line, without what is not seen, cut to its length.</summary>
    private static string Shown(string? text, int max)
    {
        var kept = string.Concat((text ?? string.Empty).EnumerateRunes().Where(rune => ShowableText.Is(rune.ToString()) && rune != System.Text.Rune.ReplacementChar)).Trim();
        return kept.Length <= max ? kept : kept[..(char.IsHighSurrogate(kept[max - 1]) ? max - 1 : max)].TrimEnd(); // the same at the next read
    }

    // ---- which pad, and whether a button may act ----

    /// <summary>The pad for the window in front: the first that names its program, one that asks for the title too before one that does not.</summary>
    public static RemotePad? For(IReadOnlyList<RemotePad> pads, string? program, string? title)
    {
        ArgumentNullException.ThrowIfNull(pads);
        var key = PadRules.ProgramKey(program ?? string.Empty);
        var following = pads.Where(pad => pad.Programs?.Any(name => PadRules.ProgramKey(name) == key) == true && (pad.Title is null || PadRules.TitleHas(title, pad.Title))).ToList();
        return following.FirstOrDefault(pad => pad.Title is not null) ?? following.FirstOrDefault();
    }

    /// <summary>
    /// The one question before a button does anything: whether it can run, is approved on this PC where it must be, and the phone has
    /// the ticks for all of it.
    /// </summary>
    public static PadAnswer MayAct(PadButton button, CommandTrust trust, PhoneTicks ticks)
    {
        ArgumentNullException.ThrowIfNull(button);
        ArgumentNullException.ThrowIfNull(trust);
        if (PadRules.Needs(button.Action) is not { } needs)
        {
            return new PadAnswer(PadAnswerKind.CannotRun);
        }

        if (IsPaused(button.Action, trust))
        {
            return new PadAnswer(PadAnswerKind.Paused);
        }

        var verdict = PhoneMessages.Check(PhoneMessage.PadButton, ticks, needs);
        return verdict.Allowed ? new PadAnswer(PadAnswerKind.Yes) : new PadAnswer(PadAnswerKind.NotTicked, verdict.Missing);
    }

    /// <summary>One that must be approved on this PC and is not; one that cannot run counts as paused too.</summary>
    internal static bool IsPaused(PadAction action, CommandTrust trust) =>
        PadRules.HashOf(action) is not { } hash || (PadRules.NeedsApproval(action) && !trust.IsApproved(hash));

    /// <summary>
    /// After the editor's 確定, with all pads before and after: records what was made here, or changed here from something recorded here,
    /// as approved, buttons that need no approval too. A button that arrived is not recorded, and stays so when it is edited or
    /// copied here: what else is in it was not typed here, so with a key, a text or 切到程式 in it, it goes to the approval window
    /// (review 82 D2). Records of buttons that are no more are dropped.
    /// </summary>
    public static PadsApproved ApproveSaved(IReadOnlyList<RemotePad> before, IReadOnlyList<RemotePad> after, CommandTrust trust)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(trust);
        var old = before.SelectMany(pad => pad.AllButtons).ToLookup(button => button.Id);
        bool IsRecorded(PadAction action) => PadRules.HashOf(action) is { } hash && trust.IsApproved(hash);
        var arrived = old.SelectMany(same => same).Where(button => IsPaused(button.Action, trust)).Select(button => PadRules.HashOf(button.Action)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var made = new HashSet<string>(StringComparer.Ordinal);
        var kept = new HashSet<string>(StringComparer.Ordinal);
        foreach (var button in after.SelectMany(pad => pad.AllButtons))
        {
            if (PadRules.HashOf(button.Action) is not { } hash)
            {
                continue;
            }

            kept.Add(hash);
            var from = old[button.CopyOf ?? button.Id].ToList();
            var isMadeHere = from switch
            {
                [] => button.CopyOf is null, // a copy of nothing that was there is no one's
                [var one] => IsRecorded(one.Action),
                _ => false, // an id that is there more than once says nothing of where a button is from
            };
            if (isMadeHere && !trust.IsApproved(hash) && !arrived.Contains(hash))
            {
                made.Add(hash);
            }
        }

        return new PadsApproved(made.Count, trust.ApprovePadButtons(made, kept));
    }

    /// <summary>After the approval window, which showed every step: approves the button on this PC. False when that holds only until the program ends, or it cannot run.</summary>
    public static bool Approve(PadButton button, CommandTrust trust)
    {
        ArgumentNullException.ThrowIfNull(button);
        ArgumentNullException.ThrowIfNull(trust);
        return PadRules.HashOf(button.Action) is { } hash && trust.ApprovePadButtons([hash]);
    }
}

public enum PadAnswerKind
{
    Yes,

    /// <summary>Not whole, or a newer version's.</summary>
    CannotRun,

    /// <summary>It arrived and is not approved on this PC.</summary>
    Paused,

    /// <summary>The phone lacks <see cref="PadAnswer.Missing"/>.</summary>
    NotTicked,
}

public readonly record struct PadAnswer(PadAnswerKind Kind, PhoneTicks Missing = PhoneTicks.None);

/// <summary>What <see cref="RemotePads.ApproveSaved"/> did: how many it approved, and whether that is kept past this run.</summary>
public readonly record struct PadsApproved(int Approved, bool IsKept);

/// <summary>Reading JSON that may hold anything: a wrong kind of value reads as absent.</summary>
internal static class PadJson
{
    public static readonly JsonSerializerOptions Options = Storage.LayoutStorage.JsonOptions;

    /// <summary>
    /// An element as a node; none when its text is not whole. Of a member named twice, which a node cannot hold, the last counts, as
    /// when a layout is read.
    /// </summary>
    public static JsonNode? NodeOf(JsonElement element) => PadSectionConverter.Whole(element) is { } whole ? Node(whole) : null;

    private static JsonNode? Node(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var node = new JsonObject();
                foreach (var member in element.EnumerateObject())
                {
                    node[member.Name] = Node(member.Value);
                }

                return node;
            case JsonValueKind.Array:
                return new JsonArray([.. element.EnumerateArray().Select(Node)]);
            case JsonValueKind.Null or JsonValueKind.Undefined:
                return null;
            default:
                return JsonValue.Create(element);
        }
    }

    public static string? Text(JsonObject node, string member) => node[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static int? Number(JsonObject node, string member) => node[member] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    /// <summary>The texts of a list; none when one of them is something else.</summary>
    public static List<string>? Texts(JsonObject node, string member)
    {
        if (node[member] is not JsonArray array)
        {
            return null;
        }

        var texts = array.Select(entry => entry is JsonValue value && value.TryGetValue<string>(out var text) ? text : null).ToList();
        return texts.Contains(null) ? null : texts.OfType<string>().ToList();
    }

    public static JsonArray Array(IEnumerable<string> texts) => new([.. texts.Select(text => (JsonNode?)JsonValue.Create(text))]);

    public static void Put(JsonObject node, string member, JsonNode? value)
    {
        if (value is null)
        {
            node.Remove(member);
        }
        else
        {
            node[member] = value;
        }
    }

    public static TextIcon? Symbol(JsonNode? node)
    {
        try
        {
            return node is JsonObject ? node.Deserialize<TextIcon>(Options)?.Normalized() : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
}
