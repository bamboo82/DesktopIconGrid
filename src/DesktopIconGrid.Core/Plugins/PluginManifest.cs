using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>A text in the bar's languages; English is always there and stands in for the others.</summary>
public sealed record PluginText(string En, string? ZhHant = null, string? ZhHans = null)
{
    public string For(CultureInfo? culture) =>
        (AppLanguage.IsTraditionalChinese(culture) ? ZhHant : AppLanguage.IsSimplifiedChinese(culture) ? ZhHans : null) ?? En;
}

/// <summary>What a plugin uses of the bar: what the bar answers it, no limit of what it can do by itself (plan 56).</summary>
public enum PluginUse
{
    BarRead,
    BarLaunch,
    Notices,
}

/// <summary>What the user can do to a tile of a kind besides a click and its menu. What it does not name stays the bar's own (review 91 M4).</summary>
[Flags]
public enum PluginTakes
{
    None = 0,
    Wheel = 1,
    Files = 2,
    Text = 4,
}

/// <param name="Kind">Unique in the plugin; the item's kind is <c>plugin:&lt;id&gt;/&lt;kind&gt;</c> (<see cref="PluginTile"/>).</param>
/// <param name="Acts">Its settings decide what it does, so those that arrive from elsewhere are approved by themselves.</param>
public sealed record PluginTileKind(string Kind, PluginText Name, PluginText? Description, bool Acts, PluginTakes Takes = PluginTakes.None);

/// <summary>
/// <c>plugin.json</c>: what a package says of itself. Read strictly: a member this version does not know, a doubled one or a
/// text that could mislead in the approval window refuses the package. Something new needs a new <c>format</c>; only <c>x</c>, an
/// object, is the author's own and not looked at.
/// </summary>
public sealed partial record PluginManifest(
    string Id, PluginVersion Version, int Api, PluginVersion MinApp, PluginText Name, PluginText? Description, string Author,
    string Assembly, string Type, IReadOnlyList<PluginUse> Uses, IReadOnlyList<PluginTileKind> Tiles)
{
    public const string FileName = "plugin.json";
    public const int Format = 1;

    /// <summary>The plugin interface this bar has; a package for a later one waits for a newer bar.</summary>
    public const int CurrentApi = Plugin.PluginApi.Version;

    public const int MaxBytes = 64 * 1024;
    public const int MaxId = 64;
    public const int MaxName = 40;
    public const int MaxDescription = 200;
    public const int MaxAuthor = 80;
    public const int MaxType = 200;
    public const int MaxTiles = 8;
    public const int MaxKind = 32;

    private static readonly JsonSerializerOptions Once = new() { AllowDuplicateProperties = false };

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8,
    };

    /// <summary>Whether this bar can run it; a plugin that it cannot is listed and told why.</summary>
    public bool RunsOn(PluginVersion app) => Api is >= 1 and <= CurrentApi && MinApp <= app;

    /// <exception cref="PluginException"><see cref="PluginProblem.BadManifest"/>, <see cref="PluginProblem.NeedsNewerBar"/> or <see cref="PluginProblem.TooLarge"/>.</exception>
    public static PluginManifest Parse(ReadOnlySpan<byte> json)
    {
        if (json.Length > MaxBytes)
        {
            throw new PluginException(PluginProblem.TooLarge, FileName);
        }

        if (json.StartsWith("\uFEFF"u8))
        {
            json = json[3..];
        }

        File file;
        try
        {
            if (JsonSerializer.Deserialize<AnyFormat>(json, Once)?.Format is > Format and var later)
            {
                throw new PluginException(PluginProblem.NeedsNewerBar, $"format {later}"); // before the strict look, which would call its news a mistake
            }

            file = JsonSerializer.Deserialize<File>(json, Strict) ?? throw Bad("empty");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw Bad(ex.Message);
        }

        Check(file.Format == Format, "format");
        Check(file.X is null or { ValueKind: JsonValueKind.Object }, "x");
        Check(IsId(file.Id), "id");
        var version = PluginVersion.Parse(file.Version) ?? throw Bad("version");
        var minApp = PluginVersion.Parse(file.MinApp) ?? throw Bad("minApp");
        Check(file.Api >= 1, "api");
        Check(IsText(file.Author, MaxAuthor), "author");
        Check(IsAssembly(file.Assembly), "assembly");
        Check(file.Type.Length <= MaxType && TypeForm().IsMatch(file.Type), "type");
        var uses = new List<PluginUse>();
        foreach (var name in file.Uses ?? [])
        {
            var use = name switch
            {
                "bar-read" => PluginUse.BarRead,
                "bar-launch" => PluginUse.BarLaunch,
                "notices" => PluginUse.Notices,
                _ => throw Bad("uses"),
            };
            Check(!uses.Contains(use), "uses");
            uses.Add(use);
        }

        Check(file.Tiles.Count is >= 1 and <= MaxTiles, "tiles");
        var tiles = new List<PluginTileKind>();
        foreach (var tile in file.Tiles)
        {
            Check(tile is not null && IsKind(tile.Kind) && tiles.TrueForAll(other => other.Kind != tile.Kind), "tiles: kind");
            var acts = tile!.Settings switch
            {
                null or "acts" => true,
                "display" => false,
                _ => throw Bad("tiles: settings"),
            };
            tiles.Add(new PluginTileKind(tile.Kind, Text(tile.Name, MaxName, "tiles: name"), OptionalText(tile.Description, "tiles: description"), acts, TakesOf(tile.Takes)));
        }

        return new PluginManifest(file.Id, version, file.Api, minApp, Text(file.Name, MaxName, "name"), OptionalText(file.Description, "description"), file.Author, file.Assembly, file.Type, uses, tiles);
    }

    /// <summary>A reverse domain name in small letters with at least one dot, that Windows takes as a folder's name as it is.</summary>
    public static bool IsId(string? text) => text is { Length: <= MaxId } && IdForm().IsMatch(text) && !FileNames.IsDeviceName(text);

    public static bool IsKind(string? text) => text is { Length: <= MaxKind } && KindForm().IsMatch(text);

    private static PluginTakes TakesOf(List<string>? names)
    {
        var takes = PluginTakes.None;
        foreach (var name in names ?? [])
        {
            var one = name switch
            {
                "wheel" => PluginTakes.Wheel,
                "files" => PluginTakes.Files,
                "text" => PluginTakes.Text,
                _ => throw Bad("tiles: takes"),
            };
            Check(!takes.HasFlag(one), "tiles: takes");
            takes |= one;
        }

        return takes;
    }

    private static bool IsAssembly(string text) =>
        text.Length <= 100 && text.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !text.Contains('/') && PluginPaths.IsPlain(text);

    private static bool IsText(string? text, int most) =>
        text is { Length: > 0 } && text.Length <= most && ShowableText.Is(text) && text == text.Trim();

    private static PluginText Text(TextFile text, int most, string where)
    {
        Check(IsText(text.En, most) && (text.ZhHant is null || IsText(text.ZhHant, most)) && (text.ZhHans is null || IsText(text.ZhHans, most)), where);
        return new PluginText(text.En, text.ZhHant, text.ZhHans);
    }

    private static PluginText? OptionalText(TextFile? text, string where) => text is null ? null : Text(text, MaxDescription, where);

    private static void Check(bool isRight, string where)
    {
        if (!isRight)
        {
            throw Bad(where);
        }
    }

    private static PluginException Bad(string where) => new(PluginProblem.BadManifest, where);

    [GeneratedRegex(@"\A[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+\z")]
    private static partial Regex IdForm();

    [GeneratedRegex(@"\A[a-z0-9-]+\z")]
    private static partial Regex KindForm();

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*\z")]
    private static partial Regex TypeForm();

    private sealed record AnyFormat([property: JsonPropertyName("format")] int? Format);

    private sealed record File(
        int Format, string Id, string Version, int Api, string MinApp, TextFile Name, string Author, string Assembly, string Type, List<TileFile> Tiles,
        TextFile? Description = null, List<string>? Uses = null, JsonElement? X = null);

    private sealed record TileFile(string Kind, TextFile Name, TextFile? Description = null, string? Settings = null, List<string>? Takes = null);

    private sealed record TextFile(
        string En, [property: JsonPropertyName("zh-Hant")] string? ZhHant = null, [property: JsonPropertyName("zh-Hans")] string? ZhHans = null);
}
