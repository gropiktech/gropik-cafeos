using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Gropik.Core;

namespace Gropik.Launcher;

/// <summary>Sends one staff-unlock request to the agent and waits for the answer. The agent forwards it to the server.</summary>
static class AgentClient
{
    public static async Task<MaintenanceResult> RequestMaintenanceAsync(string username, string pin, string reason)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", "GropikLauncherCmd", PipeDirection.InOut);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await pipe.ConnectAsync(3000, cts.Token);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            using var reader = new StreamReader(pipe);
            await writer.WriteLineAsync(JsonSerializer.Serialize(new MaintenanceRequest(username, pin, reason), PipeJson.Options));
            var line = await reader.ReadLineAsync(cts.Token);
            return (line is null ? null : JsonSerializer.Deserialize<MaintenanceResult>(line, PipeJson.Options))
                   ?? new MaintenanceResult(false, "No answer from the Gropik service.", null);
        }
        catch (Exception) { return new MaintenanceResult(false, "Could not reach the Gropik service on this PC.", null); }
    }
}
