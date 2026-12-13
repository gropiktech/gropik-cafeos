using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Gropik.Core;

namespace Gropik.Server;

public sealed record PairReq(string Code, string Name, string? Mac);

/// <summary>PC enrollment, agent authentication, and which agents are connected right now.</summary>
public sealed class PcRegistry(Db db, Audit audit, SessionStore sessions, MaintenanceStore maintenance, PcTelemetry telemetry)
{
    readonly ConcurrentDictionary<long, string> _online = new();
    readonly ConcurrentDictionary<long, byte> _ready = new();     // connected AND said hello (outage credit already decided)
    readonly ConcurrentDictionary<Guid, TaskCompletionSource<CommandResultMsg>> _pending = new();
    readonly object _rl = new();
    readonly Queue<DateTimeOffset> _pairAttempts = new();

    static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    public object CreatePairingCode(StaffUser by)
    {
        var code = $"{RandomNumberGenerator.GetInt32(10000):D4}-{RandomNumberGenerator.GetInt32(10000):D4}";
        var exp = DateTimeOffset.UtcNow.AddMinutes(10);
        using var c = db.Open();
        c.Exec("DELETE FROM pairing_codes WHERE expires_at < $n OR used=1", ("$n", Db.Iso(DateTimeOffset.UtcNow)));
        c.Exec("INSERT INTO pairing_codes(code,expires_at) VALUES($c,$e)", ("$c", code), ("$e", Db.Iso(exp)));
        audit.Write(by.Id, null, "pc.pairing_code_created");
        return new { code, expiresAt = exp };
    }

    public object Pair(PairReq r)
    {
        var name = (r.Name ?? "").Trim();
        if (name.Length is < 1 or > 40)
        {
            RejectPairAttempt();
            throw new ApiException(400, "PC name must be 1 to 40 characters.");
        }

        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var id = db.Tx(c =>
        {
            var ok = c.Exec("UPDATE pairing_codes SET used=1 WHERE code=$c AND used=0 AND expires_at > $n",
                ("$c", (r.Code ?? "").Trim()), ("$n", Db.Iso(DateTimeOffset.UtcNow)));
            if (ok == 0)
            {
                RejectPairAttempt();
                throw new ApiException(400, "Invalid or expired pairing code.");
            }
            if (c.Scalar<long>("SELECT COUNT(*) FROM pcs WHERE name=$n", ("$n", name)) > 0)
            {
                RejectPairAttempt();
                throw new ApiException(409, "A PC with this name already exists.");
            }
            c.Exec("INSERT INTO pcs(name,key_hash,mac,paired_at) VALUES($n,$k,$m,$t)",
                ("$n", name), ("$k", Sha(key)), ("$m", r.Mac), ("$t", Db.Iso(DateTimeOffset.UtcNow)));
            return c.Scalar<long>("SELECT last_insert_rowid()");
        });
        audit.Write(null, id, "pc.paired", name);
        return new { pcId = id, key };
    }

    void RejectPairAttempt()
    {
        lock (_rl)
        {
            var now = DateTimeOffset.UtcNow;
            while (_pairAttempts.Count > 0 && now - _pairAttempts.Peek() > TimeSpan.FromMinutes(1)) _pairAttempts.Dequeue();
            if (_pairAttempts.Count >= 10) throw new ApiException(429, "Too many pairing attempts. Wait a minute.");
            _pairAttempts.Enqueue(now);
        }
    }

    /// <summary>Agent token format: "pcId:key".</summary>
    public bool TryAuthenticate(string token, out long pcId)
    {
        pcId = 0;
        var i = token.IndexOf(':');
        if (i < 1 || !long.TryParse(token[..i], out var id)) return false;
        using var c = db.Open();
        var stored = c.Scalar<string>("SELECT key_hash FROM pcs WHERE id=$i", ("$i", id));
        if (stored is null) return false;
        var ok = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(stored), Encoding.ASCII.GetBytes(Sha(token[(i + 1)..])));
        if (ok) pcId = id;
        return ok;
    }

    public byte[]? SigningSecret(long pcId)
    {
        using var c = db.Open();
        var h = c.Scalar<string>("SELECT key_hash FROM pcs WHERE id=$i", ("$i", pcId));
        return h is null ? null : Convert.FromHexString(h);
    }

    public bool Exists(long pcId) { using var c = db.Open(); return c.Scalar<long>("SELECT COUNT(*) FROM pcs WHERE id=$i", ("$i", pcId)) > 0; }
    public string? ConnectionOf(long pcId) => _online.TryGetValue(pcId, out var cid) ? cid : null;
    public void SetOnline(long pcId, string conn) { _online[pcId] = conn; Touch(pcId); }
    public void SetOffline(long pcId, string conn)
    {
        _online.TryRemove(new KeyValuePair<long, string>(pcId, conn));
        if (!_online.ContainsKey(pcId)) _ready.TryRemove(pcId, out _);
        Touch(pcId);
    }

    public bool IsReady(long pcId) => _ready.ContainsKey(pcId);
    public List<long> OnlinePcIds() => _online.Keys.ToList();
    public void MarkReady(long pcId) => _ready[pcId] = 0;

    public (DateTimeOffset? lastHeartbeat, string? runId) HeartbeatState(long pcId)
    {
        using var c = db.Open();
        var r = c.Query("SELECT last_heartbeat,run_id FROM pcs WHERE id=$i",
            x => (hb: x.IsDBNull(0) ? (DateTimeOffset?)null : Db.Parse(x.GetString(0)), run: x.IsDBNull(1) ? null : x.GetString(1)), ("$i", pcId)).FirstOrDefault();
        return (r.hb, r.run);
    }

    /// <summary>The time of the last sign of life, and which run of the agent it came from.</summary>
    public void RecordAlive(long pcId, string? runId)
    {
        var t = Db.Iso(DateTimeOffset.UtcNow);
        using var c = db.Open();
        if (runId is null) c.Exec("UPDATE pcs SET last_heartbeat=$t,last_seen=$t WHERE id=$i", ("$t", t), ("$i", pcId));
        else c.Exec("UPDATE pcs SET last_heartbeat=$t,last_seen=$t,run_id=$r WHERE id=$i", ("$t", t), ("$r", runId), ("$i", pcId));
    }

    public void Touch(long pcId)
    {
        using var c = db.Open();
        c.Exec("UPDATE pcs SET last_seen=$t WHERE id=$i", ("$t", Db.Iso(DateTimeOffset.UtcNow)), ("$i", pcId));
    }

    public TaskCompletionSource<CommandResultMsg> ExpectResult(Guid id)
    {
        var tcs = new TaskCompletionSource<CommandResultMsg>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        return tcs;
    }
    public void Forget(Guid id) => _pending.TryRemove(id, out _);
    public void CompleteResult(CommandResultMsg r) { if (_pending.TryRemove(r.Id, out var t)) t.TrySetResult(r); }

    public object List()
    {
        using var c = db.Open();
        var pcs = c.Query("SELECT id,name,last_seen FROM pcs ORDER BY name",
            r => (id: r.GetInt64(0), name: r.GetString(1), seen: r.IsDBNull(2) ? null : r.GetString(2)));
        var now = DateTimeOffset.UtcNow;
        return pcs.Select(p =>
        {
            var rec = sessions.LoadOpen(p.id);
            var snap = rec is null ? null : SessionEngine.Evaluate(rec, now);
            var mnt = maintenance.LoadOpen(p.id);
            var live = telemetry.GetLive(p.id, TimeSpan.FromSeconds(30));
            return new
            {
                id = p.id, name = p.name, online = _online.ContainsKey(p.id), lastSeen = p.seen,
                live = live is null ? null : new { cpu = live.Value.live.CpuPercent, ram = live.Value.live.RamPercent, user = live.Value.live.User },
                maintenance = mnt is null ? null : new { reason = mnt.Reason, staff = mnt.StaffName, endsAt = mnt.EndsAt, remainingSeconds = (long)Math.Max(0, (mnt.EndsAt - now).TotalSeconds) },
                session = snap is null ? null : new
                {
                    id = snap.SessionId, mode = rec!.Mode, phase = snap.Phase, pauseReason = rec.Pauses.LastOrDefault(p => p.To is null)?.Reason, planName = rec.PlanName, amountMinor = SessionPricing.Amount(rec, snap),
                    elapsedSeconds = (long)snap.Elapsed.TotalSeconds,
                    remainingSeconds = snap.Remaining is null ? (long?)null : (long)snap.Remaining.Value.TotalSeconds,
                    activeEndsAt = snap.ActiveEndsAt, graceEndsAt = snap.GraceEndsAt
                }
            };
        }).ToList();
    }
}
