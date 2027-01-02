using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace DesktopIconGrid.Views;

/// <summary>
/// Gives dialogs the Windows 11 (Fluent) look that follows the system light/dark mode, when the setting asks
/// for it. Applied per window, so the bar keeps its own themed chrome; the few fixed dialog brushes (the grey of the
/// log's Debug lines and path dividers, warnings, errors, swatch borders) are recoloured for dark surfaces at the same time.
/// Hints are not among them: they take the dialog's text colour (0.13.0 WP3).
/// </summary>
public static class DialogTheme
{
    public const string HintBrushKey = "DialogHintBrush";
    public const string WarningBrushKey = "WarningBrush";
    public const string SwatchBorderBrushKey = "SwatchBorderBrush";
    public const string ErrorBrushKey = "ErrorTextBrush";

    /// <summary>The style of a dialog's buttons.</summary>
    public const string ButtonKey = "DialogButton";

    /// <summary>Mirrors <c>LauncherSettings.FluentDialogs</c>; read when a dialog is created.</summary>
    /// <summary>
    /// Gives <paramref name="list"/>'s rows the setters of <paramref name="rows"/> on top of the look's own GridView row
    /// (0.17.0 WP4 for the copies, 0.17.1 plan 42 WP4 for the log). A list's own item style replaces the one the Windows 11
    /// look gives a GridView, so the style is based on that one; it comes with the window's theme mode, set after the XAML
    /// loads (<see cref="Apply"/>) and merged then or, as WPF may defer it, once the window has a handle, so the base is
    /// taken in <c>OnSourceInitialized</c>: in XAML, BasedOn would be fixed at load, to the classic row. With the classic
    /// look the row is the theme style under any style anyway, so nothing is taken then.
    /// </summary>
    internal static void BaseGridViewRows(System.Windows.Controls.ListView list, Style rows)
    {
        if (!rows.IsSealed && UseFluent
            && list.TryFindResource(System.Windows.Controls.GridView.GridViewItemContainerStyleKey) is Style look)
        {
            rows.BasedOn = look;
        }

        list.ItemContainerStyle = rows;
    }

    /// <summary>
    /// A list's rows with <paramref name="rows"/>'s setters on top of the look's own row (the Windows 11 row in Fluent): a
    /// list view's row for a <see cref="System.Windows.Controls.ListView"/> (a pale fill and the accent mark when selected,
    /// as the copies in the Sync window), else a list box's.
    /// </summary>
    internal static void BaseListBoxRows(System.Windows.Controls.ListBox list, Style rows)
    {
        var row = list is System.Windows.Controls.ListView ? typeof(System.Windows.Controls.ListViewItem) : typeof(System.Windows.Controls.ListBoxItem);
        if (!rows.IsSealed && UseFluent && list.TryFindResource(row) is Style look)
        {
            rows.BasedOn = look;
        }

        list.ItemContainerStyle = rows;
    }

    public static bool UseFluent { get; private set; } = true;

    /// <summary>True while dialogs are drawn on dark surfaces (Fluent on and Windows in dark mode).</summary>
    public static bool IsDark { get; private set; }

    /// <summary>
    /// Called at startup and whenever the setting or the Windows app mode changes: remembers the choice for
    /// dialogs created later and recolours the dialog brushes. Dialogs already open restyle through the
    /// Fluent theme itself and through <c>DynamicResource</c> lookups of these brushes.
    /// </summary>
    public static void Configure(bool useFluent, ResourceDictionary? resources = null)
    {
        UseFluent = useFluent;
        IsDark = useFluent && IsSystemDarkMode();
        resources ??= Application.Current?.Resources;
        if (resources is null)
        {
            return;
        }

        resources[HintBrushKey] = Frozen(IsDark ? "#FFA8A8A8" : "#FF6E6E6E");
        resources[WarningBrushKey] = Frozen(IsDark ? "#FFFFB86B" : "#FFB55A00");
        resources[SwatchBorderBrushKey] = Frozen(IsDark ? "#FF5C5C5C" : "#FF9A9A9A");
        resources[ErrorBrushKey] = Frozen(IsDark ? "#FFFF6B6B" : "#FFC62828");
    }

    /// <summary>Call after <c>InitializeComponent</c> in every dialog window (not the bar).</summary>
    public static void Apply(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        Services.UiFonts.Apply(window); // Chinese in Taipei Sans TC Light where this PC has it (0.12.0 WP5)
#pragma warning disable WPF0001 // ThemeMode is marked experimental in the WPF reference assemblies
        window.ThemeMode = UseFluent ? ThemeMode.System : ThemeMode.None;
#pragma warning restore WPF0001
        BaseButtons(window);
        window.SourceInitialized += (_, _) => BaseButtons(window); // for when the look comes only with the handle
        ScaleText(window, Services.UiFonts.TextFactor);

        // Whole-pixel text, ClearType on the dialog's opaque background (0.15.0 WP9); laid out as drawn when the dialog is
        // scaled, since whole pixels at the unscaled size are not whole pixels once scaled.
        TextSharpness.Apply(window, TextRenderingMode.ClearType, scaled: window.Content is FrameworkElement { LayoutTransform.Value.IsIdentity: false });
    }

    /// <summary>
    /// Gives a dialog's buttons the Windows 11 look (review 93): a style of the program's own hides the look's, so the window gets one that is
    /// based on it, with the same width, room and place as before. That look has no mark for the default button, which so takes the colours
    /// of its accent button. The classic look and High Contrast keep the plain one.
    /// </summary>
    private static void BaseButtons(Window window)
    {
        if (!UseFluent || SystemParameters.HighContrast
            || window.TryFindResource("AccentButtonStyle") is not Style accent // not merged yet, or not this look
            || window.TryFindResource(typeof(Button)) is not Style look
            || window.TryFindResource(ButtonKey) is not Style { BasedOn: null } own)
        {
            return;
        }

        var style = new Style(typeof(Button), look);
        style.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch)); // the look's are at the left
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch));
        foreach (var setter in own.Setters.OfType<Setter>())
        {
            style.Setters.Add(new Setter(setter.Property, setter.Value));
        }

        var isDefault = new Trigger { Property = Button.IsDefaultProperty, Value = true };
        foreach (var setter in accent.Setters.OfType<Setter>().Where(setter => setter.Property == Control.BackgroundProperty || setter.Property == Control.ForegroundProperty
            || setter.Property == Control.BorderBrushProperty || setter.Property == Control.TemplateProperty))
        {
            isDefault.Setters.Add(new Setter(setter.Property, setter.Value));
        }

        style.Triggers.Add(isDefault);
        window.Resources[ButtonKey] = style;
    }

    /// <summary>
    /// A dialog at the text size chosen in Settings (0.13.0 WP4; the dialogs' own since 0.14.0 WP2, the bar's unless
    /// chosen): its whole content is scaled as one (a <see cref="FrameworkElement.LayoutTransform"/> on it), so what fits
    /// at 100 % fits at 150 % in proportion, logs and code text with it; the width and height it sets, and their limits, grow by the same factor. A dialog that would be
    /// taller or wider than the work area is held to it (<see cref="WorkAreaFit"/>) and its body scrolls, as before.
    /// </summary>
    internal static void ScaleText(Window window, double factor)
    {
        if (Math.Abs(factor - 1) < 0.001 || window.Content is not FrameworkElement root || !root.LayoutTransform.Value.IsIdentity)
        {
            return;
        }

        root.LayoutTransform = new ScaleTransform(factor, factor);
        if (!double.IsNaN(window.Width))
        {
            window.Width *= factor;
        }

        if (!double.IsNaN(window.Height))
        {
            window.Height *= factor;
        }

        window.MinWidth *= factor;
        window.MinHeight *= factor;
        if (!double.IsPositiveInfinity(window.MaxWidth))
        {
            window.MaxWidth *= factor;
        }

        if (!double.IsPositiveInfinity(window.MaxHeight))
        {
            window.MaxHeight *= factor;
        }
    }

    /// <summary>Windows' "Choose your default app mode" setting; dark when the value is 0.</summary>
    public static bool IsSystemDarkMode()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static SolidColorBrush Frozen(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
