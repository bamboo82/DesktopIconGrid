using System.Globalization;
using System.Text.RegularExpressions;

namespace DesktopIconGrid.Core.Plugins;

/// <summary>A plugin's version: three numbers, written one way only (<c>1.2.0</c>, never <c>01.2</c>), so that equal versions are equal texts.</summary>
public readonly partial record struct PluginVersion(int Major, int Minor, int Patch) : IComparable<PluginVersion>
{
    public static PluginVersion? Parse(string? text) => text is not null && Form().Match(text) is { Success: true } match
        ? new PluginVersion(Number(match, 1), Number(match, 2), Number(match, 3))
        : null;

    public int CompareTo(PluginVersion other) => (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));

    public static bool operator <(PluginVersion left, PluginVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(PluginVersion left, PluginVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(PluginVersion left, PluginVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(PluginVersion left, PluginVersion right) => left.CompareTo(right) >= 0;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    private static int Number(Match match, int group) => int.Parse(match.Groups[group].ValueSpan, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\A(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\z")]
    private static partial Regex Form();
}
