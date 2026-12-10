using System.Globalization;
using System.Windows;
using System.Windows.Media;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Views;

/// <summary>
/// The dialogs' colours for the program's small windows that are not dialogs: the Transfers window and the folder stack
/// (0.20.0 review 70 E5). Both drew in the bar's theme, whose text colour is made for the bar over its picture or
/// see-through background, where text has a soft edge; on a window's flat fill a custom theme's pair could have almost no
/// contrast (beige under near-white text). With these they read as a dialog does whatever the bar's theme: the Windows 11
/// look's light or dark surface and text (as the dialogs follow Windows' app mode), the classic look's window colours,
/// and the system's own under High Contrast. Applied to the window's resources under the <c>Dialog.*</c> keys at each
/// showing, so a change of Windows' mode is taken the next time it shows.
/// </summary>
internal sealed record DialogColors(
    Color Background,
    Color Foreground,
    Color Border,
    Color Hint,
    Color Accent,
    Color Hover,
    Color HoverForeground,
    Color HoverBorder,
    Color Pressed,
    Color Focus)
{
    public const string BackgroundKey = "Dialog.Background";
    public const string ForegroundKey = "Dialog.Foreground";
    public const string BorderKey = "Dialog.Border";
    public const string HintKey = "Dialog.Hint";
    public const string AccentKey = "Dialog.Accent";
    public const string HoverKey = "Dialog.Hover";
    public const string HoverForegroundKey = "Dialog.HoverForeground";
    public const string HoverBorderKey = "Dialog.HoverBorder";
    public const string PressedKey = "Dialog.Pressed";
    public const string FocusKey = "Dialog.Focus";

    /// <summary>Text, hints and glyphs have at least this against the background (WCAG AA for text).</summary>
    public const double TextContrast = 4.5;

    /// <summary>The progress line's accent has at least this (WCAG for a graphic); else it takes the text colour.</summary>
    public const double PartContrast = 3;

    /// <summary>The Windows 11 look's surfaces, as its menus and flyouts have them, and its primary text over them.</summary>
    private static readonly Color FluentLight = Color.FromRgb(0xF9, 0xF9, 0xF9);
    private static readonly Color FluentLightText = Color.FromRgb(0x1B, 0x1B, 0x1B);
    private static readonly Color FluentDark = Color.FromRgb(0x2C, 0x2C, 0x2C);
    private static readonly Color FluentDarkText = Colors.White;

    /// <summary>The dialogs' hint grey (<see cref="DialogTheme.HintBrushKey"/>) on a light surface and on a dark one.</summary>
    private static readonly Color HintOnLight = Color.FromRgb(0x6E, 0x6E, 0x6E);
    private static readonly Color HintOnDark = Color.FromRgb(0xA8, 0xA8, 0xA8);

    /// <summary>The colours as the dialogs have them now.</summary>
    public static DialogColors Current() => For(SystemParameters.HighContrast, DialogTheme.UseFluent, DialogTheme.IsDark, SystemPalette.Now());

    /// <param name="highContrast">Windows' High Contrast: the system's own colours, the hint at full strength.</param>
    /// <param name="fluent">The Windows 11 look for dialogs (the setting); else the classic look's window colours.</param>
    /// <param name="dark">With the Windows 11 look, Windows in dark app mode.</param>
    internal static DialogColors For(bool highContrast, bool fluent, bool dark, SystemPalette system)
    {
        ArgumentNullException.ThrowIfNull(system);
        if (highContrast)
        {
            var text = system.WindowText;
            return new DialogColors(
                system.Window, text, Border: text, Hint: text, Accent: Readable(system.Highlight, system.Window, PartContrast) ? system.Highlight : text,
                Hover: system.Highlight, HoverForeground: system.HighlightText, HoverBorder: system.Highlight, Pressed: system.Highlight, Focus: text);
        }

        var (background, foreground, accent) = fluent
            ? dark ? (FluentDark, FluentDarkText, system.AccentLight2) : (FluentLight, FluentLightText, system.AccentDark1)
            : (system.Window, system.WindowText, system.Highlight);
        var hint = ThemeCatalog.RelativeLuminance(Hex(background)) > 0.5 ? HintOnLight : HintOnDark;
        return new DialogColors(
            background,
            foreground,
            Border: Blend(background, foreground, 0.18),
            Hint: Readable(hint, background, TextContrast) ? hint : foreground,
            Accent: Readable(accent, background, PartContrast) ? accent : foreground,
            Hover: Blend(background, foreground, 0.08),
            HoverForeground: foreground,
            HoverBorder: Blend(background, foreground, 0.2),
            Pressed: Blend(background, foreground, 0.14),
            Focus: foreground);
    }

    /// <summary>Puts the colours into <paramref name="resources"/> under the <c>Dialog.*</c> keys.</summary>
    public void Apply(ResourceDictionary resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        resources[BackgroundKey] = Brush(Background);
        resources[ForegroundKey] = Brush(Foreground);
        resources[BorderKey] = Brush(Border);
        resources[HintKey] = Brush(Hint);
        resources[AccentKey] = Brush(Accent);
        resources[HoverKey] = Brush(Hover);
        resources[HoverForegroundKey] = Brush(HoverForeground);
        resources[HoverBorderKey] = Brush(HoverBorder);
        resources[PressedKey] = Brush(Pressed);
        resources[FocusKey] = Brush(Focus);
    }

    /// <summary>The contrast of two opaque colours (WCAG).</summary>
    internal static double Contrast(Color first, Color second) =>
        ThemeCatalog.ContrastRatio(ThemeCatalog.RelativeLuminance(Hex(first)), ThemeCatalog.RelativeLuminance(Hex(second)));

    internal static string Hex(Color color) => string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");

    private static bool Readable(Color color, Color background, double least) => Contrast(color, background) >= least;

    /// <summary><paramref name="over"/> laid on <paramref name="under"/> at <paramref name="amount"/>, opaque.</summary>
    private static Color Blend(Color under, Color over, double amount)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round((a * (1 - amount)) + (b * amount));
        return Color.FromRgb(Mix(under.R, over.R), Mix(under.G, over.G), Mix(under.B, over.B));
    }

    private static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>The system's colours <see cref="DialogColors"/> takes from (tests give their own).</summary>
internal sealed record SystemPalette(Color Window, Color WindowText, Color Highlight, Color HighlightText, Color AccentDark1, Color AccentLight2)
{
    public static SystemPalette Now() => new(
        SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HighlightColor, SystemColors.HighlightTextColor,
        SystemColors.AccentColorDark1, SystemColors.AccentColorLight2);
}
