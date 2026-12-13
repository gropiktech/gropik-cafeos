using System.Text.Json;
using Gropik.Core;
using Microsoft.AspNetCore.SignalR;

namespace Gropik.Server;

public sealed record CommandReq(string Type, string? Arg);

public sealed class CommandDispatcher(IHubContext<AgentHub> hub, PcRegistry reg, Audit audit)
{
    /// <summary>Sends a signed, short-lived command and waits for the agent's result.</summary>
    public async Task<CommandResultMsg> SendAsync(long pcId, string type, string? arg, long? staffId, int waitSeconds = 10, bool audited = true)
    {
        if (!CommandTypes.All.Contains(type)) throw new ApiException(400, "Unknown command.");
        if (type == CommandTypes.Message && string.IsNullOrWhiteSpace(arg)) throw new ApiException(400, "Message text is required.");
        var limit = type is CommandTypes.ExecCmd or CommandTypes.ExecPs ? 4000 : 300;
        if (arg is { } a && a.Length > limit) throw new ApiException(400, $"Too long ({limit} characters at most).");
        var conn = reg.ConnectionOf(pcId) ?? throw new ApiException(409, "PC is offline.");
        var secret = reg.SigningSecret(pcId) ?? throw new ApiException(404, "PC not found.");

        var now = DateTimeOffset.UtcNow;
        var cmd = new CommandMsg(Guid.NewGuid(), type, arg, now, now.AddSeconds(Math.Max(30, waitSeconds + 10)), "");
        cmd = cmd with { Signature = CommandSigner.Sign(secret, cmd) };

        var tcs = reg.ExpectResult(cmd.Id);
        try
        {
            await hub.Clients.Client(conn).SendAsync("Command", cmd);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(waitSeconds)));
            var res = done == tcs.Task ? tcs.Task.Result : new CommandResultMsg(cmd.Id, false, "No response from PC (timed out).");
            if (audited) audit.Write(staffId, pcId, $"command.{type}", Detail(type, arg, res));
            return res;
        }
        finally { reg.Forget(cmd.Id); }
    }

    /// <summary>The audit log records what was asked and how it ended. Command output is never stored.</summary>
    static string? Detail(string type, string? arg, CommandResultMsg res)
    {
        if (type is CommandTypes.ExecCmd or CommandTypes.ExecPs)
        {
            string script = arg ?? "";
            try { script = JsonSerializer.Deserialize<ExecRequest>(arg ?? "")?.Script ?? script; } catch (JsonException) { }
            if (script.Length > 400) script = script[..400] + "...";
            return $"{(type == CommandTypes.ExecCmd ? "cmd" : "powershell")}: {script} => {(res.ExitCode is { } e ? $"exit {e}" : $"FAILED: {res.Error}")}";
        }
        return res.Ok ? arg : $"FAILED: {res.Error}";
    }

    /// <summary>Best effort, used by the timer engine. Never throws.</summary>
    public async Task TrySendAsync(long pcId, string type, long? staffId)
    {
        try { await SendAsync(pcId, type, null, staffId); } catch { /* offline PCs lock themselves from the last sync */ }
    }
}
