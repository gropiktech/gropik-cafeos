using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Gropik.Core;

namespace Gropik.Agent;

public sealed record FoundServer(string Name, IPAddress Address, int Port, string Fingerprint)
{
    public string Url => $"https://{Address}:{Port}";
}

/// <summary>Broadcasts a probe on every connected IPv4 network and collects the replies.</summary>
public static class Discovery
{
    public static async Task<List<FoundServer>> FindAsync(TimeSpan wait)
    {
        var found = new Dictionary<string, FoundServer>();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        var probe = Encoding.ASCII.GetBytes(DiscoveryProtocol.Probe);

        var targets = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                     .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            foreach (var ua in nic.GetIPProperties().UnicastAddresses
                         .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && u.IPv4Mask is not null))
                targets.Add(DiscoveryProtocol.DirectedBroadcast(ua.Address, ua.IPv4Mask));

        using var cts = new CancellationTokenSource(wait);
        var sender = Task.Run(async () =>
        {
            for (var i = 0; i < 3 && !cts.IsCancellationRequested; i++)
            {
                foreach (var t in targets)
                    try { await udp.SendAsync(probe, probe.Length, new IPEndPoint(t, DiscoveryProtocol.UdpPort)); } catch (SocketException) { }
                try { await Task.Delay(1000, cts.Token); } catch (OperationCanceledException) { break; }
            }
        });

        while (!cts.IsCancellationRequested)
        {
            try
            {
                var r = await udp.ReceiveAsync(cts.Token);
                if (!DiscoveryProtocol.TryParseReply(r.Buffer, out var rep)) continue;
                var name = new string(rep.Name.Where(c => !char.IsControl(c)).ToArray());
                found[r.RemoteEndPoint.Address.ToString()] = new FoundServer(name, r.RemoteEndPoint.Address, rep.Port, rep.Fp ?? "");
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { /* ignore and keep listening */ }
        }
        await sender;
        return found.Values.ToList();
    }
}
