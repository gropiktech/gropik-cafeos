namespace Gropik.Server;

public sealed class SettingsService(Db db, Audit audit)
{
    public static readonly string[] Keys = { "free_minutes", "grace_minutes", "warn_minutes", "maintenance_minutes", "pin_min_length", "outage_auto_resume", "outage_max_credit_minutes", "staff_view_reports", "remote_shell_enabled", "shell_timeout_seconds",
        "offline_free_use", "offline_free_use_minutes", "offline_needs_network", "offline_return_seconds" };

    public static readonly string[] TextKeys = { "currency_symbol" };

    public string GetText(string key, string fallback)
    {
        using var c = db.Open();
        return c.Scalar<string>("SELECT value FROM settings WHERE key=$k", ("$k", key)) ?? fallback;
    }

    /// <summary>One entry point for the settings endpoint: text settings are validated as text, the rest as numbers.</summary>
    public void SetAny(StaffUser by, string key, string value)
    {
        if (TextKeys.Contains(key))
        {
            value = (value ?? "").Trim();
            if (value.Length is < 1 or > 4) throw new ApiException(400, "The currency symbol must be 1 to 4 characters.");
            var old = GetText(key, "");
            db.Tx(c => c.Exec("UPDATE settings SET value=$v,version=version+1,updated_at=$t WHERE key=$k", ("$v", value), ("$t", Db.Iso(DateTimeOffset.UtcNow)), ("$k", key)));
            audit.Write(by.Id, null, "settings.changed", $"{key}: {old} -> {value}");
            return;
        }
        if (!int.TryParse(value, out var n)) throw new ApiException(400, "The value must be a whole number.");
        Set(by, key, n);
    }

    public int GetInt(string key, int fallback)
    {
        using var c = db.Open();
        var v = c.Scalar<string>("SELECT value FROM settings WHERE key=$k", ("$k", key));
        return int.TryParse(v, out var n) ? n : fallback;
    }

    public object All()
    {
        using var c = db.Open();
        return c.Query("SELECT key,value,version FROM settings ORDER BY key",
            r => new { key = r.GetString(0), value = r.GetString(1), version = r.GetInt32(2) });
    }

    public void Set(StaffUser by, string key, int value)
    {
        if (!Keys.Contains(key)) throw new ApiException(400, "Unknown setting.");
        if (value < 0 || value > 1440) throw new ApiException(400, "Value must be between 0 and 1440.");
        var old = GetInt(key, -1);
        db.Tx(c => c.Exec("UPDATE settings SET value=$v,version=version+1,updated_at=$t WHERE key=$k",
            ("$v", value.ToString()), ("$t", Db.Iso(DateTimeOffset.UtcNow)), ("$k", key)));
        audit.Write(by.Id, null, "settings.changed", $"{key}: {old} -> {value}");
    }
}
