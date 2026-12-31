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
        var pads = new List<RemotePad>();
        foreach (var node in Nodes(section))
        {
            if (pads.Count < MaxPads && ReadPad(node) is { } pad && pads.All(p => p.Id != pad.Id))
            {
                pads.Add(pad);
            }
        }

        return pads;
    }

    /// <summary>The section with these pads, and what <paramref name="before"/> held that this version could not read behind them.</summary>
    public static JsonElement? Write(IReadOnlyList<RemotePad> pads, JsonElement? before)
    {
        ArgumentNullException.ThrowIfNull(pads);
        var read = Read(before).Select(pad => pad.Id).ToHashSet();
        var array = new JsonArray([.. pads.Take(MaxPads).Select(WritePad)]);
        foreach (var node in Nodes(before))
        {
            if (ReadPad(node) is not { } pad || !read.Remove(pad.Id))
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

        return [.. array.EnumerateArray().Select(PadJson.NodeOf)];
    }

    private static RemotePad? ReadPad(JsonNode? node)
    {
        if (node is not JsonObject pad || !Guid.TryParse(PadJson.Text(pad, "id"), out var id) || id == Guid.Empty)
        {
            return null;
        }

        var columns = Math.Clamp(PadJson.Number(pad, "columns") ?? 3, 1, MaxColumns);
        var programs = (PadJson.Texts(pad, "programs") ?? []).Where(PadRules.IsProgram).Take(PadAction.MaxPrograms).ToList();
        var title = PadJson.Text(pad, "title");
        if (title is not null && !PadRules.IsTitle(title))
        {
            (title, programs) = (null, []); // a rule that is not understood must not widen what the pad follows
        }

        var seen = new HashSet<Guid>();
        var buttons = ReadButtons(pad["buttons"], columns * MaxRows, seen, out var others);
        var strip = ReadButtons(pad["strip"], MaxStrip, seen, out var otherStrip);
        return new RemotePad(
            id, Shown(PadJson.Text(pad, "name"), MaxNameLength), columns, buttons, programs.Count == 0 ? null : programs, title,
            Shown(PadJson.Text(pad, "stripName"), MaxLabelLength) is { Length: > 0 } name ? name : null, strip.Count == 0 ? null : strip)
        { Raw = pad, OtherButtons = others, OtherStrip = otherStrip };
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
        PadJson.Put(node, "programs", pad.Programs is { Count: > 0 } programs ? PadJson.Array(programs) : null);
        PadJson.Put(node, "title", pad.Title);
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
        return kept.Length <= max ? kept : kept[..(char.IsHighSurrogate(kept[max - 1]) ? max - 1 : max)];
    }

    // ---- which pad, and whether a button may act ----

    /// <summary>The pad for the window in front: the first that names its program, one that asks for the title too before one that does not.</summary>
    public static RemotePad? For(IReadOnlyList<RemotePad> pads, string? program, string? title)
    {
        ArgumentNullException.ThrowIfNull(pads);
        var following = pads.Where(pad => pad.Programs?.Contains(program ?? string.Empty, StringComparer.OrdinalIgnoreCase) == true && (pad.Title is null || PadRules.TitleHas(title, pad.Title))).ToList();
        return following.FirstOrDefault(pad => pad.Title is not null) ?? following.FirstOrDefault();
    }

    /// <summary>A button with keys or text whose steps are not approved on this PC: it does nothing until they are.</summary>
    public static bool IsPaused(PadButton button, CommandTrust trust)
    {
        ArgumentNullException.ThrowIfNull(button);
        ArgumentNullException.ThrowIfNull(trust);
        return PadRules.HashOf(button.Action) is { } hash && !trust.IsApproved(hash);
    }

    /// <summary>
    /// After the editor's 確定: approves what was made here, or changed here from something approved here. A button that arrived
    /// and is not approved stays paused, also when it was edited or copied: what else is in it was not typed here. It is
    /// approved in the approval window, which shows every step. Gives back how many were approved.
    /// </summary>
    public static int ApproveSaved(IReadOnlyList<RemotePad> before, IReadOnlyList<RemotePad> after, CommandTrust trust)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(trust);
        var old = before.SelectMany(pad => pad.AllButtons).DistinctBy(button => button.Id).ToDictionary(button => button.Id);
        var arrived = old.Values.Where(button => IsPaused(button, trust)).Select(button => PadRules.HashOf(button.Action)!).ToHashSet(StringComparer.Ordinal);
        var typed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var button in after.SelectMany(pad => pad.AllButtons))
        {
            if (PadRules.HashOf(button.Action) is not { } hash || trust.IsApproved(hash) || arrived.Contains(hash))
            {
                continue;
            }

            var from = old.GetValueOrDefault(button.CopyOf ?? button.Id);

            // One that arrived as something this version cannot run was not seen whole either.
            if (from is null || (!IsPaused(from, trust) && PadRules.CanRun(from.Action)))
            {
                typed.Add(hash);
            }
        }

        trust.Approve(typed);
        return typed.Count;
    }
}

/// <summary>Reading JSON that may hold anything: a wrong kind of value reads as absent.</summary>
internal static class PadJson
{
    public static readonly JsonSerializerOptions Options = Storage.LayoutStorage.JsonOptions;

    /// <summary>An element as a node. Of a member named twice, which a node cannot hold, the last counts, as when a layout is read.</summary>
    public static JsonNode? NodeOf(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var node = new JsonObject();
                foreach (var member in element.EnumerateObject())
                {
                    node[member.Name] = NodeOf(member.Value);
                }

                return node;
            case JsonValueKind.Array:
                return new JsonArray([.. element.EnumerateArray().Select(NodeOf)]);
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
