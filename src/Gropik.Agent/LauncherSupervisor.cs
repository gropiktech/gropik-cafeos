using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Gropik.Agent;

/// <summary>
/// Watchdog: keeps GropikLauncher.exe running inside the logged-in user's desktop. The agent is a SYSTEM service
/// (session 0) and cannot show windows itself, so it starts the Launcher in the active console session.
/// A Run-key entry (installed by setup.ps1) starts it at logon; this restarts it if a user kills it.
/// </summary>
public sealed class LauncherSupervisor(ILogger<LauncherSupervisor> log) : BackgroundService
{
    static readonly string LauncherPath = LauncherInfo.Path;
    DateTime _lastStart = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!File.Exists(LauncherPath)) log.LogWarning("Launcher not found at {Path}. Lock screen will not appear.", LauncherPath);
        while (!ct.IsCancellationRequested)
        {
            try { Check(); } catch (Exception ex) { log.LogError(ex, "Launcher supervisor error"); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { break; }
        }
    }

    void Check()
    {
        if (!File.Exists(LauncherPath) || DateTime.UtcNow - _lastStart < TimeSpan.FromSeconds(15)) return;
        var session = Native.WTSGetActiveConsoleSessionId();
        if (session == 0xFFFFFFFF) return;
        if (Process.GetProcessesByName("GropikLauncher").Any(p => p.SessionId == (int)session)) return;

        if (!Native.WTSQueryUserToken(session, out var token)) return;   // nobody is logged in yet
        IntPtr env = IntPtr.Zero;
        try
        {
            Native.CreateEnvironmentBlock(out env, token, false);
            var si = new Native.STARTUPINFO { cb = Marshal.SizeOf<Native.STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            _lastStart = DateTime.UtcNow;
            if (!Native.CreateProcessAsUserW(token, null, $"\"{LauncherPath}\"", IntPtr.Zero, IntPtr.Zero, false,
                    Native.CREATE_UNICODE_ENVIRONMENT, env, Path.GetDirectoryName(LauncherPath), ref si, out var pi))
            { log.LogWarning("Could not start Launcher (Win32 error {Err}).", Marshal.GetLastWin32Error()); return; }
            Native.CloseHandle(pi.hProcess); Native.CloseHandle(pi.hThread);
            log.LogInformation("Started Launcher in session {S}.", session);
        }
        finally { if (env != IntPtr.Zero) Native.DestroyEnvironmentBlock(env); Native.CloseHandle(token); }
    }
}
