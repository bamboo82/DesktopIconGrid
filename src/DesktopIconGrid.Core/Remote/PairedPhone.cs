using System.Security.Cryptography;
using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Remote;

/// <summary>What the owner allows a phone, a tick each in the window (0.21.0 plan 55, rule 5).</summary>
[Flags]
public enum PhoneTicks
{
    None = 0,

    /// <summary>媒體與音量: the only one ticked at pairing.</summary>
    Media = 1,

    /// <summary>滑鼠與鍵盤, which is everything: who has the keyboard can open a console.</summary>
    Input = 2,

    /// <summary>啟動列上的項目.</summary>
    Bar = 4,

    /// <summary>視窗清單: the windows' titles go to the phone.</summary>
    Windows = 8,

    /// <summary>傳送檔案與文字.</summary>
    Send = 16,

    /// <summary>鎖定與電源.</summary>
    Power = 32,
}

/// <summary>
/// What a phone proves itself with. The type stays open until the transport is settled: <paramref name="Kind"/> says how
/// <paramref name="Value"/> is read (a public key, or a shared secret). It is never in a log line: <see cref="ToString"/> leaves the value out.
/// </summary>
public sealed record PhoneKey(string Kind, string Value)
{
    public const int MaxKindLength = 32;
    public const int MaxValueLength = 1024;

    public bool IsUsable => Kind.Length is > 0 and <= MaxKindLength && Value.Length is > 0 and <= MaxValueLength;

    public override string ToString() => $"PhoneKey {{ Kind = {Kind} }}";
}

/// <summary>A phone the owner paired with this PC.</summary>
/// <param name="Id">Made here at pairing (<see cref="NewId"/>); the phone does not choose it.</param>
/// <param name="Name">What the phone called itself or the owner named it, fit to show (<see cref="NameOf"/>).</param>
/// <param name="LastSeen">The last connection; <see cref="PairedPhones.KeptUnseen"/> after it the phone is dropped.</param>
/// <param name="WithoutAsking">連線時不用再問: off, every new connection is asked about at the PC.</param>
public sealed record PairedPhone(string Id, string Name, PhoneKey Key, DateTimeOffset Paired, DateTimeOffset LastSeen, PhoneTicks Ticks = PhoneTicks.Media, bool WithoutAsking = false)
{
    public const int MaxNameLength = 40;

    private const int IdLength = 32;

    public static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(IdLength / 2)).ToLowerInvariant();

    public static bool IsId(string? id) => id is { Length: IdLength } && id.All(char.IsAsciiHexDigitLower);

    /// <summary>A phone's name as it is kept and shown: no control or invisible characters, one line, at most <see cref="MaxNameLength"/>; "?" when nothing is left.</summary>
    public static string NameOf(string? name) => DirectStory.Printable(name, MaxNameLength) is { Length: > 0 } printable ? printable : "?";
}
