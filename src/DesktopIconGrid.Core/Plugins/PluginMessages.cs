using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopIconGrid.Core.Plugins;

// The words the bar and a plugin's host exchange (plan 56). A message is JSON and, for a face, raw pixels after it; the pipe and the
// length in front of each message are not here. The host's side is never trusted: PluginMessages.FromHost is its only way in.

/// <summary>How a face is meant; the bar has its colours for them.</summary>
public enum PluginTone
{
    Normal,
    Good,
    Warning,
    Critical,
}

/// <summary>
/// What a tile shows: data, drawn by the bar as it draws its own tiles. Pixels are BGRA, premultiplied or opaque, row by row
/// without gaps, and travel beside the JSON.
/// </summary>
/// <param name="Gauge">0 to 1, or nothing for no gauge.</param>
/// <param name="Glyph">One emoji or symbol.</param>
public sealed record PluginFace(
    string? Text = null, string? Caption = null, string? Glyph = null, double? Gauge = null, PluginTone Tone = PluginTone.Normal, string? ToolTip = null, int Width = 0, int Height = 0)
{
    public const int MaxText = 200;
    public const int MaxCaption = 40;
    public const int MaxGlyph = 16;
    public const int MaxToolTip = 500;
    public const int MaxToolTipLines = 12;
    public const int MaxSide = 256;

    [JsonIgnore]
    public ReadOnlyMemory<byte> Pixels { get; init; }
}

public sealed record PluginMenuLine(string Id, string Text, bool IsTicked = false, bool IsEnabled = true);

public enum PluginFieldType
{
    Text,
    Number,
    Choice,
    Tick,
    Color,

    /// <summary>A password or key: kept by plan 52's rules in a file of this PC, never in the layout.</summary>
    Secret,
}

public sealed record PluginChoice(string Value, string Text);

/// <summary>One row of the form Properties shows for a tile's settings; the value is always a text, written by the bar.</summary>
public sealed record PluginField(
    string Name, PluginFieldType Type, string Label, string? Hint = null, string? Default = null, IReadOnlyList<PluginChoice>? Choices = null, double? Min = null, double? Max = null);

/// <summary>A message from a plugin's host to the bar.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "is")]
[JsonDerivedType(typeof(HostReady), "ready")]
[JsonDerivedType(typeof(HostPong), "pong")]
[JsonDerivedType(typeof(HostDebugged), "debugged")]
[JsonDerivedType(typeof(HostFace), "face")]
[JsonDerivedType(typeof(HostMenu), "menu")]
[JsonDerivedType(typeof(HostForm), "form")]
[JsonDerivedType(typeof(HostNotice), "notice")]
[JsonDerivedType(typeof(HostReadBar), "read-bar")]
[JsonDerivedType(typeof(HostLaunch), "launch")]
[JsonDerivedType(typeof(HostOpen), "open")]
[JsonDerivedType(typeof(HostReadSecret), "read-secret")]
[JsonDerivedType(typeof(HostLog), "log")]
[JsonDerivedType(typeof(HostFailed), "failed")]
public abstract record HostMessage;

/// <summary>The plugin was loaded and its start returned.</summary>
public sealed record HostReady(int Api) : HostMessage;

/// <summary>The answer to <see cref="BarPing"/>, from the thread the plugin is called on: one that hangs gives none.</summary>
public sealed record HostPong(int Number) : HostMessage;

/// <summary>A debugger holds the host, or no longer: an answer that does not come is no hang then. Said at once, as a breakpoint stops the next answer.</summary>
public sealed record HostDebugged(bool IsDebugged) : HostMessage;

public sealed record HostFace(Guid Tile, PluginFace Face) : HostMessage;

/// <summary>The plugin's own lines in the tile's menu, in place of the ones before.</summary>
public sealed record HostMenu(Guid Tile, IReadOnlyList<PluginMenuLine> Lines) : HostMessage;

/// <summary>The settings' form of one of its kinds.</summary>
public sealed record HostForm(string Kind, IReadOnlyList<PluginField> Fields) : HostMessage;

/// <summary>A notice, for a plugin whose manifest has <c>notices</c>.</summary>
public sealed record HostNotice(string Title, string Text) : HostMessage;

/// <summary>Asks for the items of the bar (<c>bar-read</c>).</summary>
public sealed record HostReadBar(int Number) : HostMessage;

/// <summary>Asks to start an item of the bar as a click does (<c>bar-launch</c>). Only an item's id: no path, no command line.</summary>
public sealed record HostLaunch(int Number, Guid Item) : HostMessage;

/// <summary>Asks the bar to open a page, a file or a folder (<see cref="PluginOpenTarget"/>).</summary>
public sealed record HostOpen(int Number, string Target) : HostMessage;

/// <summary>Asks for what the user typed into a secret field of a tile's form.</summary>
/// <param name="Settings">The <see cref="BarTile.Number"/> of the settings the tile has as it asks: a secret is given only to those it goes with.</param>
public sealed record HostReadSecret(int Number, Guid Tile, string Name, int Settings = 0) : HostMessage;

/// <summary>A line for the plugin's log.</summary>
/// <param name="LeftOut">How many the host left out before it, as they were too many in a second.</param>
public sealed record HostLog(bool IsProblem, string Text, int LeftOut = 0) : HostMessage;

/// <summary>The plugin could not be loaded, or threw in its start: nothing works, and the host is ended.</summary>
public sealed record HostFailed(string Text) : HostMessage;

/// <summary>A message from the bar to a plugin's host.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "is")]
[JsonDerivedType(typeof(BarStart), "start")]
[JsonDerivedType(typeof(BarLook), "look")]
[JsonDerivedType(typeof(BarTile), "tile")]
[JsonDerivedType(typeof(BarTileGone), "tile-gone")]
[JsonDerivedType(typeof(BarClick), "click")]
[JsonDerivedType(typeof(BarWheel), "wheel")]
[JsonDerivedType(typeof(BarDrop), "drop")]
[JsonDerivedType(typeof(BarDropText), "drop-text")]
[JsonDerivedType(typeof(BarMenuLine), "menu-line")]
[JsonDerivedType(typeof(BarPing), "ping")]
[JsonDerivedType(typeof(BarItems), "items")]
[JsonDerivedType(typeof(BarAnswer), "answer")]
[JsonDerivedType(typeof(BarSecret), "secret")]
[JsonDerivedType(typeof(BarStop), "stop")]
public abstract record BarMessage;

/// <summary>The bar's colours, each as <c>#RRGGBB</c>.</summary>
public sealed record PluginTheme(bool IsDark, string Background, string Text, string Accent);

/// <param name="Folder">Where the plugin's files lie, as they were checked just before.</param>
/// <param name="DataFolder">The plugin's own folder on this PC.</param>
/// <param name="Language">The bar's, as a culture's name.</param>
/// <param name="PictureSize">The pixels a picture is drawn at.</param>
public sealed record BarStart(int Api, string Folder, string DataFolder, string Language, PluginTheme Theme, int PictureSize) : BarMessage;

/// <summary>The bar's language, colours or icon size changed.</summary>
public sealed record BarLook(string Language, PluginTheme Theme, int PictureSize) : BarMessage;

/// <summary>A tile the plugin has to fill, or its name and settings after a change, of a secret too.</summary>
/// <param name="Number">Another each time.</param>
public sealed record BarTile(Guid Tile, string Kind, string Name, IReadOnlyDictionary<string, string> Settings, int Number = 0) : BarMessage;

public sealed record BarTileGone(Guid Tile) : BarMessage;

public sealed record BarClick(Guid Tile, bool Ctrl = false, bool Shift = false, bool Alt = false) : BarMessage;

/// <param name="Steps">Up is positive.</param>
public sealed record BarWheel(Guid Tile, int Steps) : BarMessage;

public sealed record BarDrop(Guid Tile, IReadOnlyList<string> Paths) : BarMessage;

/// <param name="Text">At most <see cref="MaxLength"/> characters, as a text sent to another PC has.</param>
public sealed record BarDropText(Guid Tile, string Text) : BarMessage
{
    public const int MaxLength = Sync.Direct.FileMessages.MaxTextLength;
}

public sealed record BarMenuLine(Guid Tile, string Line) : BarMessage;

public sealed record BarPing(int Number) : BarMessage;

/// <param name="Kind">"shortcut", "group" or "special".</param>
public sealed record BarItem(Guid Id, string Name, string Kind);

/// <summary>The answer to <see cref="HostReadBar"/>: names only, no path, no command line, no setting.</summary>
/// <param name="IsCut">There are more than one message holds.</param>
public sealed record BarItems(int Number, IReadOnlyList<BarItem> Items, bool IsCut = false) : BarMessage;

/// <summary>The answer to <see cref="HostLaunch"/> and <see cref="HostOpen"/>; not done, to any question the bar does not answer now.</summary>
public sealed record BarAnswer(int Number, bool IsDone) : BarMessage;

/// <summary>The answer to <see cref="HostReadSecret"/>. Its text never holds the secret, so it cannot reach a log line by accident.</summary>
public sealed record BarSecret(int Number, string? Value = null) : BarMessage
{
    public override string ToString() => nameof(BarSecret);
}

public sealed record BarStop : BarMessage;

/// <summary>Writes and reads the messages of both sides.</summary>
public static class PluginMessages
{
    /// <summary>The longest message of either side, its pixels included.</summary>
    public const int MaxBytes = 1 << 20;

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower, allowIntegerValues: false) },
    };

    /// <exception cref="ArgumentException">It is longer than <see cref="MaxBytes"/>, or has settings over the limit.</exception>
    public static byte[] Write(BarMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message is BarTile tile && !PluginTile.Fits(tile.Settings))
        {
            throw new ArgumentException("the tile's settings are too long", nameof(message));
        }

        return Pack(JsonSerializer.SerializeToUtf8Bytes(message, Strict), []);
    }

    /// <exception cref="ArgumentException">It is longer than <see cref="MaxBytes"/>.</exception>
    public static byte[] Write(HostMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return Pack(JsonSerializer.SerializeToUtf8Bytes(message, Strict), message is HostFace face ? face.Face.Pixels.Span : []);
    }

    /// <summary>The bar's message as the host reads it; <see langword="null"/> when it is none.</summary>
    public static BarMessage? FromBar(ReadOnlyMemory<byte> bytes) => Unpack<BarMessage>(bytes, out var pixels, out _) is { } message && pixels.IsEmpty ? message : null;

    /// <summary>
    /// The only way anything of a host gets into the bar: a message whose every part is within its limits, or <see langword="null"/>
    /// with the reason for the plugin's log. Nothing is cut or mended, except the text of a log line, which is the plugin's trouble
    /// and not shown elsewhere.
    /// </summary>
    /// <param name="manifest">What the plugin is approved as: its kinds and what it uses of the bar.</param>
    /// <param name="bytes">May be used again afterwards: a face has a copy of its pixels.</param>
    /// <param name="tiles">The tiles it has on the bar now, each with its kind.</param>
    public static HostMessage? FromHost(ReadOnlyMemory<byte> bytes, PluginManifest manifest, IReadOnlyDictionary<Guid, string> tiles, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(tiles);
        if (Unpack<HostMessage>(bytes, out var pixels, out refusal) is not { } message)
        {
            return null;
        }

        if (message is HostFace face)
        {
            message = face with { Face = face.Face with { Pixels = pixels.ToArray() } };
        }
        else if (!pixels.IsEmpty)
        {
            refusal = "bytes after a message that has none";
            return null;
        }

        refusal = PluginMessageLimits.Refusal(message, manifest, tiles);
        return refusal is not null ? null
            : message is HostLog log ? log with { Text = PluginMessageLimits.LogText(log.Text) }
            : message is HostFailed failed ? new HostFailed(PluginMessageLimits.LogText(failed.Text))
            : message;
    }

    private static byte[] Pack(byte[] json, ReadOnlySpan<byte> pixels)
    {
        if (4L + json.Length + pixels.Length > MaxBytes)
        {
            throw new ArgumentException($"a message of {4L + json.Length + pixels.Length} bytes");
        }

        var all = new byte[4 + json.Length + pixels.Length];
        BinaryPrimitives.WriteInt32LittleEndian(all, json.Length);
        json.CopyTo(all, 4);
        pixels.CopyTo(all.AsSpan(4 + json.Length));
        return all;
    }

    private static T? Unpack<T>(ReadOnlyMemory<byte> bytes, out ReadOnlyMemory<byte> pixels, out string? refusal)
        where T : class
    {
        pixels = default;
        refusal = null;
        if (bytes.Length is < 4 or > MaxBytes || BinaryPrimitives.ReadInt32LittleEndian(bytes.Span) is var length && (length < 0 || length > bytes.Length - 4))
        {
            refusal = $"no message: {bytes.Length} bytes";
            return null;
        }

        try
        {
            pixels = bytes[(4 + length)..];
            var message = JsonSerializer.Deserialize<T>(bytes.Span.Slice(4, length), Strict);
            refusal = message is null ? "no message: null" : null;
            return message;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            refusal = $"no message this bar knows: {ex.Message}";
            return null;
        }
    }
}
