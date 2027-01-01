using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// Reads and writes <see cref="LauncherItem"/> with a <c>$type</c> discriminator. Known kinds map to
/// their classes; anything else becomes an <see cref="UnknownItem"/> that round-trips verbatim, so a
/// layout written by a newer version is never thrown away. So does an item of a known kind that cannot be read (0.21.0):
/// it costs itself only, not the layout.
/// </summary>
public sealed class LauncherItemConverter : JsonConverter<LauncherItem>
{
    public const string Discriminator = "$type";

    private static readonly Dictionary<string, Type> KnownKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["shortcut"] = typeof(ShortcutItem),
        ["group"] = typeof(GroupItem),
        ["special"] = typeof(SpecialIconItem),
        ["separator"] = typeof(SeparatorItem),
    };

    private static readonly Dictionary<Type, string> KindNames = KnownKinds.ToDictionary(p => p.Value, p => p.Key);

    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(LauncherItem);

    public override LauncherItem? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        var discriminator = Member(root, Discriminator) is { } kind ? VerbatimJson.TextOf(kind) : null;
        if (discriminator is null || !KnownKinds.TryGetValue(discriminator, out var type))
        {
            // No text as its kind, or no object at all: nothing a newer version writes either.
            return Unknown(root, discriminator ?? string.Empty, isUnreadable: discriminator is null);
        }

        try
        {
            // Properties of the kind's class are read normally; everything else lands in ExtensionData and is written
            // back by Write. The discriminator itself is written by Write, so it is not kept as an unknown property.
            var item = (LauncherItem)JsonSerializer.Deserialize(root.GetRawText(), type, options)!;
            if (!root.EnumerateObject().All(property => VerbatimJson.NameOf(property) is { } name
                && ((item is GroupItem && name.Equals("items", StringComparison.OrdinalIgnoreCase)) || VerbatimJson.IsWritable(property.Value))))
            {
                return Unknown(root, discriminator, isUnreadable: true); // read here, but no save would get past it; a group's members see to themselves
            }

            if (item.ExtensionData is { } extra && extra.Remove(Discriminator) && extra.Count == 0)
            {
                item.ExtensionData = null;
            }

            // A null where the class has a list: the copy made at every start would throw.
            if (item is GroupItem group)
            {
                group.Items ??= [];
                group.Items.RemoveAll(child => child is null);
            }
            else if (item is SpecialIconItem special)
            {
                special.Settings ??= [];
            }

            return item;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or FormatException or ArgumentException)
        {
            return Unknown(root, discriminator, isUnreadable: true); // one bad member costs this item, not the bar (0.21.0)
        }
    }

    private static UnknownItem Unknown(JsonElement root, string discriminator, bool isUnreadable)
    {
        var unknown = new UnknownItem { TypeDiscriminator = discriminator, Raw = root.Clone(), IsUnreadable = isUnreadable };
        if (Member(root, "id") is { } id && Guid.TryParse(VerbatimJson.TextOf(id), out var parsedId))
        {
            unknown.Id = parsedId;
        }

        unknown.Name = (Member(root, "name") is { } name ? VerbatimJson.TextOf(name) : null) ?? string.Empty;
        unknown.IconPath = Member(root, "iconPath") is { } iconPath ? VerbatimJson.TextOf(iconPath) : null;
        return unknown;
    }

    /// <summary>The last property of that name, as .NET reads it, which tells no capitals apart but in the discriminator; its own lookup throws beside a name with half a character.</summary>
    private static JsonElement? Member(JsonElement root, string name) => root.ValueKind != JsonValueKind.Object
        ? null
        : root.EnumerateObject().Where(property => string.Equals(VerbatimJson.NameOf(property), name, name == Discriminator ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)).Select(property => (JsonElement?)property.Value).LastOrDefault();

    public override void Write(Utf8JsonWriter writer, LauncherItem value, JsonSerializerOptions options)
    {
        if (value is UnknownItem unknown)
        {
            WriteUnknown(writer, unknown);
            return;
        }

        if (!KindNames.TryGetValue(value.GetType(), out var kindName))
        {
            throw new JsonException($"Cannot serialize {value.GetType().Name}.");
        }

        var properties = JsonSerializer.SerializeToNode(value, value.GetType(), options) as JsonObject ?? new JsonObject();
        var ordered = new JsonObject { [Discriminator] = kindName };
        foreach (var (key, node) in properties.ToList())
        {
            if (key == Discriminator)
            {
                continue;
            }

            ordered[key] = node?.DeepClone();
        }

        if (value is SeparatorItem separator && SeparatorItem.SavedName(separator.Kind, separator.Name) is { } savedName)
        {
            ordered["name"] = savedName; // for 0.6.0, which would name a nameless one "Group" (see SavedName)
        }

        if (value is not GroupItem group || !HoldsUnknown(group))
        {
            ordered.WriteTo(writer, options);
            return;
        }

        // The group's members one by one: as a part of `ordered` an item kept as it was would be decoded (VerbatimJson).
        writer.WriteStartObject();
        foreach (var (key, node) in ordered)
        {
            writer.WritePropertyName(key);
            if (key == "items")
            {
                writer.WriteStartArray();
                group.Items.ForEach(child => Write(writer, child, options));
                writer.WriteEndArray();
            }
            else if (node is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                node.WriteTo(writer, options);
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>At any depth: a group in a group is taken apart only later, and an import writes before that (review 85 L6).</summary>
    private static bool HoldsUnknown(GroupItem group) => group.Items.Exists(child => child is UnknownItem || (child is GroupItem inner && HoldsUnknown(inner)));

    /// <summary>
    /// The item as it was read. Only an id that is none or that two items had, and a name that was changed, are written anew, and an
    /// item without an id gets one; then it is the same item at every start (review 85 L5).
    /// </summary>
    private static void WriteUnknown(Utf8JsonWriter writer, UnknownItem unknown)
    {
        if (unknown.Raw.ValueKind == JsonValueKind.Undefined)
        {
            new JsonObject { [Discriminator] = unknown.TypeDiscriminator, ["id"] = unknown.Id.ToString(), ["name"] = unknown.Name }.WriteTo(writer);
            return;
        }

        string? Changed(string name, JsonElement value) =>
            IsId(name) && (!Guid.TryParse(VerbatimJson.TextOf(value), out var id) || id != unknown.Id) ? unknown.Id.ToString()
            : name.Equals("name", StringComparison.OrdinalIgnoreCase) && (VerbatimJson.TextOf(value) ?? string.Empty) != unknown.Name ? unknown.Name
            : null;

        static bool IsId(string name) => name.Equals("id", StringComparison.OrdinalIgnoreCase);

        List<(string, string)> missing = [];
        if (unknown.Raw.ValueKind == JsonValueKind.Object)
        {
            if (Member(unknown.Raw, "id") is null)
            {
                missing.Add(("id", unknown.Id.ToString()));
            }

            if (unknown.Name.Length > 0 && Member(unknown.Raw, "name") is null)
            {
                missing.Add(("name", unknown.Name));
            }
        }

        writer.WriteRawValue(VerbatimJson.Of(unknown.Raw, Changed, missing));
    }
}
