using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Gropik.Core;

/// <summary>SHA-256 fingerprints of the server certificate. Clients pin this instead of trusting a certificate authority.</summary>
public static class CertFingerprint
{
    public static string FromRaw(byte[] rawCert) => Convert.ToHexString(SHA256.HashData(rawCert));

    public static string Normalize(string? s) => new string((s ?? "").Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();

    /// <summary>AB:CD:EF... for showing to people.</summary>
    public static string Pretty(string? s)
    {
        var n = Normalize(s);
        return string.Join(":", Enumerable.Range(0, n.Length / 2).Select(i => n.Substring(i * 2, 2)));
    }

    public static bool Same(string? a, string? b)
    {
        var x = Normalize(a); var y = Normalize(b);
        return x.Length == 64 && y.Length == 64 && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(x), Encoding.ASCII.GetBytes(y));
    }
}

public static class FolderSecurity
{
    /// <summary>
    /// Restricts a folder to SYSTEM, Administrators and the account this program runs as (no inherited access).
    /// Keeps the database, certificate key and PC key out of reach of ordinary Windows users.
    /// </summary>
    public static void LockDown(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(path);
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);
        var who = new List<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null), new(WellKnownSidType.BuiltinAdministratorsSid, null),
        };
        if (WindowsIdentity.GetCurrent().User is { } me && !who.Contains(me)) who.Add(me);
        foreach (var sid in who)
            sec.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(sec);
    }
}
