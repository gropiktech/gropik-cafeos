using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Gropik.Core;

namespace Gropik.Agent;

/// <summary>Process list and kill. Windows itself and this system are protected, and a process id is only honoured if the name still matches.</summary>
static class ProcessTools
{
    public static async Task<string> ListJsonAsync()
    {
        var cores = Environment.ProcessorCount;
        var before = new List<(Process p, TimeSpan cpu)>();
        foreach (var p in Process.GetProcesses())
        {
            try { before.Add((p, p.TotalProcessorTime)); } catch { before.Add((p, TimeSpan.Zero)); }
        }
        var t0 = Stopwatch.GetTimestamp();
        await Task.Delay(700);
        var secs = Stopwatch.GetElapsedTime(t0).TotalSeconds;

        var rows = new List<ProcessRow>();
        foreach (var (p, cpu0) in before)
        {
            try
            {
                if (p.Id == 0 || p.HasExited) continue;
                var pct = (p.TotalProcessorTime - cpu0).TotalSeconds / (secs * cores) * 100;
                string? title = null;
                try { title = string.IsNullOrWhiteSpace(p.MainWindowTitle) ? null : p.MainWindowTitle; } catch { }
                rows.Add(new ProcessRow(p.Id, p.ProcessName, Math.Round(Math.Clamp(pct, 0, 100), 1), p.WorkingSet64, p.SessionId, title));
            }
            catch { /* process ended or is not readable */ }
            finally { p.Dispose(); }
        }
        return JsonSerializer.Serialize(rows.OrderByDescending(r => r.CpuPercent).ThenByDescending(r => r.MemoryBytes).Take(80));
    }

    public static (bool ok, string? error) Kill(KillRequest r)
    {
        if (r.Pid <= 4 || ProcessRules.IsProtected(r.Name)) return (false, "This program is protected.");
        try
        {
            using var p = Process.GetProcessById(r.Pid);
            if (!string.Equals(p.ProcessName, r.Name, StringComparison.OrdinalIgnoreCase)) return (false, "That id now belongs to a different program. Refresh the list.");
            if (ProcessRules.IsProtected(p.ProcessName)) return (false, "This program is protected.");
            p.Kill(entireProcessTree: true);
            return (true, null);
        }
        catch (ArgumentException) { return (false, "The program has already ended."); }
        catch (Exception ex) { return (false, ex.Message); }
    }
}

/// <summary>
/// Runs one command (cmd or PowerShell) as the agent's account (SYSTEM) with a time limit and a size limit, then returns the output.
/// Not interactive: nothing can be typed into it afterwards. Whoever may send this has full control of the PC.
/// </summary>
static class ShellRunner
{
    const int MaxOutput = 64 * 1024;

    public static async Task<CommandResultMsg> RunAsync(Guid id, bool powershell, string? arg)
    {
        ExecRequest? req = null;
        try { req = JsonSerializer.Deserialize<ExecRequest>(arg ?? ""); } catch (JsonException) { }
        if (req is null || string.IsNullOrWhiteSpace(req.Script) || req.Script.Length > 3000 || req.Script.Contains('\0')) return new(id, false, "Invalid command.");
        var timeout = Math.Clamp(req.TimeoutSeconds, 5, 120);

        var psi = new ProcessStartInfo
        {
            FileName = powershell ? "powershell.exe" : "cmd.exe",
            Arguments = powershell
                ? $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {Convert.ToBase64String(Encoding.Unicode.GetBytes(req.Script))}"
                : $"/d /s /c \"{req.Script}\"",
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };

        var output = new StringBuilder(); var truncated = false;
        void Add(string? line) { if (line is null) return; lock (output) { if (output.Length + line.Length > MaxOutput) { truncated = true; return; } output.AppendLine(line); } }

        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => Add(e.Data);
        p.ErrorDataReceived += (_, e) => Add(e.Data);
        try { p.Start(); } catch (Exception ex) { return new(id, false, "Could not start: " + ex.Message); }
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        p.StandardInput.Close();                                         // nothing will ever be typed: stops programs that wait for input

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
        var timedOut = false;
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { timedOut = true; try { p.Kill(entireProcessTree: true); } catch { } }
        p.WaitForExit();                                                 // lets the output readers finish

        string text; lock (output) text = output.ToString();
        if (truncated) text += "\n[output cut at 64 KB]";
        if (timedOut) return new(id, false, $"Stopped: it did not finish within {timeout} seconds.", text, null);
        return new(id, p.ExitCode == 0, p.ExitCode == 0 ? null : $"Exit code {p.ExitCode}", text, p.ExitCode);
    }
}
