using System.Runtime.InteropServices;
using System.Text;

namespace DesktopIconGrid.ElevatedDrives;

/// <summary>Opens a value the bar's <c>DpapiSecretProtector</c> protected: the same Windows user, the same purpose. By Windows' call, without a package.</summary>
internal static class Dpapi
{
    private const int NoWindow = 0x1; // CRYPTPROTECT_UI_FORBIDDEN

    public static unsafe string? Unprotect(string value, string purpose)
    {
        byte[] sealedBytes;
        try
        {
            sealedBytes = Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return null;
        }

        var salt = Encoding.UTF8.GetBytes(purpose);
        fixed (byte* data = sealedBytes, entropy = salt)
        {
            var from = new Blob { Size = sealedBytes.Length, Data = data };
            var with = new Blob { Size = salt.Length, Data = entropy };
            var to = default(Blob);
            if (sealedBytes.Length == 0 || !CryptUnprotectData(&from, 0, &with, 0, 0, NoWindow, &to))
            {
                return null;
            }

            try
            {
                return Encoding.UTF8.GetString(to.Data, to.Size);
            }
            finally
            {
                new Span<byte>(to.Data, to.Size).Clear();
                LocalFree((nint)to.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Blob
    {
        public int Size;
        public byte* Data;
    }

    [DllImport("crypt32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool CryptUnprotectData(Blob* from, nint description, Blob* entropy, nint reserved, nint prompt, int flags, Blob* to);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LocalFree(nint memory);
}
