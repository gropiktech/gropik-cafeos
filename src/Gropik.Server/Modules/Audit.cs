using System.Security.Cryptography;
using System.Text;

namespace Gropik.Server;

/// <summary>Append-only audit log. Each row hashes the previous row, so edits or deletions are detectable.</summary>
public sealed class Audit(Db db)
{
    public void Write(long? staffId, long? pcId, string action, string? detail = null) =>
        db.Tx(c =>
        {
            var prev = c.Scalar<string>("SELECT hash FROM audit_log ORDER BY id DESC LIMIT 1") ?? "";
            var at = Db.Iso(DateTimeOffset.UtcNow);
            var h = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{prev}|{at}|{staffId}|{pcId}|{action}|{detail}")));
            c.Exec("INSERT INTO audit_log(at,staff_id,pc_id,action,detail,prev_hash,hash) VALUES($a,$s,$p,$x,$d,$ph,$h)",
                ("$a", at), ("$s", staffId), ("$p", pcId), ("$x", action), ("$d", detail), ("$ph", prev), ("$h", h));
            return 0;
        });

    public object List(int limit)
    {
        using var c = db.Open();
        return c.Query(
            @"SELECT a.id,a.at,COALESCE(s.display_name,'system'),COALESCE(p.name,''),a.action,COALESCE(a.detail,'')
              FROM audit_log a LEFT JOIN staff s ON s.id=a.staff_id LEFT JOIN pcs p ON p.id=a.pc_id
              ORDER BY a.id DESC LIMIT $l",
            r => new { id = r.GetInt64(0), at = r.GetString(1), staff = r.GetString(2), pc = r.GetString(3), action = r.GetString(4), detail = r.GetString(5) },
            ("$l", Math.Clamp(limit, 1, 1000)));
    }

    /// <summary>Returns true if the whole chain verifies.</summary>
    public bool VerifyChain()
    {
        using var c = db.Open();
        var rows = c.Query("SELECT at,staff_id,pc_id,action,detail,prev_hash,hash FROM audit_log ORDER BY id",
            r => (at: r.GetString(0), s: r.IsDBNull(1) ? null : r.GetInt64(1).ToString(), p: r.IsDBNull(2) ? null : r.GetInt64(2).ToString(),
                  a: r.GetString(3), d: r.IsDBNull(4) ? null : r.GetString(4), prev: r.GetString(5), hash: r.GetString(6)));
        var prev = "";
        foreach (var x in rows)
        {
            var h = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{prev}|{x.at}|{x.s}|{x.p}|{x.a}|{x.d}")));
            if (x.prev != prev || x.hash != h) return false;
            prev = x.hash;
        }
        return true;
    }
}
