<#
.SYNOPSIS
  Makes sure a solution file exists and contains every project in the repository. Safe to run any number of times.

.DESCRIPTION
  - If a .sln or .slnx file is already in the repository root it is reused, never created again.
  - Otherwise one is created with "dotnet new sln". Which file name that produces depends on the SDK (.NET 8 makes Gropik.sln, .NET 10
    makes Gropik.slnx), so the file that really appeared is looked up afterwards instead of being assumed.
  - Every .csproj under the repository (not under bin, obj, dist, installer-out, TestResults) that is not in the solution yet is added.
  - At the end it checks that all projects are in the solution, and throws if not.
  - Returns the full path of the solution, and writes "solution=<relative path>" to $GITHUB_OUTPUT when run by GitHub Actions.
#>
[CmdletBinding()]
param([string]$Name = "Gropik")

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

# A failing "dotnet" call does not stop a PowerShell script by itself: check the exit code every time.
function Invoke-Dotnet {
    & dotnet @args *>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' ') failed (exit code $LASTEXITCODE)." }
}

function Find-Solution {
    $found = @(Get-ChildItem -LiteralPath $root -File | Where-Object { $_.Extension -in ".sln", ".slnx" })
    if ($found.Count -eq 0) { return $null }
    # Prefer ours (classic .sln first, then .slnx), then anything else, always the same choice.
    $rank = { if ($_.Name -eq "$Name.sln") { 0 } elseif ($_.Name -eq "$Name.slnx") { 1 } else { 2 } }
    return ($found | Sort-Object @{ Expression = $rank }, Name | Select-Object -First 1).FullName
}

Push-Location $root
try {
    $sln = Find-Solution
    if ($sln) {
        Write-Host "Using the existing solution: $sln"
    }
    else {
        Write-Host "No solution file found in $root. Creating '$Name' with SDK $(& dotnet --version)."
        Invoke-Dotnet new sln -n $Name
        $sln = Find-Solution
        if (-not $sln) {
            $present = (Get-ChildItem -LiteralPath $root -File | ForEach-Object { $_.Name }) -join ", "
            throw "'dotnet new sln -n $Name' reported success, but no .sln or .slnx file appeared in $root. Files there: $present"
        }
        Write-Host "Created: $sln"
    }

    $excluded = '[\\/](bin|obj|dist|installer-out|TestResults|node_modules|\.git)[\\/]'
    $projects = @(Get-ChildItem -LiteralPath $root -Recurse -File -Filter *.csproj |
        Where-Object { $_.FullName -notmatch $excluded } | Sort-Object FullName)
    if ($projects.Count -eq 0) { throw "No .csproj files were found under $root." }

    # "dotnet sln <file> list" prints a header, a line of dashes, then one project path per line (relative to the solution).
    function Get-SolutionProjects {
        $lines = @(& dotnet sln $sln list)
        if ($LASTEXITCODE -ne 0) { throw "dotnet sln '$sln' list failed (exit code $LASTEXITCODE)." }
        $result = @(); $afterHeader = $false
        foreach ($line in $lines) {
            $t = "$line".Trim()
            if ($t -match '^-{3,}$') { $afterHeader = $true; continue }
            if ($afterHeader -and $t) { $result += [IO.Path]::GetFullPath((Join-Path $root $t)) }
        }
        return , $result
    }

    $have = Get-SolutionProjects
    $missing = @($projects | Where-Object { $have -notcontains $_.FullName })
    if ($missing.Count -gt 0) {
        Write-Host "Adding $($missing.Count) project(s) to the solution."
        $addArgs = @("sln", $sln, "add") + @($missing | ForEach-Object { $_.FullName })
        Invoke-Dotnet @addArgs
    }
    else { Write-Host "All $($projects.Count) projects are already in the solution." }

    $have = Get-SolutionProjects
    $stillMissing = @($projects | Where-Object { $have -notcontains $_.FullName })
    if ($stillMissing.Count -gt 0) { throw "These projects are still not in the solution: $(($stillMissing | ForEach-Object { $_.FullName }) -join ', ')" }

    Write-Host "Solution '$sln' contains $($have.Count) project(s):"
    foreach ($p in $have) { Write-Host "  $($p.Substring($root.Length).TrimStart('\', '/'))" }

    $relative = $sln.Substring($root.Length).TrimStart('\', '/')
    if ($env:GITHUB_OUTPUT) { "solution=$relative" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8 }
    return $sln
}
finally { Pop-Location }
