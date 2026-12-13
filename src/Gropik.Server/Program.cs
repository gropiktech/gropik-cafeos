using System.Text.Json.Serialization;
using Gropik.Core;
using Gropik.Server;
using System.Security.Authentication;
using Microsoft.AspNetCore.Diagnostics;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService();

var configured = builder.Configuration["Gropik:DataDir"];
var dataDir = string.IsNullOrWhiteSpace(configured)
    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Gropik")
    : configured;
FolderSecurity.LockDown(dataDir);   // database, certificate key and first-run password: admins and this service only

var cert = CertManager.LoadOrCreate(dataDir, LoggerFactory.Create(l => l.AddSimpleConsole()).CreateLogger("Cert"));
var identity = new ServerIdentity(CertFingerprint.FromRaw(cert.RawData));
var httpsPort = builder.Configuration.GetValue("Gropik:HttpsPort", 5443);
builder.WebHost.ConfigureKestrel(k =>
{
    k.ListenAnyIP(httpsPort, o => o.UseHttps(h => { h.ServerCertificate = cert; h.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13; }));
    if (builder.Configuration.GetValue("Gropik:AllowHttp", false)) k.ListenAnyIP(5080);   // off by default: only for local testing
});

var db = new Db(Path.Combine(dataDir, "server.db"));
db.Migrate();

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSignalR(o => o.MaximumReceiveMessageSize = 3 * 1024 * 1024).AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton(db);
builder.Services.AddSingleton(identity);
builder.Services.AddSingleton<Audit>();
builder.Services.AddSingleton<Auth>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<PlanService>();
builder.Services.AddSingleton<PcTelemetry>();
builder.Services.AddSingleton<PcTools>();
builder.Services.AddSingleton<ReportService>();
builder.Services.AddSingleton<MaintenanceStore>();
builder.Services.AddSingleton<PcRegistry>();
builder.Services.AddSingleton<CommandDispatcher>();
builder.Services.AddSingleton<SessionService>();
builder.Services.AddSingleton<MaintenanceService>();
builder.Services.AddSingleton<RemoteBroker>();
builder.Services.AddSingleton<StaffService>();
builder.Services.AddHostedService<SessionTicker>();
builder.Services.AddHostedService<DiscoveryResponder>();
builder.Services.AddHostedService<BackupService>();

var app = builder.Build();
Auth.EnsureOwner(db, dataDir, app.Logger);

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self' wss:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    if (ctx.Request.Path.StartsWithSegments("/api")) h["Cache-Control"] = "no-store";
    await next();
});
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseExceptionHandler(e => e.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    if (ex is ApiException ae) { ctx.Response.StatusCode = ae.Status; await ctx.Response.WriteAsJsonAsync(new { error = ae.Message }); }
    else { app.Logger.LogError(ex, "Unhandled error"); ctx.Response.StatusCode = 500; await ctx.Response.WriteAsJsonAsync(new { error = "Internal error." }); }
}));

app.MapHub<AgentHub>("/hubs/agent");

// Video channel from a PC's agent: authenticated with the PC's key in the first message, only for a live session, frames checked before forwarding.
app.MapGet("/ws/frames", async (HttpContext ctx, PcRegistry reg, RemoteBroker broker) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) return Results.BadRequest();
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    static Task Close(System.Net.WebSockets.WebSocket w, System.Net.WebSockets.WebSocketCloseStatus st) =>
        w.CloseOutputAsync(st, "", CancellationToken.None);
    var buf = new byte[1024];
    using var first = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    long pc = 0; string? key = null; var session = Guid.Empty;
    try
    {
        var r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), first.Token);
        if (r.MessageType == System.Net.WebSockets.WebSocketMessageType.Text && r.EndOfMessage)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(buf.AsMemory(0, r.Count));
            pc = doc.RootElement.GetProperty("pc").GetInt64();
            key = doc.RootElement.GetProperty("key").GetString();
            session = Guid.Parse(doc.RootElement.GetProperty("session").GetString()!);
        }
    }
    catch (Exception) { /* bad or missing first message: refused below */ }
    long id = 0;
    if (key is null || !reg.TryAuthenticate($"{pc}:{key}", out id) || !broker.AttachSource(id, session))
    { try { await Close(ws, System.Net.WebSockets.WebSocketCloseStatus.PolicyViolation); } catch { } return Results.Empty; }
    await ws.SendAsync(new ArraySegment<byte>("ok"u8.ToArray()), System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);

    var chunk = new byte[64 * 1024]; using var ms = new MemoryStream();
    try
    {
        while (ws.State == System.Net.WebSockets.WebSocketState.Open)
        {
            ms.SetLength(0);
            System.Net.WebSockets.WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(new ArraySegment<byte>(chunk), ctx.RequestAborted);
                if (r.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) return Results.Empty;
                if (r.MessageType != System.Net.WebSockets.WebSocketMessageType.Binary || ms.Length + r.Count > RemoteRules.MaxFrameBytes)
                { await Close(ws, System.Net.WebSockets.WebSocketCloseStatus.InvalidPayloadData); return Results.Empty; }
                ms.Write(chunk, 0, r.Count);
            } while (!r.EndOfMessage);
            if (!await broker.OnFramePacket(id, session, ms.ToArray())) { await Close(ws, System.Net.WebSockets.WebSocketCloseStatus.InvalidPayloadData); break; }
        }
    }
    catch (Exception) { /* the PC went away */ }
    return Results.Empty;
});

// Remote viewer. The token is sent as the first message (never in the URL), and the page's own origin is required.
app.MapGet("/ws/remote/{pcId:long}", async (HttpContext ctx, long pcId, Auth auth, RemoteBroker broker) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) return Results.BadRequest();
    var origin = ctx.Request.Headers.Origin.ToString();
    if (origin.Length > 0 && !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && string.Equals(o.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
        return Results.StatusCode(403);
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    var buf = new byte[1024];
    using var first = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    string? token = null; var control = false; var width = 1280;
    try
    {
        var r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), first.Token);
        if (r.MessageType == System.Net.WebSockets.WebSocketMessageType.Text && r.EndOfMessage)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(buf.AsMemory(0, r.Count));
            token = doc.RootElement.TryGetProperty("token", out var t) ? t.GetString() : null;
            if (doc.RootElement.TryGetProperty("maxWidth", out var w) && w.TryGetInt32(out var wi)) width = wi;
            if (doc.RootElement.TryGetProperty("control", out var cc) && cc.ValueKind == System.Text.Json.JsonValueKind.True) control = true;
        }
    }
    catch (Exception) { /* bad or missing first message: falls through to the sign-in check */ }
    var staff = auth.FromToken(token);
    if (staff is null) { await ws.CloseOutputAsync(System.Net.WebSockets.WebSocketCloseStatus.PolicyViolation, "Sign in required.", CancellationToken.None); return Results.Empty; }
    await broker.RunViewerAsync(ws, pcId, staff, control, width);
    return Results.Empty;
});

var open = app.MapGroup("/api");
open.MapPost("/auth/login", (HttpContext c, LoginReq r, Auth a) => a.Login(r, c.Connection.RemoteIpAddress?.ToString() ?? "?") is { } res ? (IResult)Results.Ok(res) : Results.Json(new { error = "Wrong username or password." }, statusCode: 401));
open.MapPost("/agent/pair", (PairReq r, PcRegistry reg) => reg.Pair(r));

var api = app.MapGroup("/api");
api.AddEndpointFilter(async (ctx, next) =>
{
    var staff = ctx.HttpContext.RequestServices.GetRequiredService<Auth>().FromRequest(ctx.HttpContext.Request);
    if (staff is null) return Results.Json(new { error = "Sign in required." }, statusCode: 401);
    ctx.HttpContext.Items["staff"] = staff;
    return await next(ctx);
});
static StaffUser S(HttpContext c) => (StaffUser)c.Items["staff"]!;
static StaffUser Owner(HttpContext c) => S(c).Role == "owner" ? S(c) : throw new ApiException(403, "Owner access required.");

api.MapGet("/pcs", (PcRegistry reg) => reg.List());
api.MapPost("/pairing-codes", (HttpContext c, PcRegistry reg) => reg.CreatePairingCode(Owner(c)));
api.MapGet("/server-info", (IConfiguration c, ServerIdentity id) => ServerInfo.Get(c, id));
api.MapPost("/auth/logout", (HttpContext c, Auth a) => { a.RevokeCurrent(c.Request); return Results.NoContent(); });
api.MapGet("/settings", (SettingsService s) => s.All());
api.MapPut("/settings/{key}", async (HttpContext c, string key, string value, SettingsService s, SessionService sessions) => { s.SetAny(Owner(c), key, value); await sessions.PushAllAsync(); return Results.NoContent(); });

// Earnings reports: owner only, unless the owner allows staff in Settings.
static void ReportsAllowed(HttpContext c, SettingsService settings)
{
    if (S(c).Role != "owner" && settings.GetInt("staff_view_reports", 0) == 0) throw new ApiException(403, "Reports are only available to the owner.");
}
api.MapGet("/reports", (HttpContext c, SettingsService st, ReportService r, string? from, string? to) =>
{ ReportsAllowed(c, st); var (f, t) = ReportService.ParseRange(from, to); return Results.Ok(r.Build(f, t)); });
api.MapGet("/reports/sessions.csv", (HttpContext c, SettingsService st, ReportService r, Audit audit, string? from, string? to) =>
{ ReportsAllowed(c, st); var (f, t) = ReportService.ParseRange(from, to); audit.Write(S(c).Id, null, "report.exported", $"{f:yyyy-MM-dd} to {t:yyyy-MM-dd}"); return Results.Text(r.Csv(f, t), "text/csv; charset=utf-8"); });

api.MapGet("/plans", (HttpContext c, PlanService p, bool? all) => p.List(all == true && S(c).Role == "owner"));
api.MapPost("/plans", (HttpContext c, PlanReq r, PlanService p) => Results.Ok(new { id = p.Create(Owner(c), r) }));
api.MapPut("/plans/{id:long}", (HttpContext c, long id, PlanReq r, PlanService p) => { p.Update(Owner(c), id, r); return Results.NoContent(); });
api.MapGet("/audit", (Audit a, int? limit) => a.List(limit ?? 100));
api.MapGet("/audit/verify", (Audit a) => new { ok = a.VerifyChain() });

api.MapPost("/pcs/{id:long}/session", async (HttpContext c, long id, StartReq r, SessionService s) => Results.Ok(new { sessionId = await s.StartAsync(id, r, S(c)) }));
api.MapPost("/pcs/{id:long}/session/pause", async (HttpContext c, long id, SessionService s) => { await s.PauseAsync(id, S(c)); return Results.NoContent(); });
api.MapPost("/pcs/{id:long}/session/resume", async (HttpContext c, long id, SessionService s) => { await s.ResumeAsync(id, S(c)); return Results.NoContent(); });
api.MapPost("/pcs/{id:long}/session/extend", async (HttpContext c, long id, ExtendReq r, SessionService s) => { await s.ExtendAsync(id, r, S(c)); return Results.NoContent(); });
api.MapPost("/pcs/{id:long}/session/reset", async (HttpContext c, long id, SessionService s) => { await s.ResetAsync(id, S(c)); return Results.NoContent(); });
api.MapPost("/pcs/{id:long}/session/end", async (HttpContext c, long id, SessionService s) => { await s.EndAsync(id, S(c)); return Results.NoContent(); });
api.MapGet("/pcs/{id:long}/info", (long id, PcTools t) => t.Info(id));
api.MapPost("/pcs/{id:long}/processes", async (HttpContext c, long id, PcTools t) => Results.Ok(await t.ProcessesAsync(id, S(c))));
api.MapPost("/pcs/{id:long}/process/kill", async (HttpContext c, long id, KillReq r, PcTools t) => { await t.KillAsync(id, S(c), r); return Results.NoContent(); });
api.MapPost("/pcs/{id:long}/exec", async (HttpContext c, long id, ExecReq r, PcTools t) => Results.Ok(await t.ExecAsync(id, S(c), r)));
api.MapPost("/pcs/{id:long}/wake", async (HttpContext c, long id, PcTools t) => { await t.WakeAsync(id, S(c)); return Results.NoContent(); });

api.MapPost("/pcs/{id:long}/maintenance", async (HttpContext c, long id, MaintenanceStartReq r, MaintenanceService m) =>
{ var i = await m.StartAsync(id, S(c), r.Reason, r.Minutes, "dashboard"); return Results.Ok(new { endsAt = i.EndsAt }); });
api.MapPost("/pcs/{id:long}/maintenance/extend", async (HttpContext c, long id, MaintenanceExtendReq r, MaintenanceService m) => { await m.ExtendAsync(id, r.Minutes, S(c)); return Results.NoContent(); });
api.MapPost("/pcs/{id:long}/maintenance/end", async (HttpContext c, long id, MaintenanceService m) => { await m.EndAsync(id, S(c)); return Results.NoContent(); });

api.MapGet("/staff", (HttpContext c, StaffService st) => st.List(S(c)));
api.MapPost("/staff", (HttpContext c, NewStaffReq r, StaffService st) => Results.Ok(new { id = st.Create(Owner(c), r) }));
api.MapPut("/staff/{id:long}/pin", (HttpContext c, long id, PinReq r, StaffService st) => { st.SetPin(S(c), id, r.Pin); return Results.NoContent(); });
api.MapPut("/staff/{id:long}/password", (HttpContext c, long id, PasswordReq r, StaffService st) => { st.SetPassword(S(c), id, r.Password); return Results.NoContent(); });
api.MapPut("/staff/{id:long}/active", (HttpContext c, long id, ActiveReq r, StaffService st) => { st.SetActive(S(c), id, r.Active); return Results.NoContent(); });

api.MapPost("/pcs/{id:long}/command", async (HttpContext c, long id, CommandReq r, CommandDispatcher d) =>
{
    if (!CommandTypes.Basic.Contains(r.Type)) throw new ApiException(400, "Unknown command.");
    var res = await d.SendAsync(id, r.Type, r.Arg, S(c).Id);
    return res.Ok ? (IResult)Results.Ok(new { ok = true }) : Results.Json(new { ok = false, error = res.Error }, statusCode: 502);
});

app.Run();

public partial class Program { }
