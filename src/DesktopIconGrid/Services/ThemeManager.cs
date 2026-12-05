using System.Windows;
using System.Windows.Media;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Services;

/// <summary>
/// Applies a <see cref="ThemePalette"/> by replacing the <c>Theme.*</c> brushes in the application
/// resources. Styles reference them with <c>DynamicResource</c>, so the whole bar restyles at once.
/// </summary>
public static class ThemeManager
{
    public const string BackgroundKey = "Theme.Background";
    public const string BarBackgroundKey = "Theme.BarBackground";
    public const string PopupBackgroundKey = "Theme.PopupBackground";
    public const string BorderKey = "Theme.Border";
    public const string ForegroundKey = "Theme.Foreground";
    public const string HintKey = "Theme.Hint";
    public const string HoverKey = "Theme.Hover";
    public const string HoverBorderKey = "Theme.HoverBorder";

    /// <summary>
    /// The separators' lines: the hover border's colour, which the bar window replaces with the text colour while its
    /// background is see-through (review 39 T3).
    /// </summary>
    public const string LineStrokeKey = "Theme.LineStroke";
    public const string PressedKey = "Theme.Pressed";
    public const string GripKey = "Theme.Grip";
    public const string GripPatternKey = "Theme.GripPattern";
    public const string AccentKey = "Theme.Accent";
    public const string DropTargetKey = "Theme.DropTarget";

    /// <summary>
    /// What lies behind an item or one of the bar's buttons under the pointer, and an item's or a separator's outline
    /// then (0.15.0 WP4b): the custom theme's hover colour when it has one, else the hover brushes.
    /// </summary>
    public const string PointerOverKey = "Theme.PointerOver";
    public const string PointerOverBorderKey = "Theme.PointerOverBorder";

    /// <summary>The keyboard focus border, the selected match's border and the drop marker (0.15.0 WP4b); else the accent.</summary>
    public const string FocusKey = "Theme.Focus";

    /// <summary>
    /// A shortcut missing on this PC (0.17.1 plan 43 WP2): its name's colour and opacity, a text icon's text and tile, and
    /// the text's opacity. Under High Contrast no text is faded and the system's grey text colour is used.
    /// </summary>
    public const string MissingCaptionKey = "Theme.MissingCaption";
    public const string MissingCaptionOpacityKey = "Theme.MissingCaptionOpacity";
    public const string MissingTextKey = "Theme.MissingText";
    public const string MissingTileKey = "Theme.MissingTile";
    public const string MissingTextOpacityKey = "Theme.MissingTextOpacity";

    /// <summary>The name of a missing shortcut is drawn at this opacity, outside High Contrast.</summary>
    public const double MissingCaptionOpacity = 0.6;

    /// <summary>A missing shortcut's picture, and its text icon outside High Contrast, are drawn at this opacity.</summary>
    public const double MissingPictureOpacity = 0.5;

    /// <summary>A Computer icon's glyph while its PC is not in Neighbors (0.18.0 plan 42 WP3).</summary>
    public const double FadedGlyphOpacity = 0.45;

    /// <summary>
    /// The online dot (0.19.0 plan 44 WP6): on a Computer icon and a Neighbors row, in the gauges' green; under High
    /// Contrast the system's highlight colour.
    /// </summary>
    public const string OnlineDotKey = "Theme.OnlineDot";

    /// <summary>Id of the palette used under Windows High Contrast (never stored in settings).</summary>
    public const string HighContrastId = "high-contrast";

    /// <summary>
    /// Writes the palette's brushes. With <paramref name="translucentBar"/> the bar's own background becomes a
    /// tint of <paramref name="tintOpacity"/> over the Windows 11 backdrop; the popup background starts solid
    /// and <see cref="SetPopupBackground"/> changes it once the popup's own backdrop is known.
    /// </summary>
    public static void Apply(ThemePalette palette, ResourceDictionary? resources = null, bool translucentBar = false, double tintOpacity = 1.0)
    {
        ArgumentNullException.ThrowIfNull(palette);
        resources ??= Application.Current?.Resources;
        if (resources is null)
        {
            return;
        }

        var grip = ToBrush(palette.Grip);
        resources[BackgroundKey] = ToBrush(palette.Background);
        resources[BarBackgroundKey] = ToBrush(palette.Background, translucentBar ? Math.Clamp(tintOpacity, 0.0, 1.0) : 1.0);
        resources[PopupBackgroundKey] = ToBrush(palette.Background);
        resources[BorderKey] = ToBrush(palette.Border);
        resources[ForegroundKey] = ToBrush(palette.Foreground);
        resources[HintKey] = ToBrush(palette.Foreground, opacity: 0.65);
        resources[HoverKey] = ToBrush(palette.Hover);
        var hoverBorder = ToBrush(palette.HoverBorder);
        resources[HoverBorderKey] = hoverBorder;
        resources[LineStrokeKey] = hoverBorder;
        resources[PressedKey] = ToBrush(palette.Pressed);
        resources[GripKey] = grip;
        resources[GripPatternKey] = CreateGripPattern(grip);
        resources[AccentKey] = ToBrush(palette.Accent);
        resources[DropTargetKey] = ToBrush(palette.DropTarget);
        resources[PointerOverKey] = ToBrush(palette.PointerOver);
        resources[PointerOverBorderKey] = ToBrush(palette.PointerOverBorder);
        resources[FocusKey] = ToBrush(palette.Focus);
        ApplyMissing(palette, resources);
        resources[OnlineDotKey] = palette.Id == HighContrastId ? SystemColors.HighlightBrush : ToBrush(SpecialIcons.GaugeState.NormalColor);
    }

    /// <summary>
    /// The missing look's resources: the hint brush for a text icon's text and its tile (the tile at half the hint's
    /// strength, so the text stays apart from it), faded; under High Contrast the system's grey text colour, at full
    /// opacity, and no tile.
    /// </summary>
    private static void ApplyMissing(ThemePalette palette, ResourceDictionary resources)
    {
        if (palette.Id == HighContrastId)
        {
            var grey = new SolidColorBrush(SystemColors.GrayTextColor);
            grey.Freeze();
            resources[MissingCaptionKey] = grey;
            resources[MissingCaptionOpacityKey] = 1.0;
            resources[MissingTextKey] = grey;
            resources[MissingTileKey] = Brushes.Transparent;
            resources[MissingTextOpacityKey] = 1.0;
            return;
        }

        resources[MissingCaptionKey] = resources[ForegroundKey];
        resources[MissingCaptionOpacityKey] = MissingCaptionOpacity;
        resources[MissingTextKey] = resources[HintKey];
        resources[MissingTileKey] = ToBrush(palette.Foreground, opacity: 0.65 / 2);
        resources[MissingTextOpacityKey] = MissingPictureOpacity;
    }

    /// <summary>The group popup's background: a tint when its window got a backdrop, otherwise the solid theme colour.</summary>
    public static void SetPopupBackground(ThemePalette palette, bool translucent, double tintOpacity, ResourceDictionary? resources = null)
    {
        ArgumentNullException.ThrowIfNull(palette);
        resources ??= Application.Current?.Resources;
        if (resources is not null)
        {
            resources[PopupBackgroundKey] = ToBrush(palette.Background, translucent ? Math.Clamp(tintOpacity, 0.0, 1.0) : 1.0);
        }
    }

    /// <summary>The palette the bar really uses: under Windows High Contrast the system colours replace the theme.</summary>
    public static ThemePalette EffectivePalette(ThemePalette palette) =>
        SystemParameters.HighContrast ? HighContrast() : palette;

    /// <summary>
    /// A palette built from the current High Contrast colours: window colour and text, highlight for the
    /// selection and drop target, outlines instead of fills for hover (fills would hide the text).
    /// </summary>
    public static ThemePalette HighContrast()
    {
        var window = Hex(SystemColors.WindowColor);
        var text = Hex(SystemColors.WindowTextColor);
        var highlight = Hex(SystemColors.HighlightColor);
        var frame = Hex(SystemColors.WindowFrameColor);
        var hot = Hex(SystemColors.HotTrackColor);
        return new ThemePalette(
            HighContrastId, "High Contrast",
            Background: window,
            Border: frame,
            Foreground: text,
            Hover: "#00000000",
            HoverBorder: highlight,
            Pressed: highlight,
            Grip: text,
            Accent: hot,
            DropTarget: "#66" + highlight[1..]);
    }

    public static Color ToColor(string hex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch (FormatException)
        {
            return Colors.Gray;
        }
    }

    public static SolidColorBrush ToBrush(string hex, double opacity = 1.0)
    {
        var brush = new SolidColorBrush(ToColor(hex)) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>Tiled dots for the move grip.</summary>
    private static DrawingBrush CreateGripPattern(Brush dot)
    {
        var drawing = new GeometryDrawing(dot, null, new EllipseGeometry(new Point(2, 2), 1, 1));
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 4, 4),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 4, 4),
            ViewboxUnits = BrushMappingMode.Absolute,
        };
        brush.Freeze();
        return brush;
    }
}
