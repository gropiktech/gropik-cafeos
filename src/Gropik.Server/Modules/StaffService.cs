using System.Text.RegularExpressions;
using Gropik.Core;

namespace Gropik.Server;

public sealed record NewStaffReq(string Username, string DisplayName, string Role, string Password, string? Pin);
public sealed record PinReq(string Pin);
public sealed record PasswordReq(string Password);
public sealed record ActiveReq(bool Active);

public sealed partial class StaffService(Db db, Audit audit, SettingsService settings, Auth auth)
{
    [GeneratedRegex("^[a-z0-9._-]{3,32}$")] private static partial Regex UserRx();

    public object List(StaffUser by)
    {
        using var c = db.Open();
        return c.Query("SELECT id,username,display_name,role,active,pin_hash IS NOT NULL FROM staff WHERE ($all=1 OR id=$me) ORDER BY username",
            r => new { id = r.GetInt64(0), username = r.GetString(1), displayName = r.GetString(2), role = r.GetString(3), active = r.GetInt32(4) == 1, hasPin = r.GetInt32(5) == 1 },
            ("$all", by.Role == "owner" ? 1 : 0), ("$me", by.Id));
    }

    static void CanChange(StaffUser by, long id) { if (by.Role != "owner" && by.Id != id) throw new ApiException(403, "You can only change your own account."); }
    void NeedPassword(string pw) { if ((pw ?? "").Length < 10) throw new ApiException(400, "Password must be at least 10 characters."); }
    void NeedPin(string pin)
    {
        var min = settings.GetInt("pin_min_length", 8);
        if (!PinRules.IsValid(pin, min)) throw new ApiException(400, $"PIN must be {min} to 12 digits and not an obvious pattern (like 123456 or 111111).");
    }
    string UserOf(long id) { using var c = db.Open(); return c.Scalar<string>("SELECT username FROM staff WHERE id=$i", ("$i", id)) ?? throw new ApiException(404, "Staff member not found."); }

    public long Create(StaffUser by, NewStaffReq r)
    {
        var user = (r.Username ?? "").Trim().ToLowerInvariant();
        if (!UserRx().IsMatch(user)) throw new ApiException(400, "Username: 3 to 32 characters, lowercase letters, digits, dot, dash or underscore.");
        var name = (r.DisplayName ?? "").Trim();
        if (name.Length is < 1 or > 40) throw new ApiException(400, "Display name must be 1 to 40 characters.");
        if (r.Role is not ("owner" or "staff")) throw new ApiException(400, "Role must be owner or staff.");
        NeedPassword(r.Password);
        if (!string.IsNullOrEmpty(r.Pin)) NeedPin(r.Pin);

        var id = db.Tx(c =>
        {
            if (c.Scalar<long>("SELECT COUNT(*) FROM staff WHERE username=$u", ("$u", user)) > 0) throw new ApiException(409, "That username is taken.");
            c.Exec("INSERT INTO staff(username,display_name,role,password_hash,pin_hash,created_at) VALUES($u,$n,$r,$p,$k,$t)",
                ("$u", user), ("$n", name), ("$r", r.Role), ("$p", Auth.Hash(r.Password)),
                ("$k", string.IsNullOrEmpty(r.Pin) ? null : Auth.Hash(r.Pin)), ("$t", Db.Iso(DateTimeOffset.UtcNow)));
            return c.Scalar<long>("SELECT last_insert_rowid()");
        });
        audit.Write(by.Id, null, "staff.created", $"{user} ({r.Role})");
        return id;
    }

    public void SetPin(StaffUser by, long id, string pin)
    {
        CanChange(by, id); NeedPin(pin);
        var user = UserOf(id);
        db.Tx(c => c.Exec("UPDATE staff SET pin_hash=$h WHERE id=$i", ("$h", Auth.Hash(pin)), ("$i", id)));
        audit.Write(by.Id, null, "staff.pin_set", user);
    }

    public void SetPassword(StaffUser by, long id, string password)
    {
        CanChange(by, id); NeedPassword(password);
        var user = UserOf(id);
        db.Tx(c => c.Exec("UPDATE staff SET password_hash=$h WHERE id=$i", ("$h", Auth.Hash(password)), ("$i", id)));
        auth.RevokeTokens(id);
        audit.Write(by.Id, null, "staff.password_set", user);
    }

    public void SetActive(StaffUser by, long id, bool active)
    {
        if (by.Role != "owner") throw new ApiException(403, "Owner access required.");
        if (by.Id == id && !active) throw new ApiException(400, "You cannot deactivate your own account.");
        var user = UserOf(id);
        db.Tx(c =>
        {
            c.Exec("UPDATE staff SET active=$a WHERE id=$i", ("$a", active ? 1 : 0), ("$i", id));
            if (c.Scalar<long>("SELECT COUNT(*) FROM staff WHERE role='owner' AND active=1") == 0) throw new ApiException(400, "At least one active owner is required.");
            return 0;
        });
        if (!active) auth.RevokeTokens(id);
        audit.Write(by.Id, null, active ? "staff.activated" : "staff.deactivated", user);
    }
}
