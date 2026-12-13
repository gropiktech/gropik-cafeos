<#
  Gropik CaféOS setup: one program, two roles.
    Server = the admin PC (dashboard, timers, database).   Client = a customer PC (agent + lock screen).
  Interactive:   double-click Setup.cmd
  Unattended (elevated PowerShell):
    .\setup.ps1 -Role Server
    .\setup.ps1 -Role Client -Code 1234-5678 -Name PC-01                                   (finds the server, asks you to confirm its fingerprint)
    .\setup.ps1 -Role Client -Server https://192.168.1.10:5443 -Fingerprint AB:CD:.. -Code 1234-5678 -Name PC-01 -Yes
  Remove:  .\setup.ps1 -Uninstall [-Purge]      (-Purge also deletes C:\ProgramData\Gropik: database, keys, pairing)
#>
param(
  [ValidateSet("Server", "Client")][string]$Role,
  [string]$Server, [string]$Fingerprint, [string]$Code, [string]$Name,
  [switch]$Yes, [switch]$Uninstall, [switch]$Purge, [switch]$Pause, [switch]$FromRegistry
)
$ErrorActionPreference = "Stop"
$root = "C:\Program Files\Gropik"; $data = "C:\ProgramData\Gropik"
$runKey = "HKLM:\Software\Microsoft\Windows\CurrentVersion\Run"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  throw "Run as Administrator (right-click Setup.cmd, or use an elevated PowerShell)."
}

function Disable-Sleep {
  # A PC that sleeps or hibernates drops off the server and loses the customer's time. Keep both PCs awake.
  powercfg /change standby-timeout-ac 0 | Out-Null
  powercfg /change hibernate-timeout-ac 0 | Out-Null
}
function Stop-GropikService($n) {
  if (Get-Service $n -ErrorAction SilentlyContinue) { Stop-Service $n -Force -ErrorAction SilentlyContinue; Start-Sleep 1 }
}
function New-GropikService($n, $display, $exe, $account) {
  if (Get-Service $n -ErrorAction SilentlyContinue) { return }
  $scArgs = @("create", $n, "binPath=", "`"$exe`"", "start=", "auto", "DisplayName=", $display)
  if ($account) { $scArgs += @("obj=", $account) }
  sc.exe @scArgs | Out-Null
  sc.exe failure $n reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null
}

# ---------------------------------------------------------------- options from the MSI
# The MSI stores what you typed (ROLE, PAIRCODE, PCNAME, SERVERURL, FINGERPRINT) in HKLM\SOFTWARE\Gropik\Setup instead of building a command line,
# so no typed text is ever parsed as part of a command. They are read once, checked below, and the key is deleted (it holds the pairing code).
if ($FromRegistry) {
  try { Start-Transcript -Path "$env:windir\Temp\GropikSetup.log" -Force | Out-Null } catch { }
  $k = "HKLM:\SOFTWARE\Gropik\Setup"
  if (-not $Uninstall) {
    if (-not (Test-Path $k)) { Write-Host "No setup options were given (a repair or no change). Nothing to do."; return }
    $o = Get-ItemProperty $k
    Remove-Item $k -Recurse -Force
    if ($o.Role) { $Role = $o.Role }
    $Code = $o.Code; $Name = $o.Name; $Server = $o.Server; $Fingerprint = $o.Fingerprint
    if ($Fingerprint) { $Yes = $true }     # nobody is at the screen to confirm it: giving the fingerprint is the confirmation
    elseif ($Role -eq "Client" -and $Code) { throw "A client installed by MSI needs FINGERPRINT (the server certificate fingerprint from the dashboard), because nobody can confirm it on screen." }
  }
}

# ---------------------------------------------------------------- check what was typed
function Assert-Match($value, $pattern, $what) { if ($value -and ($value -notmatch $pattern)) { throw "Invalid $what." } }
Assert-Match $Code '^\d{4}-\d{4}$' "pairing code"
Assert-Match $Name '^[A-Za-z0-9 _-]{1,40}$' "PC name"
Assert-Match $Server '^https://[A-Za-z0-9:/._\[\]-]+$' "server address (it must start with https://)"
Assert-Match $Fingerprint '^[0-9A-Fa-f: ]{64,95}$' "fingerprint"

# ---------------------------------------------------------------- uninstall
if ($Uninstall) {
  foreach ($s in "GropikAgent", "GropikServer") { Stop-GropikService $s; if (Get-Service $s -ErrorAction SilentlyContinue) { sc.exe delete $s | Out-Null } }
  Remove-ItemProperty -Path $runKey -Name GropikLauncher -ErrorAction SilentlyContinue
  Get-Process GropikLauncher -ErrorAction SilentlyContinue | Stop-Process -Force
  Get-NetFirewallRule -DisplayName "Gropik*" -ErrorAction SilentlyContinue | Remove-NetFirewallRule
  Get-ChildItem Cert:\LocalMachine\Root | Where-Object { $_.Subject -like "CN=Gropik CafeOS Server*" } | Remove-Item -ErrorAction SilentlyContinue
  Remove-Item "$root\Server", "$root\Agent", "$root\Launcher" -Recurse -Force -ErrorAction SilentlyContinue
  if ($Purge) { Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue; Write-Host "Removed everything, including data and keys." }
  else { Write-Host "Removed. Data and keys remain in $data (use -Purge to delete them)." }
  return
}

# ---------------------------------------------------------------- choose role
if (-not $Role) {
  Write-Host ""; Write-Host "Gropik CaféOS setup"; Write-Host "  1) Server  - this is the admin PC (dashboard, timers, database)"
  Write-Host "  2) Client  - this is a customer PC (lock screen, timer, remote control by the server)"
  $c = Read-Host "Choose 1 or 2"
  $Role = switch ($c) { "1" { "Server" } "2" { "Client" } default { throw "Please run again and choose 1 or 2." } }
}
New-Item -ItemType Directory -Force $root, $data | Out-Null

# ---------------------------------------------------------------- server
function Install-Server {
  if (Test-Path "$root\Agent") { throw "This PC is already a Client. A PC is either the server or a client. Run -Uninstall first." }
  $dir = "$root\Server"; $acct = "NT SERVICE\GropikServer"
  Stop-GropikService GropikServer
  New-Item -ItemType Directory -Force $dir | Out-Null
  Copy-Item "$PSScriptRoot\server\*" $dir -Recurse -Force
  New-GropikService GropikServer "Gropik CaféOS Server" "$dir\Gropik.Server.exe" $acct   # least-privilege virtual account, not SYSTEM
  sc.exe sidtype GropikServer unrestricted | Out-Null
  # Data folder (database, certificate key): only SYSTEM, Administrators and the server's own account.
  icacls $data /inheritance:r /grant:r "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" "${acct}:(OI)(CI)F" | Out-Null
  # Reachable from the local network only, and only on private/domain networks.
  foreach ($r in @(@("Gropik Server (HTTPS)", "TCP", 5443), @("Gropik Discovery", "UDP", 5081))) {
    Get-NetFirewallRule -DisplayName $r[0] -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    New-NetFirewallRule -DisplayName $r[0] -Direction Inbound -Protocol $r[1] -LocalPort $r[2] -Profile Private, Domain -RemoteAddress LocalSubnet -Action Allow | Out-Null
  }
  Disable-Sleep
  Start-Service GropikServer
  $cer = "$data\server.cer"
  for ($i = 0; $i -lt 40 -and -not (Test-Path $cer); $i++) { Start-Sleep -Milliseconds 500 }
  if (-not (Test-Path $cer)) { throw "The server did not start. Look at Event Viewer, Windows Logs, Application." }
  Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\Root | Out-Null    # so this PC's browser trusts the dashboard
  $fp = (Get-FileHash $cer -Algorithm SHA256).Hash -replace '(..)(?!$)', '$1:'
  Write-Host ""; Write-Host "Server installed and running." -ForegroundColor Green
  Write-Host "  Dashboard:   https://localhost:5443"
  Write-Host "  First login: see $data\first-run-owner.txt (username owner). Change the password on the Staff page, then delete that file."
  Write-Host "  Fingerprint: $fp"
  Write-Host "  Keep this fingerprint: each new client asks you to confirm it."
  Write-Host "  Tip: give this PC a fixed IP address (reservation on your router)."
}

# ---------------------------------------------------------------- client
function Install-Client {
  if (Test-Path "$root\Server") { throw "This PC is already the Server. Use a different PC for clients (or a virtual machine for testing)." }
  $alreadyPaired = Test-Path "$data\agent.json"      # an upgrade of a paired PC needs no new code
  if (-not $alreadyPaired) {
    if (-not $Code) { $script:Code = Read-Host "Pairing code (Dashboard > Settings > Generate pairing code)" }
    if (-not $Name) { $script:Name = Read-Host "Name for this PC (for example PC-01)" }
  }
  $dir = "$root\Agent"; $ldir = "$root\Launcher"
  Stop-GropikService GropikAgent
  Get-Process GropikLauncher -ErrorAction SilentlyContinue | Stop-Process -Force
  New-Item -ItemType Directory -Force $dir, $ldir | Out-Null
  Copy-Item "$PSScriptRoot\agent\*" $dir -Recurse -Force
  Copy-Item "$PSScriptRoot\launcher\*" $ldir -Recurse -Force
  icacls $data /inheritance:r /grant:r "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" | Out-Null   # PC key stays out of reach of customers

  if ($Code -or -not $alreadyPaired) {
    $a = @("pair", "--code", $Code, "--name", $Name)
    if ($Server) { $a += @("--server", $Server) }
    if ($Fingerprint) { $a += @("--fingerprint", $Fingerprint) }
    if ($Yes) { $a += "--yes" }
    & "$dir\GropikAgent.exe" @a
    if ($LASTEXITCODE -ne 0) { throw "Pairing failed. Nothing was started." }
  }

  New-GropikService GropikAgent "Gropik CaféOS Agent" "$dir\GropikAgent.exe" $null          # needs SYSTEM to restart the PC and start the lock screen
  New-ItemProperty -Path $runKey -Name GropikLauncher -Value "`"$ldir\GropikLauncher.exe`"" -PropertyType String -Force | Out-Null
  Disable-Sleep
  Start-Service GropikAgent
  Write-Host ""; Write-Host "Client installed and running. The lock screen appears within a few seconds." -ForegroundColor Green
  Write-Host "WARNING: this PC now locks itself. Test on a spare PC or VM first. To undo: .\setup.ps1 -Uninstall"
  Write-Host "Security: customers should use a standard (non-admin) Windows account. See docs\CLIENT-SETUP.md."
}

try { if ($Role -eq "Server") { Install-Server } else { Install-Client } }
catch {
  Write-Host ""; Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
  if ($Pause) { Read-Host "Press Enter to close" }
  exit 1
}
if ($Pause) { Read-Host "Press Enter to close" }
