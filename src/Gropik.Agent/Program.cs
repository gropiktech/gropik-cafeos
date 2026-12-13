using Gropik.Agent;

if (args.Length > 0 && args[0] == "pair") return await Pairing.RunAsync(args);

AgentConfig.EnsureSecureDir();
var cfg = AgentConfig.Load();
if (cfg is null) { Console.Error.WriteLine("Not paired. Run: GropikAgent.exe pair --server <url> --code <code> --name <PC name>"); return 2; }

var b = Host.CreateApplicationBuilder(args);
b.Services.AddWindowsService(o => o.ServiceName = "GropikAgent");
b.Services.AddSingleton(cfg);
b.Services.AddSingleton<LocalState>();
b.Services.AddSingleton<ServerLink>();
b.Services.AddSingleton<SleepWatch>();
b.Services.AddHostedService<TelemetryWorker>();
b.Services.AddHostedService(sp => sp.GetRequiredService<SleepWatch>());
b.Services.AddHostedService<MaintenanceGate>();
b.Services.AddSingleton<FrameUplink>();
b.Services.AddSingleton<RemoteBridge>();
b.Services.AddHostedService(sp => sp.GetRequiredService<RemoteBridge>());
b.Services.AddSingleton<UiBridge>();
b.Services.AddHostedService(sp => sp.GetRequiredService<UiBridge>());
b.Services.AddSingleton<LockCoordinator>();
b.Services.AddHostedService<LauncherSupervisor>();
b.Services.AddSingleton<CommandExecutor>();
b.Services.AddHostedService<AgentWorker>();
await b.Build().RunAsync();
return 0;
