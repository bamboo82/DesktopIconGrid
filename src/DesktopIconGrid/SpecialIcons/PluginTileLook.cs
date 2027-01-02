using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Infrastructure;

namespace DesktopIconGrid.SpecialIcons;

/// <summary>What stands in a corner of a plugin's tile that does not run.</summary>
public enum PluginMark
{
    None,

    /// <summary>It waits for the user's approval: an amber !.</summary>
    Waits,

    /// <summary>It stopped after errors: a red ×.</summary>
    Stopped,
}

/// <summary>
/// What a plugin's tile draws beside the built-in gauge (plan 56): the face's picture or glyph, the puzzle piece while there is no face,
/// a corner's mark and the outline of 開發模式. <see cref="Views.PluginFaceView"/> draws it. A text or a gauge is the tile's
/// <see cref="GaugeState"/>, so those look as the clock and the CPU gauge do.
/// </summary>
public sealed class PluginTileLook : ObservableObject
{
    private WriteableBitmap? _bitmap;

    /// <summary>The picture, or <see langword="null"/>.</summary>
    public ImageSource? Picture { get; private set; }

    /// <summary>The text over the picture's lower part.</summary>
    public string? PictureText { get; private set; }

    public TextIcon? Glyph { get; private set; }

    /// <summary>The small line under a text or a glyph, in a ring, or over a picture. A bar has its own, above it.</summary>
    public string? Caption { get; private set; }

    public bool IsPuzzle { get; private set; }

    /// <summary>The puzzle piece is grey: nothing runs for this tile until something is done about it.</summary>
    public bool IsGrey { get; private set; }

    public PluginMark Mark { get; private set; }

    public bool IsDevelopment { get; private set; }

    public bool HasPicture => Picture is not null;

    public bool HasPictureText => HasPicture && PictureText is not null;

    public bool HasGlyph => Glyph is not null;

    public bool HasCaption => Caption is not null;

    public bool IsWaiting => Mark == PluginMark.Waits;

    public bool IsStopped => Mark == PluginMark.Stopped;

    /// <summary>The puzzle piece in place of a face.</summary>
    internal void ShowPuzzle(bool isGrey, PluginMark mark, bool isDevelopment)
    {
        Clear();
        (IsPuzzle, IsGrey, Mark, IsDevelopment) = (true, isGrey, mark, isDevelopment);
        OnAllPropertiesChanged();
    }

    /// <summary>What of the face is drawn here; <paramref name="face"/>'s text and gauge are the gauge's.</summary>
    internal void ShowFace(PluginFace face, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(face);
        var picture = face.Gauge is null && face.Width > 0 ? Draw(face) : null;
        Clear();
        IsDevelopment = isDevelopment;
        Caption = string.IsNullOrWhiteSpace(face.Caption) ? null : face.Caption;
        if (picture is not null)
        {
            (Picture, PictureText) = (picture, string.IsNullOrWhiteSpace(face.Text) ? null : face.Text.Trim());
        }
        else if (face.Gauge is null && face.Glyph is { } glyph)
        {
            Glyph = new TextIcon(glyph, Fit: true, Color: ColorOf(face.Tone));
        }

        OnAllPropertiesChanged();
    }

    /// <summary>The gauges' colours; none of its own for a normal one, which has the theme's.</summary>
    internal static string? ColorOf(PluginTone tone) => tone switch
    {
        PluginTone.Good => "#34C759",
        PluginTone.Warning => "#F5A623",
        PluginTone.Critical => "#E5484D",
        _ => null,
    };

    private void Clear()
    {
        (Picture, PictureText, Glyph, Caption) = (null, null, null, null);
        (IsPuzzle, IsGrey, Mark) = (false, false, PluginMark.None);
    }

    /// <summary>The pixels as they came; nothing is decoded. A picture of the same size takes the place of the one before in the same memory.</summary>
    private WriteableBitmap Draw(PluginFace face)
    {
        if (_bitmap is null || _bitmap.PixelWidth != face.Width || _bitmap.PixelHeight != face.Height)
        {
            _bitmap = new WriteableBitmap(face.Width, face.Height, 96, 96, PixelFormats.Pbgra32, null);
        }

        var pixels = face.Pixels.ToArray();
        for (var i = 0; i < pixels.Length; i += 4)
        {
            // Premultiplied: a colour is never more than its alpha. One that is would be drawn as light added to what is behind it.
            var alpha = pixels[i + 3];
            (pixels[i], pixels[i + 1], pixels[i + 2]) = (Math.Min(pixels[i], alpha), Math.Min(pixels[i + 1], alpha), Math.Min(pixels[i + 2], alpha));
        }

        _bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, face.Width, face.Height), pixels, face.Width * 4, 0);
        return _bitmap;
    }
}
