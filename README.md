# Gropik CaféOS — V1 (work in progress)

**Status: source written, NOT yet compiled or run.** It was written in a Linux sandbox with no .NET SDK.
Expect a few compile errors on first build; send them back and they get fixed.

## What exists in this drop (Phases 0–3 of V1)
- `Gropik.Core` — session/timer engine (countdown, open, free time, grace, pause/resume, extension), signed commands. Pure logic with unit tests.
- `Gropik.Server` — ASP.NET Core 8 Windows service: SQLite + migrations, staff login (PBKDF2), hash-chained audit log, PC pairing, settings, session API, SignalR hub, 1-second timer ticker that ends expired sessions and sends Lock.
- **Remote view and control** (the last V1 piece): from the dashboard, open a PC and see its screen (about 8 frames per second, JPEG, primary monitor). Control is **off until staff turn it on**; then mouse, wheel and keyboard are sent to the PC. The customer sees a **red banner at the top of the screen** the whole time. One session per PC, signed-in staff only, ends when you disconnect or after 2 hours. Start, control on/off and end are written to the audit log (keystrokes are never logged). Video travels Launcher, agent, server over a separate pinned and authenticated binary connection; the dashboard receives it over a secure WebSocket whose sign-in token is sent as the first message, not in the URL. **Auto quality** adapts picture size, sharpness and frame rate to the network; only the changed screen blocks are sent, and a still picture is re-sent sharp. Details and limits: `docs/REMOTE-QUALITY.md`.
- **Plans, custom timers and reset**: you create the price list (for example 1 Hour = 10, or a timer-only open plan) on the Plans page; staff start sessions and add time from it, or use Custom. Prices, currency, free and grace time are all editable, nothing is fixed in the code. The dashboard shows what each customer owes. **Reset** returns a timer to the start of the time already sold, with no new charge and a full audit entry. Details: `docs/PLANS-AND-TIMERS.md`.
- **PC details and tools**: select a PC to see live CPU, memory, network, signed-in user and uptime, plus hardware (Windows, processor, memory, graphics, disks, network adapters), saved even while the PC is off. Tools: program list with force-close (staff), sign user out, Wake-on-LAN, and an owner-only, password-confirmed, off-by-default **Run command** (Command Prompt or PowerShell) with a time limit and a full audit trail. Details and the exact limits: `docs/PC-DETAILS-AND-TOOLS.md`.
- **Reports and analytics**: a Reports page with revenue and sessions compared with the previous period, revenue by hour/day/week, by plan, by PC, by staff member, busiest hours, weekday strength, idle PCs, resets per person, and a CSV export of every session. Owner-only unless the owner allows staff. Details and exact counting rules: `docs/REPORTS.md`.
- **When a PC cannot reach the server**: the owner can let it open for free use after a set number of minutes (server setting, off by default, cached on every PC from its last connection, not unlockable by pulling the cable, logged). When the server returns, it takes charge again after a warning. Details and trade-offs: `docs/OFFLINE-MODE.md`.
- **Power cuts and restarts**: the customer is never charged for time a PC was off. If a PC loses power, is reset, restarted or sleeps, the time it was down is given back and the session resumes where it stopped (automatically for outages up to 2 hours, then it waits for staff). The server database is committed durably, checked and backed up daily. Full table of scenarios: `docs/POWER-AND-RECOVERY.md`.
- **Maintenance mode**: staff sign in on a PC's lock screen (Ctrl+Shift+M: username, PIN, reason) or start it from the dashboard. The PC unlocks with no billing and relocks by itself (default 30 min, set in Settings). Every start, extend and end is audited with the person's name and reason. Wrong PINs are rate-limited (5 tries per PC or per username, then a 5 minute lockout). Needs the server to be reachable. Add staff and PINs on the dashboard's Staff page (owner), and change the first-run owner password there.
- `Gropik.Launcher` — WPF app on the customer's desktop: full-screen lock screen (all monitors, key blocking), timer overlay with warning and grace colors, staff message pop-ups. Fails closed. Setup and limits: `docs/CLIENT-SETUP.md`.
- `Gropik.Agent` — Windows service: pairing CLI, DPAPI-protected key, secure link with auto-reconnect, command executor (lock, unlock, restart, shutdown, message), lock coordinator, launcher watchdog, offline countdown guard.

- **Admin dashboard** (`src/Gropik.Server/wwwroot`, plain JS, no build step): sign-in, PC grid with live timers, start session (free/grace), add time, pause/resume, end, Lock/Unlock/Restart/Shutdown/Message, Lock all/Unlock all, audit log with integrity check, settings, pairing codes, dark/light theme. Open `https://ADMIN-PC:5443` in a browser (the setup trusts the certificate on the server PC; other PCs show a warning).

## Remote view limits (honest list)
- Primary monitor only. No sound. Up to 30 fps depending on quality and the PC, so it is for support and supervision, not for gaming.
- Windows **secure screens** (UAC prompts, Ctrl+Alt+Del, the sign-in screen) cannot be captured or controlled by a program running in the user's session. Windows and Ctrl+Alt+Del keys are not forwarded.
- Windows will not let a standard-user program type into windows running as administrator.
- Screen capture is plain GDI (no extra libraries); a faster capture (DXGI) can replace it later if needed.
- **Privacy:** watching customers' screens is monitoring. The red banner is always on and cannot be switched off. Laws and customer expectations differ by country, so tell customers (a sign at the door and in your terms) and keep the audit log.

## Not built yet (so nothing pretends to work)
- Installers (MSI): setup is a script for now, `Setup.cmd` plus `setup.ps1`.
- The lock screen is a deterrent, not a vault (Ctrl+Alt+Del cannot be blocked): see `docs/CLIENT-SETUP.md` for the Windows account and policy setup. **It locks the PC it is installed on, so test on a spare PC or VM.** The Launcher and the Windows API code have never been compiled or run.
- The dashboard logic was checked in Node with a DOM stub (timer text, views render), but it has not been opened in a real browser against a running server.

## Get a compiled build without installing anything (recommended first step)
The code was written without a Windows machine, so it has never been compiled. The quickest way to find out what is wrong:
1. Create a **private** GitHub repository and upload this whole folder (the `.github` folder inside it is what builds it).
2. Open the repository's **Actions** tab. A Windows machine at GitHub builds everything, runs all tests (unit tests plus 10 integration tests that start the real server with a real database) and packages the installer.
3. When it is green, download **Gropik-CafeOS-Setup** from the run's *Artifacts*: that is the installable package. If it is red, open the failed step and send me the log; I fix it and you push again.

## Which .NET SDK
The repository pins the **.NET 8 SDK** in `global.json`. Please keep it: with a newer SDK installed (for example .NET 10), `dotnet new sln` creates a `.slnx` file instead of `.sln`, and the build scripts and tools assume nothing about that name, but the rest of the project is built and tested with 8. If `dotnet --version` does not start with 8, install the .NET 8 SDK.

## Build the installer (one setup.exe for every PC)
**Easiest: GitHub builds it for you.** Push the folder to a private repository. In the **Actions** tab, open the latest run. Under *Artifacts* download **GropikCafeOS-Setup-exe**: a single `GropikCafeOS-Setup.exe`. (The same run also keeps `Gropik-CafeOS-Setup.zip` with `Setup.cmd`, and the test results.)

**On your own PC:**
1. Install the .NET 8 SDK and **Inno Setup 6** (free, jrsoftware.org).
2. `powershell -ExecutionPolicy Bypass -File tools\build.ps1`. It finds or creates the solution, restores, builds, runs all tests, then builds `dist\` with the .NET runtime included. (`tools\init-solution.ps1` alone only prepares the solution; it can be run any number of times.)
3. `"C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\Gropik.iss`. The result is `installer-out\GropikCafeOS-Setup.exe`.

**MSI (for IT-style deployment).** The same run also builds `GropikCafeOS.msi` (artifact **GropikCafeOS-msi**). Locally: `dotnet tool install --global wix --version 4.0.5`, then `wix build installer\Gropik.wxs -arch x64 -d DistDir=%CD%\dist -o installer-out\GropikCafeOS.msi`. It has no wizard: you give the options on the command line (run as administrator):
```
Server:  msiexec /i GropikCafeOS.msi ROLE=Server /qn /l*v install.log
Client:  msiexec /i GropikCafeOS.msi ROLE=Client PAIRCODE=4821-7730 PCNAME=PC-01 FINGERPRINT=AB:CD:... [SERVERURL=https://192.168.1.10:5443] /qn /l*v install.log
Upgrade: msiexec /i GropikCafeOS.msi ROLE=Client /qn          (a PC that is already paired needs no code)
Remove:  msiexec /x GropikCafeOS.msi /qn                       (data and keys stay)
```
- A **client needs FINGERPRINT** (shown in the dashboard Settings): with no one at the screen to confirm it, giving the fingerprint is the confirmation. Without SERVERURL the client looks for the server on the network.
- **A pairing code works once and expires after 10 minutes**, so each new client needs its own code. That is fine for a café of 10 to 20 PCs, but it makes mass deployment through group policy awkward. If you need that, a reusable enrolment token is a feature I can add.
- If an MSI install fails, read `C:\Windows\Temp\GropikSetup.log` (what setup.ps1 did) and the `install.log` from `/l*v`.
- Double-clicking the MSI only shows how to give the options. For a guided install use the .exe.

**Using the .exe:** copy the exe to each PC and run it as administrator. The wizard asks **Server or Client**. A client also asks for the pairing code, a PC name, and optionally the server address and fingerprint. A console window opens during the install (a client shows the server's fingerprint there for you to confirm). Remove it from Windows "Installed apps" (data and keys stay unless you run `setup.ps1 -Uninstall -Purge`).

**Before real use:** the exe is **not code-signed**, so Windows SmartScreen will warn "unknown publisher" (More info, Run anyway). For a product you hand to customers, buy a code-signing certificate and sign it (`signtool sign /fd SHA256 /tr <timestamp-url> /td SHA256 /a GropikCafeOS-Setup.exe`). The installer script has not been run yet.

## Build on your own PC (Windows 10/11, .NET 8 SDK)
```
powershell -ExecutionPolicy Bypass -File toolsuild.ps1
```
This runs the tests and produces **Gropik-CafeOS-Setup.zip**: one package for every PC.

After installing the server, run `tools\smoke-test.ps1` (elevated PowerShell): it checks the service, HTTPS, closed HTTP port, security headers, sign-in, audit chain and folder permissions, and prints PASS/FAIL for each.

## Install (one program, two roles)
Unzip on each PC and double-click **Setup.cmd**. It asks: **1) Server** (the admin PC) or **2) Client** (a customer PC).
- **Server:** installs the service under a least-privilege account, makes a certificate, opens the firewall for the local subnet only, trusts the certificate on this PC and prints the dashboard address (`https://localhost:5443`), the first-run password file and the **certificate fingerprint**. A PC is either a server or a client, not both (use a VM to test both on one machine).
- **Client:** asks for the pairing code and a PC name, finds the server on the LAN (UDP broadcast, port 5081), shows its **certificate fingerprint and asks you to confirm it matches the dashboard**, then installs the agent and lock screen. If discovery finds nothing, pass the address yourself:
  `.\setup.ps1 -Role Client -Server https://192.168.1.10:5443 -Fingerprint AB:CD:... -Code 1234-5678 -Name PC-01`
  (`-Yes` skips the question only when `-Fingerprint` is given.) The dashboard's Settings page shows these commands with your real values.
- **Remove:** `.\setup.ps1 -Uninstall` (add `-Purge` to also delete data and keys).

Pairing is protected twice: the one-time code (you are allowed to add a PC) and the fingerprint (this is really your server). Read `docs/SECURITY.md` for what is and is not protected.

## API quick test (PowerShell) — the dashboard does all of this for you
```
$s = "https://localhost:5443"   # PowerShell 7: add -SkipCertificateCheck to each irm, or trust the certificate
$t = (irm "$s/api/auth/login" -Method Post -ContentType application/json -Body '{"username":"owner","password":"<from file>"}').token
$h = @{Authorization="Bearer $t"}
irm "$s/api/pairing-codes" -Method Post -Headers $h
irm "$s/api/pcs" -Headers $h
irm "$s/api/pcs/1/session" -Method Post -Headers $h -ContentType application/json -Body '{"minutes":60}'
irm "$s/api/pcs/1/session/extend" -Method Post -Headers $h -ContentType application/json -Body '{"minutes":15}'
irm "$s/api/pcs/1/session/pause" -Method Post -Headers $h
irm "$s/api/pcs/1/command" -Method Post -Headers $h -ContentType application/json -Body '{"type":"message","arg":"5 minutes left"}'
irm "$s/api/audit" -Headers $h
```
Free and grace minutes default to Settings (`PUT /api/settings/free_minutes?value=5`) and can be set per session.

## Test checklist (real Windows)
1. `dotnet test` passes in both test projects (unit tests, and integration tests that run the real server).
2. Pair a client both ways (automatic and manual), try a wrong code, a code used twice, and a wrong `-Fingerprint` (must be refused); `GET /api/pcs` shows it online. Stop the agent service: shows offline within seconds.
3. Start a 2-minute session with 1 free and 1 grace: phases go Active, Grace, session ends, Lock sent (expect the "not installed" error for now, logged in audit).
4. Restart the server mid-session: remaining time is unchanged afterwards.
5. Pause, wait, resume: the paused time is not charged.
6. Lock screen, timer overlay and Message pop-up: follow `docs/CLIENT-SETUP.md` checklist. Restart and shutdown commands reach the client.
7. `GET /api/audit/verify` returns ok; wrong-password logins are logged and lock out after 5 tries.
8. Maintenance: on the Staff page add a staff member with a PIN. On a locked PC press Ctrl+Shift+M, sign in with a reason: it unlocks, the overlay shows amber "Maintenance". Try a wrong PIN 5 times (lockout). Start one from the dashboard; extend; end (PC locks). Let one expire (PC locks, audit shows maintenance.expired). Try to start a session on a PC in maintenance (refused) and maintenance on a PC with a session (refused).
9. Security: browse to `http://<server>:5080` (must not answer), restart the server and confirm clients reconnect, sign out and confirm the old token no longer works, as a standard Windows user try to open `C:\ProgramData\Gropik` (must be denied), and check `docs/SECURITY.md` items against your setup.
10. Remote view: from a client's panel click Remote view and control. The red banner appears on the PC and the screen shows in the dashboard. Move the mouse in the viewer with control off (nothing happens on the PC). Turn control on: mouse, right-click, wheel and typing work. Disconnect: banner disappears. Open it in two browsers (the second must be refused). Stop the agent mid-session (viewer shows Disconnected). Check the audit log for remote.start, remote.control_on and remote.end. Run a program as a standard user that tries to connect to the agent pipes (must be rejected, see the agent log).
11. Power: follow `docs/POWER-AND-RECOVERY.md` (pull a client's power mid-session; restart; sleep; stop the server while a client runs).
12. Plans: create a plan (1 Hour = 10), start a session from it (panel shows the price), add time from another plan and from Custom, change the plan afterwards (the running session must not change), start an open plan with a rate and watch the amount grow, press Reset (full time back, same amount, audit entry), turn a plan off (it disappears from Start session).
13. Reports: run a few sessions (plan, custom, extension, one open timer), open Reports. Check today's revenue against the amounts shown on the PC panels, change the range, export the CSV and open it in Excel, sign in as staff (must be refused until the owner enables it in Settings), and check the audit log shows `report.exported`.
14. PC details: select a connected client and check the live numbers move and the hardware list is right (Windows, processor, memory, graphics, disks, IP and MAC); turn the PC off and confirm the hardware details stay visible. Programs: open the list, close a harmless program (Notepad); confirm protected ones cannot be closed. Wake up: shut the PC down fully, press Wake up. Run command: it must be refused until switched on in Settings, owner only, ask for the password every time, stop a long command (`ping -n 200 127.0.0.1`) at the time limit, and the audit log must show the command.
15. Remote quality: open Remote view on a client. The line next to the title must show size, fps, Mbps and latency. Leave the PC idle (the picture sharpens and the bandwidth drops to almost nothing), drag a window around (fps rises), play a video full-screen (still smooth, no growing delay). Switch between Low, High and Max and watch the numbers change. Slow the link (for example the viewer on Wi-Fi far from the router, or a browser throttle to Fast 3G) and watch Auto step the level down instead of freezing. Move the mouse in control mode: the delay between your movement and the cursor on the PC must feel immediate on a wired LAN.
16. Offline free use: follow `docs/OFFLINE-MODE.md` (stop the server, wait the time, PC opens; pull a cable with the server running, PC must not open; start the server, warning then lock; check `pc.free_use` in the audit log).
