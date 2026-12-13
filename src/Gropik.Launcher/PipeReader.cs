using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Gropik.Core;

namespace Gropik.Launcher;

/// <summary>Listens to the agent's pipe and reconnects forever. Never writes anything back.</summary>
sealed class PipeReader
{
    public event Action<PipeMsg>? Received;
    public event Action<bool>? ConnectionChanged;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var c = new NamedPipeClientStream(".", "GropikLauncher", PipeDirection.In);
                await c.ConnectAsync(2000, ct);
                ConnectionChanged?.Invoke(true);
                using var r = new StreamReader(c);
                string? line;
                while ((line = await r.ReadLineAsync(ct)) is not null)
                {
                    PipeMsg? m = null;
                    try { m = JsonSerializer.Deserialize<PipeMsg>(line, PipeJson.Options); } catch (JsonException) { }
                    if (m is not null) Received?.Invoke(m);
                }
            }
            catch (OperationCanceledException) { break; }
            catch { /* agent not up yet: retry */ }
            ConnectionChanged?.Invoke(false);
            try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
        }
    }
}
