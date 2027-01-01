using System.Security.Cryptography;
using System.Text;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Services;

/// <summary>
/// Protects a secret with DPAPI for the current Windows user (Base64 of the ciphertext): the Google client secret, and
/// since 0.20.0 (plan 52 WP2) the drive list's remembered passwords under their own <paramref name="purpose"/>, so a
/// value of one file does not open as the other's.
/// </summary>
public sealed class DpapiSecretProtector(string purpose = DpapiSecretProtector.ClientSecret) : ISecretProtector
{
    // Optional entropy is a salt that ties the blob to this purpose, not a secret: DPAPI's protection comes from the
    // user's key. It is fine that this string is compiled into the binary.
    public const string ClientSecret = "DesktopIconGrid.ClientSecret.v1";
    public const string Accounts = Core.Drives.Elevated.ElevatedNames.AccountsPurpose; // the elevated helper opens them too

    /// <summary>What was typed into the secret fields of plugins' tiles (0.21.0 plan 56).</summary>
    public const string PluginSecrets = "DesktopIconGrid.PluginSecrets.v1";

    private readonly byte[] _entropy = Encoding.UTF8.GetBytes(purpose);

    public string Protect(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), _entropy, DataProtectionScope.CurrentUser));
    }

    public string? Unprotect(string protectedValue)
    {
        ArgumentNullException.ThrowIfNull(protectedValue);
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), _entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
