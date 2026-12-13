using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Gropik.Core;

namespace Gropik.Server;

public sealed record ExecReq(string Script, string Shell, int? TimeoutSeconds, string Password);
public sealed record KillReq(int Pid, string Name);

/// <summary>
/// The tools behind the PC panel: process list and kill (any staff), remote command (owner only, off by default, password
/// re-entered every time, fully logged), wake-on-LAN, and the details view.
/// </summary>
public sealed class PcTools(CommandDispatcher commands, PcRegistry reg, SettingsService settings, Auth auth, Audit audit, PcTelemetry telemetry, Db db)
{
    public object Info(long pcId)
    {
        if (!reg.Exists(pcId)) throw new ApiException(404, "PC not found.");
        var info = telemetry.GetInfo(pcId);
        var live = telemetry.GetLive(pcId, TimeSpan.FromSeconds(30));
        return new { online = reg.ConnectionOf(pcId) is not null, info = info?.info, infoAt = info?.at, live = live?.live, liveAt = live?.at };
    }

    public async Task<object> ProcessesAsync(long pcId, StaffUser by)
    {
        var res = await commands.SendAsync(pcId, CommandTypes.Processes, null, by.Id, waitSeconds: 15, audited: false);
        if (!res.Ok) throw new ApiException(502, res.Error ?? "The PC could not list its programs.");
        return JsonSerializer.Deserialize<ProcessRow[]>(res.Output ?? "[]") ?? Array.Empty<ProcessRow>();
    }

    public async Task KillAsync(long pcId, StaffUser by, KillReq r)
    {
        if (r.Pid <= 4 || ProcessRules.IsProtected(r.Name) || (r.Name ?? "").Length > 64) throw new ApiException(400, "That program is protected and cannot be closed from here.");
        var res = await commands.SendAsync(pcId, CommandTypes.KillProcess, JsonSerializer.Serialize(new KillRequest(r.Pid, r.Name!)), by.Id);
        if (!res.Ok) throw new ApiException(502, res.Error ?? "Could not close the program.");
    }

    /// <summary>Runs a command on a client PC as SYSTEM. This is full control of that PC, so every gate below is deliberate.</summary>
    public async Task<object> ExecAsync(long pcId, StaffUser by, ExecReq r)
    {
        if (by.Role != "owner") throw new ApiException(403, "Only the owner can run commands on a PC.");
        if (settings.GetInt("remote_shell_enabled", 0) == 0) throw new ApiException(403, "Running commands is turned off. The owner can turn it on in Settings.");
        var shell = (r.Shell ?? "").ToLowerInvariant();
        if (shell is not ("cmd" or "powershell")) throw new ApiException(400, "Choose Command Prompt or PowerShell.");
        var script = (r.Script ?? "").Trim();
        if (script.Length is < 1 or > 3000 || script.Contains('\0')) throw new ApiException(400, "The command must be 1 to 3000 characters.");
        if (!auth.ConfirmPassword(by.Id, r.Password)) throw new ApiException(403, "Wrong password.");

        var timeout = Math.Clamp(r.TimeoutSeconds ?? settings.GetInt("shell_timeout_seconds", 30), 5, 120);
        var res = await commands.SendAsync(pcId, shell == "cmd" ? CommandTypes.ExecCmd : CommandTypes.ExecPs,
            JsonSerializer.Serialize(new ExecRequest(script, timeout)), by.Id, waitSeconds: timeout + 10);
        return new { ok = res.Ok, exitCode = res.ExitCode, output = res.Output ?? "", error = res.Error };
    }

    /// <summary>Wake-on-LAN: needs the feature enabled in the PC's BIOS and network card, and the PC on the same network.</summary>
    public async Task WakeAsync(long pcId, StaffUser by)
    {
        if (!reg.Exists(pcId)) throw new ApiException(404, "PC not found.");
        var macs = new List<string>();
        using (var c = db.Open())
        {
            var m = c.Scalar<string>("SELECT mac FROM pcs WHERE id=$i", ("$i", pcId));
            if (m is not null) macs.Add(m);
        }
        if (telemetry.GetInfo(pcId)?.info.Nics is { } nics) macs.AddRange(nics.Select(n => n.Mac));
        var packets = macs.Select(WolPacket.Build).Where(p => p is not null).Select(p => p!).DistinctBy(p => Convert.ToHexString(p)).ToList();
        if (packets.Count == 0) throw new ApiException(400, "No network address (MAC) is known for this PC yet. It is learned the first time the PC connects.");

        using var udp = new UdpClient { EnableBroadcast = true };
        var targets = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up))
            foreach (var ua in nic.GetIPProperties().UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && u.IPv4Mask is not null))
                targets.Add(DiscoveryProtocol.DirectedBroadcast(ua.Address, ua.IPv4Mask));
        foreach (var p in packets)
            foreach (var t in targets)
                try { await udp.SendAsync(p, p.Length, new IPEndPoint(t, 9)); } catch (SocketException) { }
        audit.Write(by.Id, pcId, "pc.wake", $"{packets.Count} address(es)");
    }
}
