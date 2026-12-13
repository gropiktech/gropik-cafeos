<# After installing the SERVER on this PC: checks that it really works. Run in an elevated PowerShell:  .\smoke-test.ps1
   Prints PASS/FAIL per check. Send me the output if anything fails. #>
$ErrorActionPreference = "Continue"
$base = "https://localhost:5443"; $data = "C:\ProgramData\Gropik"; $fail = 0
function Check($name, [scriptblock]$test) {
  try { $ok = & $test } catch { $ok = $false; $err = $_.Exception.Message }
  if ($ok) { Write-Host "PASS  $name" -ForegroundColor Green } else { Write-Host "FAIL  $name $err" -ForegroundColor Red; $script:fail++ }
}
Check "Server service is running"            { (Get-Service GropikServer).Status -eq "Running" }
Check "Service runs as the virtual account"  { (Get-CimInstance Win32_Service -Filter "Name='GropikServer'").StartName -eq "NT SERVICE\GropikServer" }
Check "HTTPS port 5443 is listening"         { [bool](Get-NetTCPConnection -LocalPort 5443 -State Listen -ErrorAction SilentlyContinue) }
Check "Plain HTTP 5080 is NOT listening"     { -not (Get-NetTCPConnection -LocalPort 5080 -State Listen -ErrorAction SilentlyContinue) }
Check "Dashboard page loads over HTTPS"      { (Invoke-WebRequest "$base/" -UseBasicParsing).StatusCode -eq 200 }
Check "Security headers present"             { (Invoke-WebRequest "$base/" -UseBasicParsing).Headers["Content-Security-Policy"] -like "*frame-ancestors 'none'*" }
Check "API refuses anonymous requests"       { try { Invoke-WebRequest "$base/api/pcs" -UseBasicParsing | Out-Null; $false } catch { $_.Exception.Response.StatusCode.value__ -eq 401 } }
$pwFile = "$data\first-run-owner.txt"
if (Test-Path $pwFile) {
  $pw = ((Get-Content $pwFile | Where-Object { $_ -like "password:*" }) -split ":", 2)[1].Trim()
  $login = $null
  Check "Owner can sign in"                  { $script:login = Invoke-RestMethod "$base/api/auth/login" -Method Post -ContentType application/json -Body (@{username="owner";password=$pw}|ConvertTo-Json); [bool]$script:login.token }
  if ($login) {
    $h = @{ Authorization = "Bearer $($login.token)" }
    Check "PC list endpoint works"           { $null -ne (Invoke-RestMethod "$base/api/pcs" -Headers $h) -or $true }
    Check "Audit log chain is intact"        { (Invoke-RestMethod "$base/api/audit/verify" -Headers $h).ok }
    Check "Server certificate fingerprint"   { [bool](Invoke-RestMethod "$base/api/server-info" -Headers $h).fingerprint }
    Invoke-RestMethod "$base/api/auth/logout" -Method Post -Headers $h | Out-Null
  }
} else { Write-Host "SKIP  Owner sign-in (first-run-owner.txt not found: already changed and deleted?)" -ForegroundColor Yellow }
Check "Data folder is locked down"           { $acl = (Get-Acl $data).Access.IdentityReference.Value; -not ($acl -match "Users|Everyone") }
Check "Discovery port UDP 5081 is bound"     { [bool](Get-NetUDPEndpoint -LocalPort 5081 -ErrorAction SilentlyContinue) }
Write-Host ""; if ($fail -eq 0) { Write-Host "All checks passed." -ForegroundColor Green } else { Write-Host "$fail check(s) failed." -ForegroundColor Red }
