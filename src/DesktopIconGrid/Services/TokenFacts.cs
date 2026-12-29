using System.Runtime.InteropServices;

namespace DesktopIconGrid.Services;

/// <summary>How Windows signed this process's user in (0.20.0 plan 53).</summary>
internal enum TokenSplit
{
    /// <summary>One session for everything: a standard user, or User Account Control is off.</summary>
    None = 1,

    /// <summary>This process is the elevated half.</summary>
    Elevated = 2,

    /// <summary>An administrator's normal half: there is an elevated one beside it.</summary>
    Limited = 3,
}

/// <summary>
/// What Windows says of this process's token. Compiled into the app and into the elevated helper, whose drives are of use
/// only when its session is the one the bar's own token is linked to: both name theirs by its id.
/// </summary>
internal static class TokenFacts
{
    private const int TokenStatistics = 10;
    private const int TokenElevationType = 18;
    private const int TokenLinkedToken = 19;
    private const int TokenElevation = 20;
    private const uint TokenQuery = 0x8;

    public static bool IsElevated() => Read(0, TokenElevation, 4) is { } bytes && BitConverter.ToInt32(bytes) != 0;

    public static TokenSplit Split() =>
        Read(0, TokenElevationType, 4) is not { } bytes ? TokenSplit.None
        : BitConverter.ToInt32(bytes) switch
        {
            2 => TokenSplit.Elevated,
            3 => TokenSplit.Limited,
            _ => TokenSplit.None,
        };

    /// <summary>The logon session this process is in, which its drive letters belong to.</summary>
    public static string? Session() => SessionOf(0);

    /// <summary>The logon session of the other half: for a normal program, where its user's elevated programs are.</summary>
    public static string? LinkedSession()
    {
        if (Read(0, TokenLinkedToken, IntPtr.Size) is not { } bytes)
        {
            return null;
        }

        var linked = (nint)BitConverter.ToInt64(bytes);
        try
        {
            return SessionOf(linked);
        }
        finally
        {
            CloseHandle(linked);
        }
    }

    /// <summary>TOKEN_STATISTICS: the token's id, then its session's (AuthenticationId), 8 bytes each.</summary>
    private static string? SessionOf(nint token) =>
        Read(token, TokenStatistics, 56) is { } bytes ? $"{BitConverter.ToInt32(bytes, 12):x}:{BitConverter.ToUInt32(bytes, 8):x}" : null;

    private static byte[]? Read(nint token, int kind, int size)
    {
        var own = token == 0;
        if (own && !OpenProcessToken(GetCurrentProcess(), TokenQuery, out token))
        {
            return null;
        }

        try
        {
            var bytes = new byte[size];
            return GetTokenInformation(token, kind, bytes, size, out _) ? bytes : null;
        }
        finally
        {
            if (own)
            {
                CloseHandle(token);
            }
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out nint token);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint token, int kind, [Out] byte[] information, int length, out int needed);
}
