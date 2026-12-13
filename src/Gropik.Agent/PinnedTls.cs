using System.Security.Cryptography.X509Certificates;
using Gropik.Core;

namespace Gropik.Agent;

/// <summary>The agent does not trust certificate authorities for the server. It trusts exactly one certificate: the pinned fingerprint.</summary>
public static class PinnedTls
{
    public static bool Matches(string pinned, X509Certificate? cert) =>
        cert is not null && CertFingerprint.Same(pinned, CertFingerprint.FromRaw(cert.GetRawCertData()));

    public static HttpClientHandler Handler(string pinned) =>
        new() { ServerCertificateCustomValidationCallback = (_, cert, _, _) => Matches(pinned, cert) };
}
