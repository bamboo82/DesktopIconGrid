using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Services;

/// <summary>One entry of the tray menu; <see cref="Separator"/> draws a line.</summary>
/// <param name="Children">A submenu's entries; it has then no action of its own.</param>
/// <param name="IsDimmed">In grey and still to be chosen: it leads to what has to be done first.</param>
public sealed record TrayMenuEntry(string? Text, Action? Execute = null, bool IsChecked = false, bool IsEnabled = true, IReadOnlyList<TrayMenuEntry>? Children = null, string? ToolTip = null, bool IsDimmed = false)
{
    public static readonly TrayMenuEntry Separator = new(Text: null);

    public bool IsSeparator => Text is null;
}

/// <summary>
/// The notification-area icon, through <c>Shell_NotifyIcon</c> on a hidden window of its own (no WinForms). The
/// menu is WPF, opened by the owner on <see cref="MenuRequested"/>. The shell's version-4 callbacks are used, so a
/// click, Enter on the icon, the context-menu request (right click or Shift+F10) and a balloon click arrive as
/// distinct events; the icon is added again when Explorer restarts.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int SmCxSmIcon = 49;
    private const uint IconId = 1;
    internal const int CallbackMessage = 0x0400 + 1; // WM_USER + 1
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const int NinSelect = 0x0400;
    private const int NinKeySelect = 0x0401;
    private const int NinBalloonUserClick = 0x0405;
    private const uint NimAdd = 0;
    private const uint NimModify = 1;
    private const uint NimDelete = 2;
    private const uint NimSetVersion = 4;
    private const uint NifMessage = 0x01;
    private const uint NifIcon = 0x02;
    private const uint NifTip = 0x04;
    private const uint NifInfo = 0x10;
    private const uint NifShowTip = 0x80;
    private const uint NotifyIconVersion4 = 4;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExToolWindow = 0x00000080;
    private const int IdiApplication = 32512;

    private readonly ImageSource? _image;
    private readonly IconFrames? _frames;
    private readonly string _text;
    private readonly HwndSource _source;
    private readonly uint _taskbarCreated;
    private readonly NoticeMemory _lastNotice = new();
    private IntPtr _icon;
    private bool _version4;
    private bool _disposed;

    /// <summary>The icon drawn from <paramref name="image"/> at the notification area's size.</summary>
    public TrayIcon(ImageSource image, string text)
        : this(image, null, text, ShellMessages.AllowOnWindow)
    {
    }

    /// <summary>
    /// The icon from the frame of <paramref name="frames"/> (<c>tray.ico</c>, 0.14.0 WP7) for the notification area's size:
    /// exact at 16, 20, 24 and 32 px, the nearest otherwise, chosen again when the scaling changes.
    /// </summary>
    public TrayIcon(IconFrames frames, string text)
        : this(null, frames, text, ShellMessages.AllowOnWindow)
    {
    }

    /// <summary>For tests: <paramref name="allowMessage"/> stands in for the call that lets Explorer's messages in.</summary>
    internal TrayIcon(ImageSource image, string text, Func<IntPtr, uint, bool> allowMessage)
        : this(image, null, text, allowMessage)
    {
    }

    private TrayIcon(ImageSource? image, IconFrames? frames, string text, Func<IntPtr, uint, bool> allowMessage)
    {
        _image = image;
        _frames = frames;
        _text = text;
        _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        _source = new HwndSource(new HwndSourceParameters("DesktopIconGrid.Tray", 0, 0)
        {
            PositionX = 0,
            PositionY = 0,
            WindowStyle = WsPopup, // top level (so the shell's TaskbarCreated broadcast reaches it), never visible
            ExtendedWindowStyle = WsExToolWindow,
        });
        _source.AddHook(WndProc);

        // Run as administrator, the program gets Explorer's messages only where its window lets them in (0.17.0 WP2): the
        // icon's callback and TaskbarCreated, before the icon is added.
        ShellMessages.Allow(allowMessage, _source.Handle, CallbackMessage, "tray icon");
        ShellMessages.Allow(allowMessage, _source.Handle, _taskbarCreated, "tray icon");
        _icon = CreateIconNow(SmallIconSize());
        Add();
    }

    /// <summary>The hidden window the shell sends the icon's callbacks to (for tests).</summary>
    internal IntPtr WindowHandle => _source.Handle;

    /// <summary>True when the shell accepted NOTIFYICON_VERSION_4 (callbacks carry the event in the low word of lParam).</summary>
    internal bool UsesVersion4 => _version4;

    /// <summary>Left click on the icon (or Enter/Space while it has the keyboard focus).</summary>
    public event EventHandler? Clicked;

    /// <summary>Right click on the icon (or Shift+F10); the owner shows its menu at the pointer.</summary>
    public event EventHandler? MenuRequested;

    /// <summary>
    /// The user clicked the balloon of the last notice <see cref="Notify"/> showed: that notice, once (0.12.0 WP1 N3). A
    /// click after it, on the same or an older balloon, raises nothing.
    /// </summary>
    public event EventHandler<Notice>? BalloonClicked;

    /// <summary>
    /// Shows a balloon/toast from the icon, with the icon of its kind (Windows caps the title at 63 and the text at 255
    /// characters; <see cref="NoticeBalloon.Text"/> cuts a longer text at a line end), and keeps it for a click on it.
    /// </summary>
    public void Notify(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (_disposed)
        {
            return;
        }

        var text = string.IsNullOrWhiteSpace(notice.Message) ? notice.Title : notice.Message;
        var data = Data(NifInfo);
        data.szInfoTitle = Clip(notice.Title, 63);
        data.szInfo = NoticeBalloon.Text(text);
        data.dwInfoFlags = NoticeBalloon.Flags(notice.Kind);
        _lastNotice.Shown(notice);
        NativeMethods.Shell_NotifyIcon(NimModify, ref data);
    }

    /// <summary>Makes the icon again for the current DPI (after a monitor or scaling change): another frame of the file, or the picture drawn anew.</summary>
    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        var fresh = CreateIconNow(SmallIconSize());
        if (fresh == IntPtr.Zero)
        {
            return;
        }

        var old = _icon;
        _icon = fresh;
        var data = Data(NifIcon);
        data.hIcon = _icon;
        NativeMethods.Shell_NotifyIcon(NimModify, ref data);
        if (old != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(old);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var data = Data(0);
        NativeMethods.Shell_NotifyIcon(NimDelete, ref data);
        _source.RemoveHook(WndProc);
        _source.Dispose();
        if (_icon != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }
    }

    /// <summary>The notification area's icon size at the system DPI: 16 px at 100 %, 24 at 150 %, 32 at 200 %.</summary>
    internal static int SmallIconSize()
    {
        try
        {
            var size = NativeMethods.GetSystemMetricsForDpi(SmCxSmIcon, NativeMethods.GetDpiForSystem());
            return size > 0 ? size : 16;
        }
        catch (EntryPointNotFoundException)
        {
            return 16; // before Windows 10 1607
        }
    }

    /// <summary>Adds the icon (again, after an Explorer restart) and asks for the version-4 callbacks.</summary>
    private void Add()
    {
        var data = Data(NifMessage | NifIcon | NifTip | NifShowTip);
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon != IntPtr.Zero ? _icon : NativeMethods.LoadIcon(IntPtr.Zero, (IntPtr)IdiApplication);
        data.szTip = Clip(_text, 127);
        // Some shells broadcast TaskbarCreated while the icon still exists (a theme or DPI change): then NIM_ADD fails and NIM_MODIFY applies.
        if (!NativeMethods.Shell_NotifyIcon(NimAdd, ref data) && !NativeMethods.Shell_NotifyIcon(NimModify, ref data))
        {
            AppLog.Default.Warning("App", "The tray icon could not be added to the notification area");
            return;
        }

        data.uTimeoutOrVersion = NotifyIconVersion4;
        _version4 = NativeMethods.Shell_NotifyIcon(NimSetVersion, ref data);
    }

    private NativeMethods.NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
        hWnd = _source.Handle,
        uID = IconId,
        uFlags = flags,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            // Version 4: the event is in the low word of lParam (the high word is the icon id, wParam the anchor point).
            // Without version 4 the whole lParam is the mouse message.
            var eventCode = _version4 ? (int)(lParam.ToInt64() & 0xFFFF) : (int)lParam.ToInt64();
            switch (eventCode)
            {
                case NinSelect:
                case NinKeySelect:
                case WmLButtonUp when !_version4:
                    Clicked?.Invoke(this, EventArgs.Empty);
                    break;
                case WmContextMenu:
                case WmRButtonUp when !_version4:
                    MenuRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case NinBalloonUserClick when _lastNotice.Clicked() is { } notice:
                    BalloonClicked?.Invoke(this, notice);
                    break;
            }

            handled = true;
        }
        else if (!_disposed && _taskbarCreated != 0 && msg == (int)_taskbarCreated)
        {
            Add(); // Explorer restarted and the notification area is empty again
        }

        return IntPtr.Zero;
    }

    private static string Clip(string text, int maxLength) => text.Length > maxLength ? text[..maxLength] : text;

    /// <summary>
    /// Renders a WPF image (the app's vector icon) into a GDI icon of exactly <paramref name="size"/> pixels, so it
    /// is crisp at any DPI: a top-down 32-bit DIB with straight alpha plus an empty mask, through CreateIconIndirect.
    /// </summary>
    /// <summary>The icon handle at <paramref name="size"/>: the frame of the icon file for it, or the picture drawn at it.</summary>
    private IntPtr CreateIconNow(int size) =>
        _frames is not null ? _frames.CreateIcon(size) : _image is not null ? CreateIcon(_image, size) : IntPtr.Zero;

    internal static IntPtr CreateIcon(ImageSource image, int size)
    {
        try
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawImage(image, new Rect(0, 0, size, size));
            }

            var rendered = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rendered.Render(visual);
            var straight = new FormatConvertedBitmap(rendered, PixelFormats.Bgra32, null, 0);
            var stride = size * 4;
            var pixels = new byte[stride * size];
            straight.CopyPixels(pixels, stride, 0);

            var header = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = size,
                biHeight = -size, // top-down
                biPlanes = 1,
                biBitCount = 32,
            };
            var color = NativeMethods.CreateDIBSection(IntPtr.Zero, ref header, 0, out var bits, IntPtr.Zero, 0);
            if (color == IntPtr.Zero || bits == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            var mask = IntPtr.Zero;
            try
            {
                Marshal.Copy(pixels, 0, bits, pixels.Length);
                var maskBits = new byte[((size + 15) / 16) * 2 * size]; // 1 bpp, rows padded to 16 bits; all zero = the alpha channel decides
                mask = NativeMethods.CreateBitmap(size, size, 1, 1, maskBits);
                var info = new NativeMethods.ICONINFO { fIcon = true, hbmMask = mask, hbmColor = color };
                return NativeMethods.CreateIconIndirect(ref info);
            }
            finally
            {
                NativeMethods.DeleteObject(color);
                if (mask != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(mask);
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ExternalException)
        {
            return IntPtr.Zero;
        }
    }
}
