using System.Net.NetworkInformation;
using System.Net.Sockets;

using Gropik.Core;

namespace Gropik.Server;

public static class ServerInfo
{
    public static int Port(IConfiguration cfg) => cfg.GetValue("Gropik:HttpsPort", 5443);

    public static List<string> LanAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !u.Address.ToString().StartsWith("169.254."))
            .Select(u => u.Address.ToString()).Distinct().ToList();

    public static object Get(IConfiguration cfg, ServerIdentity id) => new
    {
        name = Environment.MachineName,
        port = Port(cfg),
        fingerprint = CertFingerprint.Pretty(id.Fingerprint),
        addresses = LanAddresses(),
        discoveryEnabled = cfg.GetValue("Gropik:Discovery:Enabled", true),
    };
}
