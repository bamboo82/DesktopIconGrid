namespace DesktopIconGrid.Plugin;

/// <summary>
/// What a tile shows. It is data: the bar draws it as it draws its own tiles, in the user's theme, sizes and fonts. Everything may be
/// left out. With a <see cref="Gauge"/> the tile is a gauge with the text in it; else the picture, the glyph or the text fills it.
/// </summary>
public sealed record TileFace
{
    /// <summary>At most 200 characters in 2 lines; short ones are drawn large.</summary>
    public string? Text { get; init; }

    /// <summary>A small line under it, at most 40 characters.</summary>
    public string? Caption { get; init; }

    /// <summary>One emoji or symbol.</summary>
    public string? Glyph { get; init; }

    /// <summary>A raw picture.</summary>
    public TilePicture? Picture { get; init; }

    /// <summary>From 0 to 1.</summary>
    public double? Gauge { get; init; }

    /// <summary>The bar's own colours for good, warning and critical.</summary>
    public TileTone Tone { get; init; }

    /// <summary>At most 500 characters in 12 lines.</summary>
    public string? ToolTip { get; init; }
}

/// <summary>How a face is meant.</summary>
public enum TileTone
{
    /// <summary>Nothing special: the theme's colours.</summary>
    Normal,

    /// <summary>All is well.</summary>
    Good,

    /// <summary>Worth a look.</summary>
    Warning,

    /// <summary>Something is wrong.</summary>
    Critical,
}

/// <summary>A picture's pixels: blue, green, red and alpha, a byte each, with the colours multiplied by alpha; row by row from the top, without gaps.</summary>
/// <param name="Width">From 1 to 256.</param>
/// <param name="Height">From 1 to 256.</param>
/// <param name="Pixels"><paramref name="Width"/> × <paramref name="Height"/> × 4 bytes. They may be changed once <see cref="ITileSite.Show"/> has returned.</param>
public sealed record TilePicture(int Width, int Height, ReadOnlyMemory<byte> Pixels);
