using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RemoteSpike;

/// <summary>
/// The certificates this PC makes for itself, with the BCL only: an authority the owner may install on the phone, and the one
/// certificate it signs, for this PC's addresses. The authority's key is never exported and is gone when
/// <see cref="Make"/> returns, so nothing else can ever be signed that the phone would trust.
/// </summary>
public sealed class OwnCertificate(X509Certificate2 server, X509Certificate2 authority) : IDisposable
{
    public X509Certificate2 Server { get; } = server;

    public X509Certificate2 Authority { get; } = authority;

    /// <summary>What the phone shows for the installed authority, to compare with the console's.</summary>
    public string Fingerprint => string.Join(':', Authority.GetCertHash(HashAlgorithmName.SHA256).Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>A PKCS#12 of the server's certificate with its key, and the authority without one. The caller keeps it protected.</summary>
    public static byte[] Make(IEnumerable<IPAddress> addresses)
    {
        var from = DateTimeOffset.UtcNow.AddDays(-1);
        var to = DateTimeOffset.UtcNow.AddDays(397);

        using var authorityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var root = new CertificateRequest("CN=RemoteSpike (this PC only)", authorityKey, HashAlgorithmName.SHA256);
        root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, critical: true));
        root.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, critical: true));
        root.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(root.PublicKey, critical: false));
        using var authority = root.CreateSelfSigned(from, to);

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=RemoteSpike", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        foreach (var address in addresses)
        {
            names.AddIpAddress(address);
        }

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true)); // it can sign no other
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(authority, true, false));
        using var signed = request.Create(authority, from, to, RandomNumberGenerator.GetBytes(16));
        using var made = signed.CopyWithPrivateKey(key);
        using var bare = X509CertificateLoader.LoadCertificate(authority.RawData);
        return new X509Certificate2Collection { made, bare }.Export(X509ContentType.Pkcs12)!;
    }

    /// <summary>Loaded from the bytes even the first time: Windows' TLS does not take a key that exists only in this process.</summary>
    public static OwnCertificate Load(byte[] pkcs12)
    {
        var all = X509CertificateLoader.LoadPkcs12Collection(pkcs12, password: null, X509KeyStorageFlags.UserKeySet);
        return new OwnCertificate(
            all.FirstOrDefault(c => c.HasPrivateKey) ?? throw new CryptographicException("No key"),
            all.FirstOrDefault(c => !c.HasPrivateKey) ?? throw new CryptographicException("No authority"));
    }

    public void Dispose()
    {
        Server.Dispose();
        Authority.Dispose();
    }
}
