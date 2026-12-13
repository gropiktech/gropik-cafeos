<#
.SYNOPSIS
  Restore, build and test everything, then package it: dist\ and Gropik-CafeOS-Setup.zip.

.PARAMETER Solution
  Path to the solution. When omitted, tools\init-solution.ps1 finds or creates it.

.PARAMETER PackageOnly
  Skip restore, build and test. The GitHub workflow runs those as separate steps so a failure shows exactly where it happened,
  and then calls this script with -PackageOnly.

The .NET runtime is bundled (self-contained), so the PCs need nothing installed first. That makes the package larger (roughly 300 MB).
#>
[CmdletBinding()]
param([string]$Solution, [switch]$PackageOnly)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $root

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' ') failed (exit code $LASTEXITCODE)." }
}

if (-not $PackageOnly) {
    if (-not $Solution) { $Solution = @(& "$PSScriptRoot/init-solution.ps1")[-1] }
    Invoke-Dotnet sln $Solution list
    Invoke-Dotnet restore $Solution
    Invoke-Dotnet build $Solution -c Release --no-restore
    if (Test-Path TestResults) { Remove-Item TestResults -Recurse -Force }
    Invoke-Dotnet test $Solution -c Release --no-build --logger trx --results-directory TestResults
}

if (Test-Path dist) { Remove-Item dist -Recurse -Force }
$apps = @(
    @{ Project = "src/Gropik.Server/Gropik.Server.csproj";     Out = "dist/server";   Exe = "Gropik.Server.exe" },
    @{ Project = "src/Gropik.Agent/Gropik.Agent.csproj";       Out = "dist/agent";    Exe = "GropikAgent.exe" },
    @{ Project = "src/Gropik.Launcher/Gropik.Launcher.csproj"; Out = "dist/launcher"; Exe = "GropikLauncher.exe" }
)
foreach ($a in $apps) {
    Invoke-Dotnet publish $a.Project -c Release -r win-x64 --self-contained true -o $a.Out
    if (-not (Test-Path (Join-Path $a.Out $a.Exe))) { throw "Publishing $($a.Project) did not produce $($a.Out)/$($a.Exe), which setup.ps1 needs." }
}

Copy-Item tools/setup.ps1, tools/Setup.cmd -Destination dist -Force
Copy-Item docs -Destination dist/docs -Recurse -Force
Compress-Archive -Path "dist\*" -DestinationPath Gropik-CafeOS-Setup.zip -Force
Write-Host "Done. dist\ and Gropik-CafeOS-Setup.zip are ready."
