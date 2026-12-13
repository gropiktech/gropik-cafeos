using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Gropik.Core;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Win32;

namespace Gropik.Agent;

/// <summary>Reads hardware and live numbers using plain Windows calls and the registry: no WMI, no extra packages.</summary>
static class Probe
{
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WTSQuerySessionInformationW(IntPtr server, uint session, int infoClass, out IntPtr buffer, out uint bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);
    [DllImport("wtsapi32.dll", SetLastError = true)] public static extern bool WTSLogoffSession(IntPtr server, uint session, bool wait);

    public static (long total, long used, double percent) Memory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return (0, 0, 0);
        var total = (long)m.ullTotalPhys; var used = total - (long)m.ullAvailPhys;
        return (total, used, total > 0 ? used * 100.0 / total : 0);
    }

    /// <summary>The Windows account signed in at the keyboard right now (null at the sign-in screen).</summary>
    public static string? ConsoleUser()
    {
        var session = Native.WTSGetActiveConsoleSessionId();
        if (session == 0xFFFFFFFF) return null;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, session, 5 /* WTSUserName */, out var buf, out _)) return null;
        try { var name = Marshal.PtrToStringUni(buf); return string.IsNullOrWhiteSpace(name) ? null : name; }
        finally { WTSFreeMemory(buf); }
    }

    /// <summary>True if a real network adapter is connected with a usable address. A pulled cable makes this false, a dead server does not.</summary>
    public static bool NetworkUp() => NetworkInterface.GetAllNetworkInterfaces().Any(n =>
        n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
        && n.GetIPProperties().UnicastAddresses.Any(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !u.Address.ToString().StartsWith("169.254.")));

    static string? Reg(string subKey, string name) => Registry.LocalMachine.OpenSubKey(subKey)?.GetValue(name)?.ToString();

    static string OsName()
    {
        const string k = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var product = Reg(k, "ProductName") ?? "Windows";
        var build = Reg(k, "CurrentBuild") ?? "";
        if (int.TryParse(build, out var b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");   // the registry still says "Windows 10" on Windows 11
        var ver = Reg(k, "DisplayVersion"); var ubr = Reg(k, "UBR");
        return $"{product}{(ver is null ? "" : " " + ver)} (build {build}{(ubr is null ? "" : "." + ubr)})";
    }

    static (string name, long bytes) Gpu()
    {
        string best = ""; long bestBytes = -1;
        using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        if (cls is null) return ("", 0);
        foreach (var sub in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
        {
            using var k = cls.OpenSubKey(sub);
            var desc = k?.GetValue("DriverDesc")?.ToString();
            if (string.IsNullOrWhiteSpace(desc)) continue;
            var raw = k!.GetValue("HardwareInformation.qwMemorySize");
            long mem = raw is long l ? l : raw is byte[] bytes && bytes.Length >= 8 ? BitConverter.ToInt64(bytes, 0) : 0;
            if (mem > bestBytes) { best = desc; bestBytes = mem; }      // several adapters: show the one with the most memory
        }
        return (best, Math.Max(0, bestBytes));
    }

    static string Mac(PhysicalAddress a) => string.Join(":", a.GetAddressBytes().Select(x => x.ToString("X2")));

    public static SystemInfoMsg StaticInfo()
    {
        var cpu = Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")?.Trim() ?? "";
        var (gpu, gpuBytes) = Gpu();
        var disks = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => new DiskInfo(d.Name.TrimEnd('\\'), d.TotalSize, d.AvailableFreeSpace)).ToArray();
        var nics = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses.Where(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                .Select(u => new NicInfo(n.Name, u.Address.ToString(), Mac(n.GetPhysicalAddress()), n.Speed > 0 ? n.Speed / 1_000_000 : 0))).ToArray();
        return new SystemInfoMsg(Environment.MachineName, OsName(), cpu, Environment.ProcessorCount, Memory().total, gpu, gpuBytes, disks, nics,
            DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64), "0.1.0");
    }
}

/// <summary>Takes one reading each time it is called. CPU and network are measured against the previous reading.</summary>
sealed class LiveSampler
{
    long _idle, _kernel, _user, _rx, _tx; bool _have; DateTime _at = DateTime.UtcNow;

    public LiveMsg Sample()
    {
        double cpu = 0;
        if (Probe.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            if (_have) { var total = (kernel - _kernel) + (user - _user); if (total > 0) cpu = (1.0 - (double)(idle - _idle) / total) * 100; }   // kernel time includes idle time
            _idle = idle; _kernel = kernel; _user = user;
        }

        long rx = 0, tx = 0;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            try { var s = n.GetIPv4Statistics(); rx += s.BytesReceived; tx += s.BytesSent; } catch { }
        var now = DateTime.UtcNow; var secs = Math.Max(0.5, (now - _at).TotalSeconds);
        double down = _have ? Math.Max(0, (rx - _rx) * 8 / 1000.0 / secs) : 0, up = _have ? Math.Max(0, (tx - _tx) * 8 / 1000.0 / secs) : 0;
        _rx = rx; _tx = tx; _at = now; _have = true;

        var (_, used, ramPct) = Probe.Memory();
        double diskFree = 0;
        try { var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!); diskFree = d.TotalSize > 0 ? d.AvailableFreeSpace * 100.0 / d.TotalSize : 0; } catch { }
        var count = 0;
        foreach (var p in Process.GetProcesses()) { count++; p.Dispose(); }
        return new LiveMsg(Math.Round(cpu, 1), Math.Round(ramPct, 1), used, Math.Round(down, 1), Math.Round(up, 1), count, Probe.ConsoleUser(),
            Environment.TickCount64 / 1000, Math.Round(diskFree, 1));
    }
}

/// <summary>Sends hardware details when the agent connects (and every 30 minutes) and live numbers every 5 seconds.</summary>
public sealed class TelemetryWorker(ServerLink link, ILogger<TelemetryWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var sampler = new LiveSampler(); sampler.Sample();
        var sentEpoch = -1; var lastInfo = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(5000, ct); } catch (OperationCanceledException) { break; }
            var conn = link.Conn;
            if (conn is null || conn.State != Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Connected || link.HelloEpoch == 0) continue;   // wait for hello: the server ignores us before it
            try
            {
                var live = sampler.Sample();
                if (link.HelloEpoch != sentEpoch || DateTime.UtcNow - lastInfo > TimeSpan.FromMinutes(30))
                {
                    await conn.InvokeAsync("SystemInfo", Probe.StaticInfo(), ct);
                    sentEpoch = link.HelloEpoch; lastInfo = DateTime.UtcNow;
                }
                await conn.SendAsync("Live", live, ct);
            }
            catch (Exception ex) { log.LogDebug("Telemetry not sent: {Msg}", ex.Message); }
        }
    }
}
