using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Net.Http.Json;
using System.Text.Json;
using Gropik.Core;
using Gropik.Server;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

[Collection("server")]
public class ServerTests(ServerFixture srv)
{
    static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();
    static JsonElement Pc(JsonElement list, long id) => list.EnumerateArray().First(p => p.GetProperty("id").GetInt64() == id);

    [Fact] public async Task Api_requires_sign_in_and_sends_security_headers()
    {
        var anon = srv.CreateClient();
        var r = await anon.GetAsync("/api/pcs");
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("frame-ancestors 'none'", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-store", r.Headers.GetValues("Cache-Control").Single());
    }

    [Fact] public async Task Wrong_password_is_refused_and_five_failures_lock_the_account()
    {
        var http = srv.CreateClient();
        _ = srv.Services;
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/auth/login", new { username = "lockme", password = "wrong" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.PostAsJsonAsync("/api/auth/login", new { username = "lockme", password = "wrong" })).StatusCode);
    }

    [Fact] public async Task Sign_out_revokes_the_token()
    {
        var http = await srv.SignedIn();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/pcs")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/pcs")).StatusCode);
    }

    [Fact] public async Task Pairing_code_works_once_and_bad_codes_fail()
    {
        var owner = await srv.SignedIn();
        var code = (await Json(await owner.PostAsync("/api/pairing-codes", null))).GetProperty("code").GetString();
        var anon = srv.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsJsonAsync("/api/agent/pair", new { code, name = "PC-ONCE" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/agent/pair", new { code, name = "PC-TWICE" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anon.PostAsJsonAsync("/api/agent/pair", new { code = "0000-0000", name = "PC-BAD" })).StatusCode);
    }

    [Fact] public async Task Successful_pairings_do_not_consume_the_failed_attempt_limit()
    {
        var owner = await srv.SignedIn();
        for (var i = 0; i < 12; i++)
        {
            var code = (await Json(await owner.PostAsync("/api/pairing-codes", null))).GetProperty("code").GetString();
            var response = await srv.CreateClient().PostAsJsonAsync("/api/agent/pair",
                new { code, name = "PAIR-RATE-" + Guid.NewGuid().ToString("N")[..8] });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact] public async Task Session_lifecycle_start_pause_resume_extend_end()
    {
        var owner = await srv.SignedIn();
        var id = await srv.PairPc(owner);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync($"/api/pcs/{id}/session", new { minutes = 60, freeMinutes = 5, graceMinutes = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/pcs/{id}/session", new { minutes = 30 })).StatusCode);   // one session per PC

        var s = Pc(await Json(await owner.GetAsync("/api/pcs")), id).GetProperty("session");
        Assert.Equal("Active", s.GetProperty("phase").GetString());
        Assert.InRange(s.GetProperty("remainingSeconds").GetInt64(), 64 * 60, 65 * 60);          // 60 paid + 5 free

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/pcs/{id}/session/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/pcs/{id}/session/pause", null)).StatusCode);
        Assert.Equal("Paused", Pc(await Json(await owner.GetAsync("/api/pcs")), id).GetProperty("session").GetProperty("phase").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/pcs/{id}/session/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"/api/pcs/{id}/session/extend", new { minutes = 15 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{id}/session/extend", new { minutes = 0 })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/pcs/{id}/session/end", null)).StatusCode);
        Assert.Equal(JsonValueKind.Null, Pc(await Json(await owner.GetAsync("/api/pcs")), id).GetProperty("session").ValueKind);
    }

    [Fact] public async Task Session_that_ran_out_is_ended_by_the_ticker()
    {
        var owner = await srv.SignedIn();
        var id = await srv.PairPc(owner);
        await srv.Services.GetRequiredService<SessionService>().HelloAsync(id, new HelloMsg("run-1", "test", "TEST", 0));   // a PC that said hello is "ready": its session may expire
        await owner.PostAsJsonAsync($"/api/pcs/{id}/session", new { minutes = 1, freeMinutes = 0, graceMinutes = 0 });
        var db = srv.Services.GetRequiredService<Db>();
        using (var c = db.Open())
            c.Exec("UPDATE sessions SET started_at=$t WHERE pc_id=$p AND ended_at IS NULL", ("$t", Db.Iso(DateTimeOffset.UtcNow.AddMinutes(-5))), ("$p", id));
        await srv.Services.GetRequiredService<SessionService>().TickAsync();
        Assert.Equal(JsonValueKind.Null, Pc(await Json(await owner.GetAsync("/api/pcs")), id).GetProperty("session").ValueKind);
    }

    [Fact] public async Task Maintenance_and_sessions_exclude_each_other()
    {
        var owner = await srv.SignedIn();
        var id = await srv.PairPc(owner);
        await owner.PostAsJsonAsync($"/api/pcs/{id}/session", new { minutes = 30 });
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/pcs/{id}/maintenance", new { reason = "Driver update", minutes = 10 })).StatusCode);
        await owner.PostAsync($"/api/pcs/{id}/session/end", null);

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{id}/maintenance", new { reason = "x", minutes = 10 })).StatusCode);   // reason required
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync($"/api/pcs/{id}/maintenance", new { reason = "Driver update", minutes = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/pcs/{id}/session", new { minutes = 30 })).StatusCode);
        Assert.NotEqual(JsonValueKind.Null, Pc(await Json(await owner.GetAsync("/api/pcs")), id).GetProperty("maintenance").ValueKind);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/pcs/{id}/maintenance/end", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/pcs/{id}/maintenance/end", null)).StatusCode);
    }

    [Fact] public async Task Staff_rules_pin_strength_roles_and_pin_unlock_lockout()
    {
        var owner = await srv.SignedIn();
        var u = "tech" + Guid.NewGuid().ToString("N")[..6];
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { username = u, displayName = "Tech", role = "staff", password = "short" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/staff", new { username = u, displayName = "Tech", role = "staff", password = "a-long-password-1", pin = "12345678" })).StatusCode);   // pattern
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/staff", new { username = u, displayName = "Tech", role = "staff", password = "a-long-password-1", pin = "48392051" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/staff", new { username = u, displayName = "Tech", role = "staff", password = "a-long-password-1" })).StatusCode);

        var tech = await srv.SignedIn(u, "a-long-password-1");
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsJsonAsync("/api/staff", new { username = "x" + u, displayName = "X", role = "staff", password = "a-long-password-1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PutAsync("/api/settings/free_minutes?value=9", null)).StatusCode);

        var pc = await srv.PairPc(owner);
        var maint = srv.Services.GetRequiredService<MaintenanceService>();
        for (var i = 0; i < 5; i++)
            Assert.False((await maint.StartByPinAsync(pc, new MaintenanceRequest(u, "00000001", "Driver update"))).Ok);
        var locked = await maint.StartByPinAsync(pc, new MaintenanceRequest(u, "48392051", "Driver update"));
        Assert.False(locked.Ok);                                    // right PIN, but this PC and this user are locked out now
        Assert.Contains("Too many", locked.Error);
    }

    [Fact] public async Task Correct_pin_starts_maintenance_with_the_staff_name_in_the_audit_log()
    {
        var owner = await srv.SignedIn();
        var u = "pin" + Guid.NewGuid().ToString("N")[..6];
        await owner.PostAsJsonAsync("/api/staff", new { username = u, displayName = "Sanjay", role = "staff", password = "a-long-password-1", pin = "73920481" });
        var pc = await srv.PairPc(owner);
        var r = await srv.Services.GetRequiredService<MaintenanceService>().StartByPinAsync(pc, new MaintenanceRequest(u, "73920481", "Replace mouse"));
        Assert.True(r.Ok); Assert.NotNull(r.EndsAt);
        var audit = (await Json(await owner.GetAsync("/api/audit?limit=50"))).EnumerateArray()
            .Any(a => a.GetProperty("action").GetString() == "maintenance.start" && a.GetProperty("staff").GetString() == "Sanjay" && a.GetProperty("detail").GetString()!.Contains("Replace mouse"));
        Assert.True(audit);
    }

    [Fact] public async Task Settings_are_validated_and_the_audit_chain_stays_intact()
    {
        var owner = await srv.SignedIn();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsync("/api/settings/grace_minutes?value=3", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync("/api/settings/grace_minutes?value=-1", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync("/api/settings/not_a_setting?value=1", null)).StatusCode);
        Assert.True((await Json(await owner.GetAsync("/api/audit/verify"))).GetProperty("ok").GetBoolean());
    }

    [Fact] public async Task Commands_to_an_offline_pc_are_refused()
    {
        var owner = await srv.SignedIn();
        var id = await srv.PairPc(owner);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/pcs/{id}/command", new { type = "lock" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{id}/command", new { type = "format_disk" })).StatusCode);
    }

    // ---- power cuts, restarts, sleep: resume where it stopped ----
    static void Backdate(ServerFixture srv, long pcId, int startedMinutesAgo, int lastHeartbeatMinutesAgo)
    {
        using var c = srv.Services.GetRequiredService<Db>().Open();
        c.Exec("UPDATE sessions SET started_at=$t WHERE pc_id=$p AND ended_at IS NULL", ("$t", Db.Iso(DateTimeOffset.UtcNow.AddMinutes(-startedMinutesAgo))), ("$p", pcId));
        c.Exec("UPDATE pcs SET last_heartbeat=$t WHERE id=$p", ("$t", Db.Iso(DateTimeOffset.UtcNow.AddMinutes(-lastHeartbeatMinutesAgo))), ("$p", pcId));
    }

    static async Task<JsonElement> SessionOf(HttpClient owner, long id) => Pc(await Json(await owner.GetAsync("/api/pcs")), id).GetProperty("session");

    [Fact] public async Task Pc_that_lost_power_gets_its_time_back_and_resumes_automatically()
    {
        var owner = await srv.SignedIn(); var id = await srv.PairPc(owner);
        var sessions = srv.Services.GetRequiredService<SessionService>();
        await sessions.HelloAsync(id, new HelloMsg("run-A", "test", "TEST", 0));
        await owner.PostAsJsonAsync($"/api/pcs/{id}/session", new { minutes = 60, freeMinutes = 0, graceMinutes = 2 });
        Backdate(srv, id, startedMinutesAgo: 30, lastHeartbeatMinutesAgo: 10);          // PC died 10 minutes ago, 20 minutes into the session

        await sessions.HelloAsync(id, new HelloMsg("run-B", "test", "TEST", 0));         // new run id = it restarted

        var s = await SessionOf(owner, id);
        Assert.Equal("Active", s.GetProperty("phase").GetString());
        Assert.InRange(s.GetProperty("remainingSeconds").GetInt64(), 39 * 60, 41 * 60);  // 60 - 20 used = 40 left (without the credit it would be 30)
    }

    [Fact] public async Task Long_outage_leaves_the_session_paused_for_staff()
    {
        var owner = await srv.SignedIn(); var id = await srv.PairPc(owner);
        var sessions = srv.Services.GetRequiredService<SessionService>();
        await sessions.HelloAsync(id, new HelloMsg("run-A", "test", "TEST", 0));
        await owner.PostAsJsonAsync($"/api/pcs/{id}/session", new { minutes = 600, freeMinutes = 0, graceMinutes = 2 });
        Backdate(srv, id, startedMinutesAgo: 360, lastHeartbeatMinutesAgo: 300);          // down for 5 hours (limit is 2)

        await sessions.HelloAsync(id, new HelloMsg("run-B", "test", "TEST", 0));

        var s = await SessionOf(owner, id);
        Assert.Equal("Paused", s.GetProperty("phase").GetString());
        Assert.Equal("power_interruption", s.GetProperty("pauseReason").GetString());
        Assert.InRange(s.GetProperty("remainingSeconds").GetInt64(), 539 * 60, 541 * 60);  // 600 - 60 used before the outage
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/pcs/{id}/session/resume", null)).StatusCode);
        Assert.Equal("Active", (await SessionOf(owner, id)).GetProperty("phase").GetString());
    }

    [Fact] public async Task Same_run_after_a_network_drop_credits_nothing_but_sleep_does()
    {
        var owner = await srv.SignedIn(); var id = await srv.PairPc(owner);
        var sessions = srv.Services.GetRequiredService<SessionService>();
        await sessions.HelloAsync(id, new HelloMsg("run-A", "test", "TEST", 0));
        await owner.PostAsJsonAsync($"/api/pcs/{id}/session", new { minutes = 60, freeMinutes = 0, graceMinutes = 2 });
        Backdate(srv, id, startedMinutesAgo: 30, lastHeartbeatMinutesAgo: 10);

        await sessions.HelloAsync(id, new HelloMsg("run-A", "test", "TEST", 0));         // same run: the customer could keep playing
        Assert.InRange((await SessionOf(owner, id)).GetProperty("remainingSeconds").GetInt64(), 29 * 60, 31 * 60);

        Backdate(srv, id, startedMinutesAgo: 30, lastHeartbeatMinutesAgo: 10);
        await sessions.HelloAsync(id, new HelloMsg("run-A", "test", "TEST", 8 * 60));    // the PC reports it slept for 8 minutes
        Assert.InRange((await SessionOf(owner, id)).GetProperty("remainingSeconds").GetInt64(), 37 * 60, 39 * 60);   // 30 left + 8 given back
    }

    [Fact] public async Task Sessions_of_pcs_that_are_not_ready_are_not_expired_by_the_ticker()
    {
        var owner = await srv.SignedIn(); var id = await srv.PairPc(owner);               // never said hello = offline / unknown
        await owner.PostAsJsonAsync($"/api/pcs/{id}/session", new { minutes = 1, freeMinutes = 0, graceMinutes = 0 });
        using (var c = srv.Services.GetRequiredService<Db>().Open())
            c.Exec("UPDATE sessions SET started_at=$t WHERE pc_id=$p AND ended_at IS NULL", ("$t", Db.Iso(DateTimeOffset.UtcNow.AddMinutes(-10))), ("$p", id));
        await srv.Services.GetRequiredService<SessionService>().TickAsync();
        Assert.NotEqual(JsonValueKind.Null, (await SessionOf(owner, id)).ValueKind);       // still there: its fate is decided when the PC returns
    }

    // ---- plans, custom timers, reset ----
    static async Task<long> NewPlan(HttpClient owner, string name, string kind = "timed", int? minutes = 60, long price = 1000, long rate = 0, int minMinutes = 0, int? free = null, int? grace = null)
    {
        var r = await owner.PostAsJsonAsync("/api/plans", new { name, kind, minutes = kind == "timed" ? minutes : null, priceMinor = price, ratePerHourMinor = rate, minMinutes, freeMinutes = free, graceMinutes = grace, active = true, sortOrder = 5 });
        r.EnsureSuccessStatusCode();
        return (await Json(r)).GetProperty("id").GetInt64();
    }

    [Fact] public async Task Plans_are_editable_validated_and_owner_only()
    {
        var owner = await srv.SignedIn();
        var name = "Plan " + Guid.NewGuid().ToString("N")[..6];
        var id = await NewPlan(owner, name, price: 1000);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/plans", new { name = name.ToUpperInvariant(), kind = "timed", minutes = 30, priceMinor = 500, ratePerHourMinor = 0, minMinutes = 0, active = true, sortOrder = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/plans", new { name = "Bad", kind = "timed", minutes = 0, priceMinor = 500, ratePerHourMinor = 0, minMinutes = 0, active = true, sortOrder = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/plans", new { name = "Bad2", kind = "timed", minutes = 30, priceMinor = -5, ratePerHourMinor = 0, minMinutes = 0, active = true, sortOrder = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/plans", new { name = "Bad3", kind = "weird", minutes = 30, priceMinor = 5, ratePerHourMinor = 0, minMinutes = 0, active = true, sortOrder = 1 })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync($"/api/plans/{id}", new { name, kind = "timed", minutes = 90, priceMinor = 1500, ratePerHourMinor = 0, minMinutes = 0, active = true, sortOrder = 5 })).StatusCode);
        var plan = (await Json(await owner.GetAsync("/api/plans"))).EnumerateArray().First(p => p.GetProperty("id").GetInt64() == id);
        Assert.Equal(90, plan.GetProperty("minutes").GetInt32()); Assert.Equal(1500, plan.GetProperty("priceMinor").GetInt64());

        var tech = "plan" + Guid.NewGuid().ToString("N")[..6];
        await owner.PostAsJsonAsync("/api/staff", new { username = tech, displayName = "T", role = "staff", password = "a-long-password-1" });
        var staff = await srv.SignedIn(tech, "a-long-password-1");
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/plans")).StatusCode);                  // staff can read the active plans
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync("/api/plans", new { name = "Mine", kind = "timed", minutes = 10, priceMinor = 100, ratePerHourMinor = 0, minMinutes = 0, active = true, sortOrder = 1 })).StatusCode);
    }

    [Fact] public async Task Starting_from_a_plan_records_the_price_and_extending_from_a_plan_adds_to_it()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        var hour = await NewPlan(owner, "Hour " + Guid.NewGuid().ToString("N")[..5], minutes: 60, price: 1000, free: 0, grace: 1);
        var half = await NewPlan(owner, "Half " + Guid.NewGuid().ToString("N")[..5], minutes: 30, price: 600);

        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/session", new { planId = hour })).StatusCode);
        var s = await SessionOf(owner, pc);
        Assert.Equal(1000, s.GetProperty("amountMinor").GetInt64());
        Assert.InRange(s.GetProperty("remainingSeconds").GetInt64(), 59 * 60, 60 * 60);                  // plan says free = 0
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/session/extend", new { planId = half })).StatusCode);
        s = await SessionOf(owner, pc);
        Assert.Equal(1600, s.GetProperty("amountMinor").GetInt64());
        Assert.InRange(s.GetProperty("remainingSeconds").GetInt64(), 89 * 60, 90 * 60);

        // changing the plan afterwards does not touch the running session
        await owner.PutAsJsonAsync($"/api/plans/{hour}", new { name = "Hour renamed " + Guid.NewGuid().ToString("N")[..4], kind = "timed", minutes = 60, priceMinor = 9999, ratePerHourMinor = 0, minMinutes = 0, active = true, sortOrder = 5 });
        Assert.Equal(1600, (await SessionOf(owner, pc)).GetProperty("amountMinor").GetInt64());
    }

    [Fact] public async Task Custom_timer_with_a_typed_price_and_a_discount_on_a_plan()
    {
        var owner = await srv.SignedIn();
        var pc1 = await srv.PairPc(owner); var pc2 = await srv.PairPc(owner);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync($"/api/pcs/{pc1}/session", new { minutes = 45, freeMinutes = 0, priceMinor = 750 })).StatusCode);
        Assert.Equal(750, (await SessionOf(owner, pc1)).GetProperty("amountMinor").GetInt64());

        var plan = await NewPlan(owner, "Disc " + Guid.NewGuid().ToString("N")[..5], price: 1000);
        await owner.PostAsJsonAsync($"/api/pcs/{pc2}/session", new { planId = plan, priceMinor = 800 });
        Assert.Equal(800, (await SessionOf(owner, pc2)).GetProperty("amountMinor").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{pc1}/session/extend", new { minutes = 10, priceMinor = -1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{pc1}/session/extend", new { planId = 999999 })).StatusCode);
    }

    [Fact] public async Task Open_timer_plan_charges_by_the_hour_and_a_turned_off_plan_cannot_be_used()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        var open = await NewPlan(owner, "Open " + Guid.NewGuid().ToString("N")[..5], kind: "open", rate: 1200, minMinutes: 15);
        await owner.PostAsJsonAsync($"/api/pcs/{pc}/session", new { planId = open });
        var s = await SessionOf(owner, pc);
        Assert.Equal("Open", s.GetProperty("mode").GetString());
        Assert.Equal(300, s.GetProperty("amountMinor").GetInt64());                                       // minimum 15 min at 12.00/hour
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/session/extend", new { minutes = 10 })).StatusCode);
        await owner.PostAsync($"/api/pcs/{pc}/session/end", null);

        var off = await NewPlan(owner, "Off " + Guid.NewGuid().ToString("N")[..5]);
        var current = (await Json(await owner.GetAsync("/api/plans?all=true"))).EnumerateArray().First(p => p.GetProperty("id").GetInt64() == off);
        await owner.PutAsJsonAsync($"/api/plans/{off}", new { name = current.GetProperty("name").GetString(), kind = "timed", minutes = 60, priceMinor = 1000, ratePerHourMinor = 0, minMinutes = 0, active = false, sortOrder = 5 });
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/session", new { planId = off })).StatusCode);
    }

    [Fact] public async Task Reset_puts_the_timer_back_to_the_start_without_a_new_charge()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        var sessions = srv.Services.GetRequiredService<SessionService>();
        await sessions.HelloAsync(pc, new HelloMsg("run-1", "test", "TEST", 0));
        await owner.PostAsJsonAsync($"/api/pcs/{pc}/session", new { minutes = 60, freeMinutes = 0, graceMinutes = 2, priceMinor = 1000 });
        using (var c = srv.Services.GetRequiredService<Db>().Open())
            c.Exec("UPDATE sessions SET started_at=$t WHERE pc_id=$p AND ended_at IS NULL", ("$t", Db.Iso(DateTimeOffset.UtcNow.AddMinutes(-40))), ("$p", pc));
        Assert.InRange((await SessionOf(owner, pc)).GetProperty("remainingSeconds").GetInt64(), 19 * 60, 21 * 60);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/pcs/{pc}/session/reset", null)).StatusCode);
        var s = await SessionOf(owner, pc);
        Assert.InRange(s.GetProperty("remainingSeconds").GetInt64(), 59 * 60, 60 * 60);                   // full hour again
        Assert.Equal(1000, s.GetProperty("amountMinor").GetInt64());                                       // nothing more to pay
        var logged = (await Json(await owner.GetAsync("/api/audit?limit=20"))).EnumerateArray()
            .Any(a => a.GetProperty("action").GetString() == "session.reset" && a.GetProperty("detail").GetString()!.Contains("40 min elapsed"));
        Assert.True(logged);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/pcs/{await srv.PairPc(owner)}/session/reset", null)).StatusCode);   // no session
    }

    [Fact] public async Task Ending_a_session_stores_the_final_amount_and_currency_is_a_setting()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        await owner.PostAsJsonAsync($"/api/pcs/{pc}/session", new { minutes = 30, priceMinor = 550 });
        await owner.PostAsync($"/api/pcs/{pc}/session/end", null);
        using (var c = srv.Services.GetRequiredService<Db>().Open())
            Assert.Equal(550, c.Scalar<long>("SELECT final_amount_minor FROM sessions WHERE pc_id=$p ORDER BY id DESC LIMIT 1", ("$p", pc)));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsync("/api/settings/currency_symbol?value=Rs", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync("/api/settings/currency_symbol?value=", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync("/api/settings/free_minutes?value=abc", null)).StatusCode);
    }

    // ---- earnings reports ----
    static string Today => DateTime.Now.ToString("yyyy-MM-dd");

    [Fact] public async Task Reports_are_owner_only_until_the_owner_allows_staff()
    {
        var owner = await srv.SignedIn();
        var u = "rep" + Guid.NewGuid().ToString("N")[..6];
        await owner.PostAsJsonAsync("/api/staff", new { username = u, displayName = "R", role = "staff", password = "a-long-password-1" });
        var staff = await srv.SignedIn(u, "a-long-password-1");
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync($"/api/reports?from={Today}&to={Today}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync($"/api/reports/sessions.csv?from={Today}&to={Today}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/reports?from={Today}&to={Today}")).StatusCode);

        await owner.PutAsync("/api/settings/staff_view_reports?value=1", null);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync($"/api/reports?from={Today}&to={Today}")).StatusCode);
        await owner.PutAsync("/api/settings/staff_view_reports?value=0", null);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync($"/api/reports?from={Today}&to={Today}")).StatusCode);
    }

    [Fact] public async Task Report_adds_up_plans_extensions_and_open_timers_per_pc()
    {
        var owner = await srv.SignedIn();
        var pc = await srv.PairPc(owner, "REP-" + Guid.NewGuid().ToString("N")[..5]);
        var pcName = (await Json(await owner.GetAsync("/api/pcs"))).EnumerateArray().First(p => p.GetProperty("id").GetInt64() == pc).GetProperty("name").GetString()!;
        var hour = await NewPlan(owner, "RepHour " + Guid.NewGuid().ToString("N")[..5], minutes: 60, price: 1000);
        await owner.PostAsJsonAsync($"/api/pcs/{pc}/session", new { planId = hour });
        await owner.PostAsJsonAsync($"/api/pcs/{pc}/session/extend", new { minutes = 30, priceMinor = 600 });
        await owner.PostAsync($"/api/pcs/{pc}/session/end", null);

        var report = await Json(await owner.GetAsync($"/api/reports?from={Today}&to={Today}"));
        var slice = report.GetProperty("byPc").EnumerateArray().First(x => x.GetProperty("name").GetString() == pcName);
        Assert.Equal(1600, slice.GetProperty("revenueMinor").GetInt64());
        Assert.Equal(1, slice.GetProperty("sessions").GetInt32());
        Assert.Equal("hour", report.GetProperty("granularity").GetString());
        Assert.Equal(24, report.GetProperty("series").GetArrayLength());
        Assert.True(report.GetProperty("current").GetProperty("revenueMinor").GetInt64() >= 1600);
        Assert.True(report.GetProperty("current").GetProperty("extensionsMinor").GetInt64() >= 600);
        Assert.DoesNotContain(pcName, report.GetProperty("idlePcs").EnumerateArray().Select(x => x.GetString()));

        // a PC with no session today is listed as idle
        var quiet = await srv.PairPc(owner, "QUIET-" + Guid.NewGuid().ToString("N")[..5]);
        var quietName = (await Json(await owner.GetAsync("/api/pcs"))).EnumerateArray().First(p => p.GetProperty("id").GetInt64() == quiet).GetProperty("name").GetString();
        report = await Json(await owner.GetAsync($"/api/reports?from={Today}&to={Today}"));
        Assert.Contains(quietName, report.GetProperty("idlePcs").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact] public async Task Report_ranges_are_validated()
    {
        var owner = await srv.SignedIn();
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync("/api/reports?from=2026-12-10&to=2026-12-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync("/api/reports?from=yesterday&to=today")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync("/api/reports?from=2024-01-01&to=2026-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync("/api/reports")).StatusCode);
    }

    [Fact] public async Task Csv_export_lists_sessions_and_neutralises_formula_cells()
    {
        var owner = await srv.SignedIn();
        var pc = await srv.PairPc(owner, "CSV-" + Guid.NewGuid().ToString("N")[..5]);
        var plan = await NewPlan(owner, "=HYPERLINK(1)", minutes: 30, price: 550);
        await owner.PostAsJsonAsync($"/api/pcs/{pc}/session", new { planId = plan });
        var r = await owner.GetAsync($"/api/reports/sessions.csv?from={Today}&to={Today}");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.StartsWith("text/csv", r.Content.Headers.ContentType!.MediaType);
        var csv = await r.Content.ReadAsStringAsync();
        Assert.StartsWith("Session,PC,Started by,Plan,Mode,Started,Ended,Play minutes,Amount,Status", csv);
        Assert.Contains("'=HYPERLINK(1)", csv);                    // a spreadsheet must not run it as a formula
        Assert.Contains("5.50", csv);
        Assert.Contains("running", csv);
    }

    // ---- PC details, programs, remote command, wake ----
    [Fact] public async Task Pc_details_and_live_numbers_appear_in_the_panel_data()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        var empty = await Json(await owner.GetAsync($"/api/pcs/{pc}/info"));
        Assert.False(empty.GetProperty("online").GetBoolean()); Assert.Equal(JsonValueKind.Null, empty.GetProperty("info").ValueKind);

        var t = srv.Services.GetRequiredService<PcTelemetry>();
        t.SetInfo(pc, new SystemInfoMsg("PC-X", "Windows 11 Pro", "Core i5", 12, 17179869184, "RTX 3060", 12884901888,
            new[] { new DiskInfo("C:", 500_000_000_000, 200_000_000_000) }, new[] { new NicInfo("Ethernet", "192.168.1.50", "AA:BB:CC:DD:EE:FF", 1000) }, DateTimeOffset.UtcNow.AddHours(-2), "0.1.0"));
        t.SetLive(pc, new LiveMsg(42.5, 61, 9_000_000_000, 1200, 80, 110, "player", 7200, 40));

        var info = await Json(await owner.GetAsync($"/api/pcs/{pc}/info"));
        Assert.Equal("Windows 11 Pro", info.GetProperty("info").GetProperty("os").GetString());
        Assert.Equal("192.168.1.50", info.GetProperty("info").GetProperty("nics")[0].GetProperty("ip").GetString());
        Assert.Equal(42.5, info.GetProperty("live").GetProperty("cpuPercent").GetDouble());
        var row = Pc(await Json(await owner.GetAsync("/api/pcs")), pc);
        Assert.Equal(42.5, row.GetProperty("live").GetProperty("cpu").GetDouble());
        Assert.Equal("player", row.GetProperty("live").GetProperty("user").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/pcs/999999/info")).StatusCode);
    }

    [Fact] public async Task Programs_and_kill_are_checked_before_anything_is_sent()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/pcs/{pc}/processes", null)).StatusCode);                    // offline
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/process/kill", new { pid = 4, name = "System" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/process/kill", new { pid = 1234, name = "lsass" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/process/kill", new { pid = 1234, name = "GropikAgent.exe" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/process/kill", new { pid = 1234, name = "valorant" })).StatusCode);   // allowed, but the PC is offline
    }

    [Fact] public async Task Remote_command_is_off_by_default_owner_only_password_confirmed_and_rate_limited()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        var body = new { script = "ipconfig", shell = "cmd", timeoutSeconds = 10, password = srv.OwnerPassword };
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/exec", body)).StatusCode);                  // off by default

        await owner.PutAsync("/api/settings/remote_shell_enabled?value=1", null);
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/exec", new { script = "dir", shell = "bash", password = srv.OwnerPassword })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/exec", new { script = "  ", shell = "cmd", password = srv.OwnerPassword })).StatusCode);

            var tech = "sh" + Guid.NewGuid().ToString("N")[..6];
            await owner.PostAsJsonAsync("/api/staff", new { username = tech, displayName = "T", role = "staff", password = "a-long-password-1" });
            var staff = await srv.SignedIn(tech, "a-long-password-1");
            Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync($"/api/pcs/{pc}/exec", new { script = "ipconfig", shell = "cmd", password = "a-long-password-1" })).StatusCode);

            Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/exec", body)).StatusCode);              // right password, but the PC is offline
            for (var i = 0; i < 5; i++)
                Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/exec", new { script = "ipconfig", shell = "cmd", password = "wrong-" + i })).StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/exec", body)).StatusCode);      // locked out, even with the right password
        }
        finally { await owner.PutAsync("/api/settings/remote_shell_enabled?value=0", null); }
    }

    [Fact] public async Task Generic_command_endpoint_only_accepts_the_simple_buttons()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/command", new { type = "exec_cmd", arg = "{}" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/command", new { type = "kill_process" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/pcs/{pc}/command", new { type = "logoff" })).StatusCode);        // a real button, PC offline
    }

    [Fact] public async Task Wake_needs_a_known_mac_and_is_audited()
    {
        var owner = await srv.SignedIn();
        var noMac = await srv.PairPc(owner);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync($"/api/pcs/{noMac}/wake", null)).StatusCode);

        var code = (await Json(await owner.PostAsync("/api/pairing-codes", null))).GetProperty("code").GetString();
        var paired = await srv.CreateClient().PostAsJsonAsync("/api/agent/pair", new { code, name = "WOL-" + Guid.NewGuid().ToString("N")[..5], mac = "AA:BB:CC:DD:EE:FF" });
        var pc = (await Json(paired)).GetProperty("pcId").GetInt64();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/pcs/{pc}/wake", null)).StatusCode);
        var logged = (await Json(await owner.GetAsync("/api/audit?limit=20"))).EnumerateArray().Any(a => a.GetProperty("action").GetString() == "pc.wake");
        Assert.True(logged);
    }

    // ---- remote video channel ----
    async Task<WebSocket> OpenFrameChannel() =>
        await srv.Server.CreateWebSocketClient().ConnectAsync(new UriBuilder(srv.Server.BaseAddress) { Scheme = "ws", Path = "/ws/frames" }.Uri, CancellationToken.None);

    static async Task<WebSocketReceiveResult> FirstReply(WebSocket ws, string hello)
    {
        await ws.SendAsync(Encoding.UTF8.GetBytes(hello), WebSocketMessageType.Text, true, CancellationToken.None);
        return await ws.ReceiveAsync(new ArraySegment<byte>(new byte[64]), CancellationToken.None);
    }

    [Fact] public async Task Video_channel_refuses_a_wrong_key()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        using var ws = await OpenFrameChannel();
        var r = await FirstReply(ws, $"{{\"pc\":{pc},\"key\":\"not-the-key\",\"session\":\"{Guid.NewGuid()}\"}}");
        Assert.Equal(WebSocketMessageType.Close, r.MessageType);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, r.CloseStatus);
    }

    [Fact] public async Task Video_channel_refuses_the_right_key_when_there_is_no_live_session()
    {
        var owner = await srv.SignedIn();
        var code = (await Json(await owner.PostAsync("/api/pairing-codes", null))).GetProperty("code").GetString();
        var paired = await Json(await srv.CreateClient().PostAsJsonAsync("/api/agent/pair", new { code, name = "VID-" + Guid.NewGuid().ToString("N")[..5] }));
        using var ws = await OpenFrameChannel();
        var r = await FirstReply(ws, $"{{\"pc\":{paired.GetProperty("pcId").GetInt64()},\"key\":\"{paired.GetProperty("key").GetString()}\",\"session\":\"{Guid.NewGuid()}\"}}");
        Assert.Equal(WebSocketMessageType.Close, r.MessageType);            // authenticated, but nobody is watching this PC
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, r.CloseStatus);
    }

    [Fact] public async Task Video_channel_refuses_garbage_as_a_first_message()
    {
        using var ws = await OpenFrameChannel();
        var r = await FirstReply(ws, "hello");
        Assert.Equal(WebSocketMessageType.Close, r.MessageType);
    }

    // ---- what a PC does when it cannot reach the server ----
    [Fact] public async Task Offline_rules_are_server_settings_that_travel_in_the_sync_the_pc_keeps()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        var sessions = srv.Services.GetRequiredService<SessionService>();
        var off = sessions.BuildSync(pc);
        Assert.False(off.OfflineFreeUse); Assert.Equal(5, off.OfflineAfterMinutes); Assert.Equal(60, off.OfflineReturnSeconds); Assert.True(off.OfflineNeedsNetwork);   // safe by default: nothing opens up
        try
        {
            foreach (var (k, v) in new[] { ("offline_free_use", "1"), ("offline_free_use_minutes", "12"), ("offline_return_seconds", "90"), ("offline_needs_network", "0") })
                Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsync($"/api/settings/{k}?value={v}", null)).StatusCode);
            var on = sessions.BuildSync(pc);
            Assert.True(on.OfflineFreeUse); Assert.Equal(12, on.OfflineAfterMinutes); Assert.Equal(90, on.OfflineReturnSeconds); Assert.False(on.OfflineNeedsNetwork);

            // the policy is sent with a running session too
            await owner.PostAsJsonAsync($"/api/pcs/{pc}/session", new { minutes = 30 });
            var withSession = sessions.BuildSync(pc);
            Assert.NotNull(withSession.SessionId); Assert.True(withSession.OfflineFreeUse); Assert.Equal(12, withSession.OfflineAfterMinutes);
        }
        finally
        {
            foreach (var (k, v) in new[] { ("offline_free_use", "0"), ("offline_free_use_minutes", "5"), ("offline_return_seconds", "60"), ("offline_needs_network", "1") })
                await owner.PutAsync($"/api/settings/{k}?value={v}", null);
        }
    }

    [Fact] public async Task Only_the_owner_changes_the_offline_rules_and_values_are_checked()
    {
        var owner = await srv.SignedIn();
        var u = "off" + Guid.NewGuid().ToString("N")[..6];
        await owner.PostAsJsonAsync("/api/staff", new { username = u, displayName = "O", role = "staff", password = "a-long-password-1" });
        var staff = await srv.SignedIn(u, "a-long-password-1");
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PutAsync("/api/settings/offline_free_use?value=1", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync("/api/settings/offline_free_use_minutes?value=-3", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsync("/api/settings/offline_free_use_minutes?value=soon", null)).StatusCode);
    }

    [Fact] public async Task Free_use_reported_by_a_pc_is_audited_and_ignored_when_zero()
    {
        var owner = await srv.SignedIn(); var pc = await srv.PairPc(owner);
        var sessions = srv.Services.GetRequiredService<SessionService>();
        sessions.RecordFreeUse(pc, 0);
        sessions.RecordFreeUse(pc, 20 * 60);
        var lines = (await Json(await owner.GetAsync("/api/audit?limit=30"))).EnumerateArray().Where(a => a.GetProperty("action").GetString() == "pc.free_use").ToList();
        Assert.Single(lines.Where(a => a.GetProperty("detail").GetString()!.StartsWith("20 min")));
        Assert.DoesNotContain(lines, a => a.GetProperty("detail").GetString()!.StartsWith("0 min"));
    }
}
