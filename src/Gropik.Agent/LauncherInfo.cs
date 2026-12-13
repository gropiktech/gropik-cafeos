using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Gropik.Agent;

public static class LauncherInfo
{
    public static readonly string Path = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "Launcher", "GropikLauncher.exe"));
}

/// <summary>
/// Only our own Launcher may talk to the agent's pipes. The check compares the connecting program's file with the installed
/// Launcher (Program Files is writable by administrators only). Without this, any program a customer runs could read staff
/// keystrokes during remote control, or feed fake screens and PIN guesses to the agent.
/// </summary>
static class PipePeer
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

    public static bool IsLauncher(NamedPipeServerStream pipe)
    {
        try
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid)) return false;
            using var p = Process.GetProcessById((int)pid);
            var path = p.MainModule?.FileName;
            return path is not null && string.Equals(System.IO.Path.GetFullPath(path), LauncherInfo.Path, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}
