using System.Net;
using System.Text.Json;

namespace Gropik.Core;

public sealed record DiscoveryReply(string App, int V, string Name, int Port, string Fp = "");

/// <summary>
/// LAN discovery over UDP. A client broadcasts <see cref="Probe"/>; the server answers (unicast) with its name and HTTP port.
/// Discovery only reveals that a server exists (and its certificate fingerprint, which the client must still confirm
/// against the dashboard). Joining still requires a one-time pairing code from a signed-in owner.
/// </summary>
public static class DiscoveryProtocol
{
    public const int UdpPort = 5081;
    public const string Probe = "GROPIK-DISCOVER?1";

    public static byte[] BuildReply(string name, int port, string fingerprint = "") =>
        JsonSerializer.SerializeToUtf8Bytes(new DiscoveryReply("gropik", 1, name, port, fingerprint));

    public static bool TryParseReply(byte[] data, out DiscoveryReply reply)
    {
        reply = null!;
        try
        {
            if (data.Length is 0 or > 512) return false;
            var r = JsonSerializer.Deserialize<DiscoveryReply>(data);
            if (r is null || r.App != "gropik" || r.V != 1 || r.Port is < 1 or > 65535) return false;
            if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 64) return false;
            if (r.Fp is { Length: > 95 }) return false;
            reply = r;
            return true;
        }
        catch { return false; }
    }

    /// <summary>Directed broadcast address of a subnet, e.g. 192.168.1.10 / 255.255.255.0 gives 192.168.1.255.</summary>
    public static IPAddress DirectedBroadcast(IPAddress address, IPAddress mask)
    {
        var a = address.GetAddressBytes(); var m = mask.GetAddressBytes();
        var b = new byte[4];
        for (var i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
        return new IPAddress(b);
    }
}
