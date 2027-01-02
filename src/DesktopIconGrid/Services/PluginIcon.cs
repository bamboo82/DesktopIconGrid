using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopIconGrid.Core.Diagnostics;

namespace DesktopIconGrid.Services;

/// <summary>An approved plugin's <c>icon.png</c> for the window 插件. One that is not approved is never decoded (review 84).</summary>
internal static class PluginIcon
{
    public const int MaxBytes = 1 << 20;
    public const int MaxSide = 1024;

    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <param name="hash">The approved SHA-256; <see langword="null"/> for a build folder's, whose files change.</param>
    /// <returns>A frozen picture at most 112 pixels wide, or <see langword="null"/>: none, too large, no PNG, or not the approved one.</returns>
    public static ImageSource? Read(string file, string? hash)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.LinkTarget is not null || info.Length is < 33 or > MaxBytes)
            {
                return null;
            }

            var bytes = File.ReadAllBytes(file);
            if (!bytes.AsSpan().StartsWith(Signature) || (hash is not null && !hash.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            // What the decoder would make room for, before it does: the first chunk says the size.
            var (width, height) = (BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16)), BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20)));
            if (width is 0 or > MaxSide || height is 0 or > MaxSide)
            {
                return null;
            }

            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            picture.DecodePixelWidth = (int)Math.Min(width, 112);
            picture.StreamSource = new MemoryStream(bytes, writable: false);
            picture.EndInit();
            picture.Freeze();
            return picture;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Default.Info("Plugins", $"{file} is not shown: {ex.Message}");
            return null;
        }
    }
}
