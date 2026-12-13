using System.Text.Json;

namespace Gropik.Core;

public sealed record DiskInfo(string Name, long TotalBytes, long FreeBytes);
public sealed record NicInfo(string Name, string Ip, string Mac, long SpeedMbps);

/// <summary>Hardware and system details. Sent when the agent connects and every 30 minutes; the server keeps the last copy even while the PC is off.</summary>
public sealed record SystemInfoMsg(string MachineName, string Os, string Cpu, int Cores, long RamBytes, string Gpu, long GpuBytes,
    DiskInfo[] Disks, NicInfo[] Nics, DateTimeOffset BootTime, string AgentVersion);

/// <summary>Live numbers, every 5 seconds. Not stored: they are only meaningful now.</summary>
public sealed record LiveMsg(double CpuPercent, double RamPercent, long RamUsedBytes, double NetDownKbps, double NetUpKbps,
    int Processes, string? User, long UptimeSeconds, double SystemDiskFreePercent);

public sealed record ProcessRow(int Pid, string Name, double CpuPercent, long MemoryBytes, int SessionId, string? Title);
public sealed record ExecRequest(string Script, int TimeoutSeconds);
public sealed record KillRequest(int Pid, string Name);

public static class ProcessRules
{
    static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsm", "dwm", "fontdrvhost",
        "memory compression", "gropikagent", "gropiklauncher", "gropikserver",
    };

    /// <summary>Programs that must never be killed from the dashboard: Windows itself, and this system.</summary>
    public static bool IsProtected(string? name) => string.IsNullOrWhiteSpace(name) || Protected.Contains(name.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Everything an agent sends is untrusted text and numbers: bounded and cleaned before it is stored or shown.</summary>
public static class TelemetryRules
{
    static string S(string? v, int max) { var t = new string((v ?? "").Where(c => !char.IsControl(c)).ToArray()); return t.Length > max ? t[..max] : t; }
    static double P(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : Math.Clamp(v, 0, 100);
    static double N(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0 : Math.Max(0, v);

    public static SystemInfoMsg Clean(SystemInfoMsg i) => i with
    {
        MachineName = S(i.MachineName, 60), Os = S(i.Os, 100), Cpu = S(i.Cpu, 100), Cores = Math.Clamp(i.Cores, 0, 1024),
        RamBytes = Math.Max(0, i.RamBytes), Gpu = S(i.Gpu, 100), GpuBytes = Math.Max(0, i.GpuBytes), AgentVersion = S(i.AgentVersion, 20),
        Disks = (i.Disks ?? Array.Empty<DiskInfo>()).Take(16).Select(d => new DiskInfo(S(d.Name, 20), Math.Max(0, d.TotalBytes), Math.Clamp(d.FreeBytes, 0, Math.Max(0, d.TotalBytes)))).ToArray(),
        Nics = (i.Nics ?? Array.Empty<NicInfo>()).Take(16).Select(n => new NicInfo(S(n.Name, 60), S(n.Ip, 45), S(n.Mac, 17), Math.Max(0, n.SpeedMbps))).ToArray(),
    };

    public static LiveMsg Clean(LiveMsg l) => l with
    {
        CpuPercent = P(l.CpuPercent), RamPercent = P(l.RamPercent), RamUsedBytes = Math.Max(0, l.RamUsedBytes), NetDownKbps = N(l.NetDownKbps), NetUpKbps = N(l.NetUpKbps),
        Processes = Math.Clamp(l.Processes, 0, 100000), User = l.User is null ? null : S(l.User, 60), UptimeSeconds = Math.Max(0, l.UptimeSeconds), SystemDiskFreePercent = P(l.SystemDiskFreePercent),
    };
}

/// <summary>Wake-on-LAN "magic packet": 6 bytes of FF, then the MAC address 16 times. Null if the address is not a valid MAC.</summary>
public static class WolPacket
{
    public static byte[]? Build(string? mac)
    {
        var hex = new string((mac ?? "").Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) return null;
        var m = Convert.FromHexString(hex);
        var p = new byte[102];
        for (var i = 0; i < 6; i++) p[i] = 0xFF;
        for (var r = 0; r < 16; r++) Array.Copy(m, 0, p, 6 + r * 6, 6);
        return p;
    }
}
