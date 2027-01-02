namespace DesktopIconGrid.Core.Storage;

/// <summary>Shortens a path in its middle, so that its last folder is still there to read (review 93).</summary>
public static class PathShortener
{
    private const string Gap = "…";

    /// <param name="fits">Whether a text has room.</param>
    public static string Shorten(string path, Func<string, bool> fits)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(fits);
        if (fits(path))
        {
            return path;
        }

        var last = Math.Max(0, path.TrimEnd('\\', '/').LastIndexOfAny(['\\', '/']));
        var tail = path[last..];
        if (fits(Gap + tail))
        {
            var head = Most(last, length => fits(path[..length] + Gap + tail));
            return path[..(char.IsLowSurrogate(path[head]) ? head - 1 : head)] + Gap + tail; // never half a character
        }

        var end = tail.Length - Most(tail.Length, length => fits(Gap + tail[^length..]));
        return Gap + tail[(end < tail.Length && char.IsLowSurrogate(tail[end]) ? end + 1 : end)..];
    }

    private static int Most(int atMost, Func<int, bool> fits)
    {
        var (low, high) = (0, atMost);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            (low, high) = fits(middle) ? (middle, high) : (low, middle - 1);
        }

        return low;
    }
}
