using System.Runtime.InteropServices;

namespace RemoteSpike;

/// <summary>What the front window's program is to us, asked before anything is sent.</summary>
internal enum Reach
{
    Ours,
    Higher,

    /// <summary>Windows does not say: treated as higher.</summary>
    Unknown,
}

/// <summary>Win32 for the trial: windows, integrity levels, the input desktop and SendInput.</summary>
internal static class Native
{
    public const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
    public const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;
    public const ushort VK_VOLUME_MUTE = 0xAD;
    private const uint KeyUp = 0x2;
    private const uint Unicode = 0x4;
    private const uint Extended = 0x1;
    private const uint Move = 0x1;
    private const uint LeftDown = 0x2;
    private const uint LeftUp = 0x4;

    public static int InputSize => Marshal.SizeOf<INPUT>();

    // ---- sending ----

    public static (uint Sent, int Error) MoveBy(int x, int y) => Send(Mouse(x, y, Move));

    public static (uint Sent, int Error) Click() => Send(Mouse(0, 0, LeftDown), Mouse(0, 0, LeftUp));

    /// <summary>A mouse input that does nothing: the caller becomes the one that sent the last input.</summary>
    public static (uint Sent, int Error) Nothing() => Send(Mouse(0, 0, 0));

    /// <summary>One key down and up in one call, so it cannot stay down.</summary>
    public static (uint Sent, int Error) Press(ushort key)
    {
        var scan = (ushort)MapVirtualKeyW(key, 0);
        var flags = key is >= 0xAD and <= 0xB3 ? Extended : 0;
        return Send(Key(key, scan, flags), Key(key, scan, flags | KeyUp));
    }

    public static (uint Sent, int Error) Type(string text) =>
        Send([.. text.SelectMany(c => new[] { Key(0, c, Unicode), Key(0, c, Unicode | KeyUp) })]);

    private static INPUT Mouse(int x, int y, uint flags) => new() { Type = 0, Data = new() { Mouse = new() { X = x, Y = y, Flags = flags } } };

    private static INPUT Key(ushort key, ushort scan, uint flags) => new() { Type = 1, Data = new() { Key = new() { Vk = key, Scan = scan, Flags = flags } } };

    private static (uint Sent, int Error) Send(params INPUT[] inputs)
    {
        Marshal.SetLastPInvokeError(0);
        var sent = SendInput((uint)inputs.Length, inputs, InputSize);
        return (sent, Marshal.GetLastPInvokeError());
    }

    // ---- looking first ----

    /// <summary>The desktop that takes input is the one programs are on: not the lock screen, not the UAC question.</summary>
    public static bool IsOnOurDesktop(out string why)
    {
        var desktop = OpenInputDesktop(0, false, 0x0001);
        if (desktop == 0)
        {
            why = $"refused({Marshal.GetLastPInvokeError()})";
            return false;
        }

        try
        {
            var name = new char[64];
            why = GetUserObjectInformationW(desktop, 2, name, name.Length * 2, out _) ? new string(name).TrimEnd('\0') : "unnamed";
            return why == "Default";
        }
        finally
        {
            CloseDesktop(desktop);
        }
    }

    public static Reach ReachOf(nint window, out string how)
    {
        if (window == 0 || GetWindowThreadProcessId(window, out var process) == 0)
        {
            how = "no window";
            return Reach.Unknown;
        }

        var own = Level(GetCurrentProcess(), out _) ?? 0;
        var handle = OpenProcess(0x1000, false, process);
        if (handle == 0)
        {
            how = $"process refused({Marshal.GetLastPInvokeError()})";
            return Reach.Unknown;
        }

        try
        {
            var level = Level(handle, out var error);
            how = level is { } value ? $"level 0x{value:X}, ours 0x{own:X}" : $"token refused({error})";
            return level is null ? Reach.Unknown : level > own ? Reach.Higher : Reach.Ours;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static string OwnLevel() => Level(GetCurrentProcess(), out var error) is { } level ? $"0x{level:X}" : $"refused({error})";

    /// <summary>The elevated half of an administrator (not a PC without User Account Control, where there is one half).</summary>
    public static bool IsElevatedHalf() => TokenOf(GetCurrentProcess(), 18, out _) is { Length: >= 4 } type && BitConverter.ToInt32(type) == 2;

    /// <summary>The integrity level: the last number of the token's TokenIntegrityLevel SID.</summary>
    private static uint? Level(nint process, out int error)
    {
        if (TokenOf(process, 25, out error) is not { } bytes || bytes.Length < IntPtr.Size + 4 + 12)
        {
            return null;
        }

        // TOKEN_MANDATORY_LABEL is a pointer and flags; the SID behind it is in the same buffer: revision, count, 6 bytes, numbers.
        var sid = IntPtr.Size == 8 ? 16 : 8;
        return bytes.Length >= sid + 12 ? BitConverter.ToUInt32(bytes, sid + 8) : null;
    }

    private static byte[]? TokenOf(nint process, int kind, out int error)
    {
        error = 0;
        if (!OpenProcessToken(process, 0x8, out var token))
        {
            error = Marshal.GetLastPInvokeError();
            return null;
        }

        try
        {
            GetTokenInformation(token, kind, null, 0, out var size);
            var bytes = new byte[Math.Max(size, 4)];
            if (GetTokenInformation(token, kind, bytes, bytes.Length, out _))
            {
                return bytes;
            }

            error = Marshal.GetLastPInvokeError();
            return null;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    // ---- windows ----

    public static nint UnderPointer()
    {
        GetCursorPos(out var point);
        return GetAncestor(WindowFromPoint(point), 2);
    }

    /// <summary>The program's file name, without its folder, in lower case; empty when Windows does not say.</summary>
    public static string ProgramOf(nint window)
    {
        if (window == 0 || GetWindowThreadProcessId(window, out var process) == 0)
        {
            return string.Empty;
        }

        var handle = OpenProcess(0x1000, false, process);
        if (handle == 0)
        {
            return string.Empty;
        }

        try
        {
            var name = new char[1024];
            var length = name.Length;
            return QueryFullProcessImageNameW(handle, 0, name, ref length) ? Path.GetFileName(new string(name, 0, length)).ToLowerInvariant() : string.Empty;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static bool IsOwn(nint window) => window != 0 && GetWindowThreadProcessId(window, out var process) != 0 && process == Environment.ProcessId;

    /// <summary>Read here only; never sent, shown or written.</summary>
    public static string TitleOf(nint window)
    {
        var text = new char[512];
        return new string(text, 0, GetWindowTextW(window, text, text.Length));
    }

    /// <summary>Another program's ordinary window that is not in front, not minimised, and that we could send input to.</summary>
    public static nint OtherWindow(nint front)
    {
        nint found = 0;
        GetWindowThreadProcessId(front, out var frontProcess);
        EnumWindows(
            (window, state) =>
            {
                var style = GetWindowLongPtrW(window, -20);
                if (window != front && IsWindowVisible(window) && !IsIconic(window) && GetWindow(window, 4) == 0 && (style & 0x80) == 0
                    && GetWindowTextLengthW(window) > 0 && !IsCloaked(window) && !IsOwn(window)
                    && GetWindowThreadProcessId(window, out var process) != 0 && process != frontProcess
                    && ProgramOf(window) is not ("explorer.exe" or "textinputhost.exe" or "") && ReachOf(window, out _) == Reach.Ours)
                {
                    found = window;
                    return false;
                }

                return true;
            },
            0);
        return found;
    }

    public static bool FillsItsScreen(nint window)
    {
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        return GetWindowRect(window, out var rect) && GetMonitorInfoW(MonitorFromWindow(window, 2), ref info)
            && rect.Left <= info.Monitor.Left && rect.Top <= info.Monitor.Top && rect.Right >= info.Monitor.Right && rect.Bottom >= info.Monitor.Bottom
            && (GetWindowLongPtrW(window, -16) & 0x00C00000) == 0; // no title bar: a maximised window on a screen without a taskbar has one
    }

    public static void Attached(nint window)
    {
        var front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var own = GetCurrentThreadId();
        var attached = front != 0 && AttachThreadInput(own, front, true);
        try
        {
            SetForegroundWindow(window);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(own, front, false);
            }
        }
    }

    public static uint LastInput()
    {
        var info = new LASTINPUTINFO { Size = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? info.Time : 0;
    }

    private static bool IsCloaked(nint window) => DwmGetWindowAttribute(window, 14, out var cloaked, 4) == 0 && cloaked != 0;

    // ---- Win32 ----

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint Size;
        public uint Time;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int X;
        public int Y;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint Extra;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTDATA
    {
        [FieldOffset(0)]
        public MOUSEINPUT Mouse;

        [FieldOffset(0)]
        public KEYBDINPUT Key;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public INPUTDATA Data;
    }

    private delegate bool EnumWindowsProc(nint window, nint state);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint kind);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, [Out] char[] information, int length, out int needed);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    public static extern void SwitchToThisWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool altTab);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint kind);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint window, [Out] char[] text, int length);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLengthW(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc each, nint state);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint relation);

    [DllImport("user32.dll")]
    private static extern nint GetWindowLongPtrW(nint window, int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out RECT rect);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint thread, uint to, [MarshalAs(UnmanagedType.Bool)] bool attach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, [Out] char[] name, ref int length);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint token, int kind, [Out] byte[]? information, int length, out int needed);
}
