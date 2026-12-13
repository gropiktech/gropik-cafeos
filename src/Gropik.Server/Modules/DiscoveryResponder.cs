using System.Net;
using System.Net.Sockets;
using System.Text;
using Gropik.Core;

namespace Gropik.Server;

/// <summary>Answers LAN discovery probes so client PCs can find this server without typing an address.</summary>
public sealed class DiscoveryResponder(IConfiguration cfg, ServerIdentity identity, ILogger<DiscoveryResponder> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!cfg.GetValue("Gropik:Discovery:Enabled", true)) { log.LogInformation("LAN discovery is disabled."); return; }
        var port = cfg.GetValue("Gropik:Discovery:Port", DiscoveryProtocol.UdpPort);
        UdpClient udp;
        try { udp = new UdpClient(new IPEndPoint(IPAddress.Any, port)); }
        catch (SocketException ex) { log.LogWarning("LAN discovery could not start on UDP {Port}: {Msg}. Clients must use the manual server address.", port, ex.Message); return; }

        using (udp)
        {
            var reply = DiscoveryProtocol.BuildReply(Environment.MachineName, ServerInfo.Port(cfg), identity.Fingerprint);
            var last = new Dictionary<IPAddress, DateTime>();
            log.LogInformation("LAN discovery listening on UDP {Port}.", port);
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult r;
                try { r = await udp.ReceiveAsync(ct); }
                catch (OperationCanceledException) { break; }
                catch (SocketException) { await Task.Delay(50, CancellationToken.None); continue; } // e.g. ICMP reset from a client that left
                if (r.Buffer.Length > 32 || Encoding.ASCII.GetString(r.Buffer) != DiscoveryProtocol.Probe) continue;

                var now = DateTime.UtcNow;
                if (last.TryGetValue(r.RemoteEndPoint.Address, out var t) && now - t < TimeSpan.FromMilliseconds(200)) continue;
                if (last.Count > 256) last.Clear();
                last[r.RemoteEndPoint.Address] = now;
                try { await udp.SendAsync(reply, reply.Length, r.RemoteEndPoint); } catch (SocketException) { }
            }
        }
    }
}
