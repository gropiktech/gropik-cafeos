using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Gropik.Core;

namespace Gropik.Server;

public sealed record ServerIdentity(string Fingerprint);

/// <summary>
/// The server makes its own certificate on first run (ECDSA P-256, 10 years) and keeps it in the locked-down data folder.
/// Clients do not trust a certificate authority: they pin this certificate's SHA-256 fingerprint when they pair.
/// Deleting server.pfx creates a new certificate, and every client then has to be paired again.
/// </summary>
public static class CertManager
{
    public static X509Certificate2 LoadOrCreate(string dir, ILogger log)
    {
        var pfx = Path.Combine(dir, "server.pfx");
        var keyFile = Path.Combine(dir, "server.pfx.key");
        if (!File.Exists(pfx) || !File.Exists(keyFile)) Create(dir, pfx, keyFile, log);
        var bytes = File.ReadAllBytes(pfx);
        var pw = File.ReadAllText(keyFile).Trim();
        try { return new X509Certificate2(bytes, pw, X509KeyStorageFlags.MachineKeySet); }
        catch (CryptographicException) { return new X509Certificate2(bytes, pw, X509KeyStorageFlags.DefaultKeySet); }
    }

    static void Create(string dir, string pfx, string keyFile, ILogger log)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest($"CN=Gropik CafeOS Server ({Environment.MachineName})", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(Environment.MachineName); san.AddDnsName("localhost"); san.AddIpAddress(IPAddress.Loopback);
        foreach (var ip in ServerInfo.LanAddresses()) san.AddIpAddress(IPAddress.Parse(ip));
        req.CertificateExtensions.Add(san.Build());

        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        var pw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        File.WriteAllBytes(pfx, cert.Export(X509ContentType.Pfx, pw));
        File.WriteAllText(keyFile, pw);
        File.WriteAllBytes(Path.Combine(dir, "server.cer"), cert.Export(X509ContentType.Cert));   // public part only
        log.LogWarning("Created a new server certificate. Fingerprint: {Fp}", CertFingerprint.Pretty(CertFingerprint.FromRaw(cert.RawData)));
    }
}
