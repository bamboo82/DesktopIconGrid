using System.Globalization;
using System.Windows;
using System.Windows.Media;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Infrastructure;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.SpecialIcons;

/// <summary>
/// Live value of a gauge icon (0–100 %), plus everything the template needs to draw it in the chosen
/// style: the ring arc, the bar proportions, the level colour and the texts.
/// </summary>
public sealed class GaugeState : ObservableObject
{
    private const double RingRadius = 44;
    private const double Centre = 50;

    /// <summary>The gauges' green, which the online dot shares (0.19.0 plan 44 WP6).</summary>
    public const string NormalColor = "#FF34C759";

    private static readonly SolidColorBrush NormalBrush = Frozen(NormalColor);
    private static readonly SolidColorBrush WarningBrush = Frozen("#FFF5A623");
    private static readonly SolidColorBrush CriticalBrush = Frozen("#FFE5484D");
    private static readonly SolidColorBrush UnknownBrush = Frozen(NeutralColor);

    /// <summary>
    /// The grey of a value with no level (a clock without a timer, a sample not taken yet). On a see-through bar such a
    /// value takes an edge of its own (review 38 T2); the green, orange and red ones read without one.
    /// </summary>
    public const string NeutralColor = "#9A9A9A";

    private readonly double _warningAt;
    private readonly double _criticalAt;
    private double? _percent;
    private string _detail;
    private bool _isVisible = true;
    private string? _labelText;
    private CommandLevel? _level;
    private GaugeHistory? _history;
    private double? _historyMax;
    private GaugeLook? _look;
    private GaugeLook? _nameLook;
    private PcNameLayout? _name;
    private string _caption;

    /// <summary>How wide the ring's value may be with a size of its own (0.15.0 WP7b): inside the ring, 64 units across.</summary>
    public const double RingTextWidth = 60;

    /// <summary>How wide the bar's value may be with a size of its own: the tile less its sides.</summary>
    public const double BarTextWidth = 96;

    public GaugeState(string caption, GaugeStyle style, double warningAt, double criticalAt, string initialDetail)
    {
        _caption = caption;
        Style = style;
        _warningAt = warningAt;
        _criticalAt = criticalAt;
        _detail = initialDetail;
    }

    /// <summary>The small text in the tile: a monitor's own word (CPU), or the item's name (<see cref="CaptionIsName"/>).</summary>
    public string Caption
    {
        get => _caption;
        set => SetProperty(ref _caption, value);
    }

    /// <summary>
    /// The caption is the item's name (the clock, a command tile, This PC's name): it follows a rename. Before 0.20.1 it kept the
    /// old name until the tile was made again (plan 54).
    /// </summary>
    public bool CaptionIsName { get; init; }

    /// <summary>Changes only for a plugin's tile, whose face may be a text now and a gauge then; see <see cref="ShowFace"/>.</summary>
    public GaugeStyle Style { get; private set; }

    /// <summary>A plugin's tile (0.21.0 plan 56): what it draws beside this gauge. Its texts are of any length, so they are fitted.</summary>
    public PluginTileLook? Plugin { get; init; }

    public bool IsRing => Style == GaugeStyle.Ring;

    public bool IsBar => Style == GaugeStyle.Bar;

    public bool IsNumber => Style == GaugeStyle.Number && !IsName;

    /// <summary>
    /// This PC's name (0.19.0 plan 48): the tile draws <see cref="Label"/> as one or two lines fitted to its width
    /// (<see cref="PcNameFit"/>) in the theme's text colour, semi-bold, instead of a number. Its caption and look work as the
    /// number's do.
    /// </summary>
    public bool IsName { get; init; }

    /// <summary>The name's lines and size, fitted again when the text or the look changes (<see cref="Refit"/>).</summary>
    public PcNameLayout NameLayout => _name ??= FitName();

    public string NameFirst => NameLayout.First;

    public string? NameSecond => NameLayout.Second;

    public bool HasNameSecond => NameLayout.HasSecond;

    /// <summary>The name's size in the tile's 100 units: the look's size, or 34, made smaller to fit.</summary>
    public double NameSize => NameLayout.Size;

    /// <summary>
    /// How wide a line of the name may be before it ends in "…": only a name still too wide at the smallest size is cut;
    /// one that fits is never cut for a rounding of its glyphs, the box it is in makes it that little smaller instead.
    /// </summary>
    public double NameMaxWidth => NameLayout.Cut ? PcNameFit.Room() : double.PositiveInfinity;

    /// <summary>Lays the name out again: its text, its look or the bar's font changed.</summary>
    public void Refit()
    {
        if (!IsName)
        {
            return;
        }

        _name = null;
        OnPropertyChanged(nameof(NameLayout));
        OnPropertyChanged(nameof(NameFirst));
        OnPropertyChanged(nameof(NameSecond));
        OnPropertyChanged(nameof(HasNameSecond));
        OnPropertyChanged(nameof(NameSize));
        OnPropertyChanged(nameof(NameMaxWidth));
    }

    /// <summary>In the look's font and bold where it sets them, else the bar's font, semi-bold; from the look's size, else 34.</summary>
    private PcNameLayout FitName()
    {
        var family = _look?.Family ?? UiFonts.BarFontFamily();
        var weight = _look is { HasBold: true } bold ? bold.Weight : FontWeights.SemiBold;
        var start = _look is { HasSize: true } sized ? sized.Size : PcNameFit.StartSize;
        return PcNameFit.Choose(Label, text => LookFonts.WidthAtOne(text, family, weight), start);
    }

    /// <summary>Set when the owning icon is removed so the monitor stops sampling it.</summary>
    public bool IsDetached { get; private set; }

    /// <summary>False hides the gauge and shows the icon image instead (e.g. a bucket that is not uploading).</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }

    public double? Percent => _percent;

    /// <summary>Replaces the percentage text (e.g. "REC"); <see langword="null"/> shows the percentage.</summary>
    public string? LabelText
    {
        get => _labelText;
        set
        {
            if (SetProperty(ref _labelText, value))
            {
                OnPropertyChanged(nameof(Label));
                OnPropertyChanged(nameof(LabelFontSize));
                OnPropertyChanged(nameof(LabelMaxWidth));
                OnPropertyChanged(nameof(LookLabelSize));
                Refit();
            }
        }
    }

    public string Label => _labelText ?? (_percent is { } p ? $"{Math.Round(p).ToString(CultureInfo.CurrentCulture)}%" : "…");

    /// <summary>The number style's text size: smaller for a longer text (a command tile's first line), so more of it fits.</summary>
    public double LabelFontSize => Plugin is not null ? (Label.Contains('\n') ? 27 : 42) : Label.Length switch
    {
        <= 4 => 42,
        <= 6 => 32,
        <= 9 => 24,
        _ => 18,
    };

    /// <summary>
    /// How wide the number style's text may be before it is cut with "…", in the tile's 100 units. A value of up to nine
    /// characters may be up to 160 wide and is then made smaller to fit ("100%" is 109 wide at 42, release check N1); a
    /// longer text, already at the smallest size, is cut at 98 rather than shrunk until it cannot be read (N4).
    /// </summary>
    public double LabelMaxWidth => Plugin is not null ? 98 * LabelFontSize / SmallestFaceText : Label.Length <= 9 ? 160 : 98;

    /// <summary>A plugin's text is made smaller to fit down to this, in the tile's 100 units, and then cut.</summary>
    private const double SmallestFaceText = 16;

    /// <summary>The ring's and the bar's text size without a look: 26 and 22; a plugin's text made smaller to fit, down to 12.</summary>
    public double PlainLabelSize => (IsRing ? 26 : 22) is var size && Plugin is null ? size
        : Math.Max(12, LookFonts.FitSize(Label, size, PlainLabelWidth, UiFonts.BarFontFamily(), IsRing ? FontWeights.SemiBold : FontWeights.Normal));

    /// <summary>Where the ring's and the bar's text is cut: only a plugin's.</summary>
    public double PlainLabelWidth => Plugin is null ? double.PositiveInfinity : IsRing ? RingTextWidth : BarTextWidth;

    /// <summary>
    /// The colour from something other than the percentage (a command tile's exit code); <see langword="null"/> uses the
    /// thresholds.
    /// </summary>
    public CommandLevel? Level
    {
        get => _level;
        set
        {
            if (SetProperty(ref _level, value))
            {
                OnPropertyChanged(nameof(LevelBrush));
                OnPropertyChanged(nameof(IsNeutral));
                OnPropertyChanged(nameof(IsLightLevel));
                OnPropertyChanged(nameof(IsAlarm));
            }
        }
    }

    /// <summary>
    /// The widget's text look (0.15.0 WP7b), or <see langword="null"/> for the text as before. The tile template's triggers
    /// read it; see <see cref="GaugeLook"/>.
    /// </summary>
    public GaugeLook? Look
    {
        get => _look;
        set
        {
            if (SetProperty(ref _look, value))
            {
                OnPropertyChanged(nameof(LookLabelSize));
                OnPropertyChanged(nameof(CaptionLook));
                Refit();
            }
        }
    }

    /// <summary>
    /// The look of the caption inside the tile while the widget has a name look (0.16.0 WP4): field by field, the font and the
    /// colour the name look sets, else the value's, the bold the name look sets, else the tile's own, over the value look's
    /// plate (review 43 V1, <see cref="ViewModels.ItemViewModel.CaptionLookOf"/>); never the name look's size, plate or up or
    /// down, which the tile keeps. <see langword="null"/> without a name look.
    /// </summary>
    public GaugeLook? NameLook
    {
        get => _nameLook;
        set
        {
            if (SetProperty(ref _nameLook, value))
            {
                OnPropertyChanged(nameof(CaptionLook));
            }
        }
    }

    /// <summary>
    /// What the caption inside the tile (the bar's and the number's) is drawn with: <see cref="NameLook"/> when the widget has
    /// a name look (0.16.0 WP4), else the value's font and colour as before 0.16.0 (<see cref="Look"/>, the same object, so
    /// nothing changes).
    /// </summary>
    public GaugeLook? CaptionLook => _nameLook ?? _look;

    /// <summary>
    /// The value's size with a look that sets one, in the tile's units: the ring's and the bar's made smaller where the
    /// value would be wider than they have room for (<see cref="RingTextWidth"/>, <see cref="BarTextWidth"/>); the number
    /// style's box makes its own smaller.
    /// </summary>
    public double LookLabelSize
    {
        get
        {
            if (_look is not { HasSize: true } look)
            {
                return 0;
            }

            var weight = look.HasBold ? look.Weight : IsRing ? FontWeights.SemiBold : IsNumber ? FontWeights.Bold : FontWeights.Normal;
            return Style switch
            {
                GaugeStyle.Ring => LookFonts.FitSize(Label, look.Size, RingTextWidth, look.Family, weight),
                GaugeStyle.Bar => LookFonts.FitSize(Label, look.Size, BarTextWidth, look.Family, weight),
                _ => look.Size,
            };
        }
    }

    /// <summary>
    /// The value's text as it is drawn without a look (0.15.0 WP7b), what the text icon window's Widget mode starts from:
    /// the ring's at 26 semi-bold, the bar's at 22, the number's at its size for the text shown now, bold; in
    /// <paramref name="family"/>, the bar's font. <paramref name="tileSize"/> is the icon size its preview is drawn at.
    /// </summary>
    public ViewModels.TextLookDefaults LookDefaults(FontFamily family, int tileSize) => IsName
        ? new(PcNameFit.StartSize, FontWeights.SemiBold, family, tileSize) // This PC's name starts at 34, semi-bold (plan 48)
        : Style switch
        {
            GaugeStyle.Ring => new(26, FontWeights.SemiBold, family, tileSize),
            GaugeStyle.Bar => new(22, FontWeights.Normal, family, tileSize),
            _ => new(LabelFontSize, FontWeights.Bold, family, tileSize),
        };

    /// <summary>The value is in the warning or the alarm colour, which win over a look's colour (0.15.0 WP7b).</summary>
    public bool IsAlarm => ReferenceEquals(LevelBrush, WarningBrush) || ReferenceEquals(LevelBrush, CriticalBrush);

    /// <summary>Raised once, when <see cref="Detach"/> is called.</summary>
    public event EventHandler? Detached;

    /// <summary>Tooltip text, e.g. "C:\ — 120 GB free of 500 GB", with a line of the last samples under it when they are kept.</summary>
    public string Detail => _history?.Render(_historyMax) is { Length: > 0 } line ? $"{_detail}\n{line}" : _detail;

    /// <summary>The tooltip text without the line of samples, for a screen reader.</summary>
    public string Summary => _detail;

    /// <summary>
    /// Keeps a sample for the tooltip's sparkline (the last <see cref="GaugeHistory.DefaultCapacity"/>): drawn against
    /// <paramref name="max"/> (100 for a percentage), or against the samples' own peak when it is <see langword="null"/>.
    /// Shown from the next <see cref="Update"/>.
    /// </summary>
    public void Record(double? value, double? max)
    {
        (_history ??= new GaugeHistory()).Add(value);
        _historyMax = max;
    }

    public Brush LevelBrush => _level switch
    {
        CommandLevel.Ok => NormalBrush,
        CommandLevel.Warning => WarningBrush,
        CommandLevel.Failed => CriticalBrush,
        CommandLevel.Unknown => UnknownBrush,
        _ => LevelFromPercent,
    };

    /// <summary>The value is drawn in <see cref="NeutralColor"/>.</summary>
    public bool IsNeutral => ReferenceEquals(LevelBrush, UnknownBrush);

    /// <summary>
    /// The value's level colour is light (green, orange; not red): over a background picture its edge is near-black, else
    /// white (review 41 U2), by the rule the see-through edges follow.
    /// </summary>
    public bool IsLightLevel => LevelBrush is SolidColorBrush { Color: var colour }
        && ThemeCatalog.Luminance($"#{colour.R:X2}{colour.G:X2}{colour.B:X2}") > 0.5;

    private Brush LevelFromPercent => _percent switch
    {
        null => UnknownBrush,
        var p when p >= _criticalAt => CriticalBrush,
        var p when p >= _warningAt => WarningBrush,
        _ => NormalBrush,
    };

    /// <summary>Clockwise arc from the top of a 100×100 box, for the ring style.</summary>
    public Geometry ArcGeometry => BuildArc(_percent ?? 0);

    /// <summary>Proportions for the bar style (star-sized grid columns).</summary>
    public GridLength FillStar => new(Math.Max(_percent ?? 0, 0.01), GridUnitType.Star);

    public GridLength RemainderStar => new(Math.Max(100 - (_percent ?? 0), 0.01), GridUnitType.Star);

    public void Update(double? percent, string detail)
    {
        _percent = percent is { } p && double.IsFinite(p) ? Math.Clamp(p, 0, 100) : null;
        _detail = detail;
        OnAllPropertiesChanged();
    }

    /// <summary>All a plugin's face changes at once, told as one change (review 91 L7).</summary>
    internal void ShowFace(GaugeStyle style, string caption, CommandLevel level, string? label, double? percent, bool isVisible)
    {
        (Style, _caption, _level, _labelText, _isVisible) = (style, caption, level, label, isVisible);
        Update(percent, string.Empty);
    }

    public void Detach()
    {
        if (IsDetached)
        {
            return;
        }

        IsDetached = true;
        Detached?.Invoke(this, EventArgs.Empty);
    }

    private static Geometry BuildArc(double percent)
    {
        Geometry geometry;
        if (percent <= 0.5)
        {
            geometry = Geometry.Empty;
        }
        else if (percent >= 99.5)
        {
            geometry = new EllipseGeometry(new Point(Centre, Centre), RingRadius, RingRadius);
        }
        else
        {
            var angle = 2 * Math.PI * percent / 100;
            var end = new Point(Centre + RingRadius * Math.Sin(angle), Centre - RingRadius * Math.Cos(angle));
            var figure = new PathFigure
            {
                StartPoint = new Point(Centre, Centre - RingRadius),
                IsClosed = false,
                IsFilled = false,
            };
            figure.Segments.Add(new ArcSegment(end, new Size(RingRadius, RingRadius), 0, percent > 50, SweepDirection.Clockwise, isStroked: true));
            var path = new PathGeometry();
            path.Figures.Add(figure);
            geometry = path;
        }

        if (geometry.CanFreeze)
        {
            geometry.Freeze();
        }

        return geometry;
    }

    private static SolidColorBrush Frozen(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
