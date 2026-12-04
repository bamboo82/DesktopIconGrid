using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopIconGrid.Services;

/// <summary>
/// The picture of a shortcut missing on this PC (0.17.1 plan 43 WP2): its pixels in grey, where the original is
/// see-through still see-through. The grey copy loses the alpha channel, so the original is laid over it as its opacity
/// mask. The tile draws it at <see cref="ThemeManager.MissingPictureOpacity"/>.
/// </summary>
public static class MissingLook
{
    /// <summary>
    /// The grey picture of <paramref name="image"/>, frozen so the icon worker can make it; a picture that is not a bitmap
    /// (a drawing) comes back as it is, since only a bitmap's pixels can be turned grey.
    /// </summary>
    public static ImageSource Grey(ImageSource image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image is not BitmapSource bitmap || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
        {
            return image;
        }

        var grey = new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0);
        grey.Freeze();
        var mask = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
        mask.Freeze();
        var area = new Rect(0, 0, bitmap.Width, bitmap.Height);
        var drawing = new DrawingGroup { OpacityMask = mask };
        drawing.Children.Add(new ImageDrawing(grey, area));
        drawing.Freeze();
        var picture = new DrawingImage(drawing);
        picture.Freeze();
        return picture;
    }
}
