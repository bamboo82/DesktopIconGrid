using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopIconGrid.Core.Models;

/// <summary>
/// The free bar's size, the same on every PC (0.19.0 plan 46 WP2, the owner's request): whole WPF units, each from
/// <see cref="Min"/> to <see cref="Max"/>. Stored in the settings as <c>barSize</c> <c>{ "width": …, "height": … }</c> and
/// synced with them, only once set: written when the owner's resize of the free bar ends, and by the first save of
/// 0.19.0 from the size the free bar has then. Where the bar is stays each PC's own (<see cref="WindowPlacement"/>). What
/// is not two whole numbers in range at load is absent (<see cref="BarSizeConverter"/>), and the rest of the settings is
/// read as ever; a version before 0.19.0 keeps it in the settings' extension data and writes it back unchanged.
/// </summary>
[JsonConverter(typeof(BarSizeConverter))]
public sealed record BarSize(int Width, int Height)
{
    public const int Min = 80;

    public const int Max = 10000;

    /// <summary>Both values are whole units from <see cref="Min"/> to <see cref="Max"/>.</summary>
    public bool IsValid => Width is >= Min and <= Max && Height is >= Min and <= Max;

    /// <summary>This size while it is valid, else none.</summary>
    public BarSize? Normalized() => IsValid ? this : null;

    /// <summary>
    /// The size a window of <paramref name="width"/> × <paramref name="height"/> units is stored as: rounded to whole units
    /// and kept in range; none for a size that is not a number.
    /// </summary>
    public static BarSize? Of(double width, double height) =>
        double.IsFinite(width) && double.IsFinite(height)
            ? new BarSize(Whole(width), Whole(height))
            : null;

    private static int Whole(double value) => (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), Min, Max);

    /// <summary>
    /// What a resize of the free bar by hand writes: the size it ended at, or none when that is the size already stored
    /// (a move, or a resize that came back to where it was), so a move uploads nothing.
    /// </summary>
    public static BarSize? AfterResize(BarSize? stored, double width, double height) =>
        Of(width, height) is { } ended && ended != stored ? ended : null;

    /// <summary>
    /// Where a free bar whose top-left corner is at <paramref name="left"/>, <paramref name="top"/> goes with this size, on
    /// a work area of <paramref name="area"/> (WPF units): its corner stays, it is no larger than the work area, and it is
    /// pulled inside it where it would stick out. The setting itself is not changed by that.
    /// </summary>
    public BarBounds PlaceAt(double left, double top, BarBounds area)
    {
        var width = area.Width > 0 ? Math.Min(Width, area.Width) : Width;
        var height = area.Height > 0 ? Math.Min(Height, area.Height) : Height;
        if (area.Width <= 0 || area.Height <= 0)
        {
            return new BarBounds(left, top, width, height);
        }

        return new BarBounds(
            Math.Clamp(left, area.Left, area.Left + area.Width - width),
            Math.Clamp(top, area.Top, area.Top + area.Height - height),
            width,
            height);
    }
}

/// <summary>A rectangle in WPF units, without WPF (Core runs anywhere).</summary>
public readonly record struct BarBounds(double Left, double Top, double Width, double Height);

/// <summary>
/// Reads <c>barSize</c> leniently (0.19.0 plan 46 WP2): an object with <c>width</c> and <c>height</c>, each a whole number
/// from 80 to 10 000, is a size; anything else (a value out of range or with a fraction, a missing one, text, an array, a
/// number) is passed over whole and read as none, so a damaged value never stops the layout from loading.
/// </summary>
public sealed class BarSizeConverter : JsonConverter<BarSize?>
{
    public override BarSize? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip(); // an array is passed over whole; a single value is already read
            return null;
        }

        int? width = null;
        int? height = null;
        var damaged = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString();
            reader.Read();
            int? value = reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) ? number : null;
            reader.Skip(); // an object or an array is passed over whole

            if (string.Equals(name, "width", StringComparison.OrdinalIgnoreCase))
            {
                width = value;
                damaged |= value is null;
            }
            else if (string.Equals(name, "height", StringComparison.OrdinalIgnoreCase))
            {
                height = value;
                damaged |= value is null;
            }
        }

        return !damaged && width is { } across && height is { } down ? new BarSize(across, down).Normalized() : null;
    }

    public override void Write(Utf8JsonWriter writer, BarSize? value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();
        writer.WriteNumber("width", value.Width);
        writer.WriteNumber("height", value.Height);
        writer.WriteEndObject();
    }
}
