# Build-WebPanel-Cpz.ps1
#
# Drives Visual Studio 2008's DTE (COM automation) to build the
# Mpc3WebPanel SIMPL# Pro program and produce a deployable .cpz.
#
# Same shape as Build-Cpz.ps1 (which builds the Mpc3HaBridge program),
# pointed at the sibling solution for the new standalone web panel.
#
# Prereqs:
#   - Visual Studio 2008 Professional (SP1)
#   - Crestron SIMPL# Pro plugin installed and registered in VS 2008
#   - .NET Compact Framework 3.5 SDK
#
# Usage:
#   .\tools\Build-WebPanel-Cpz.ps1
#
# Output: crestron\Mpc3WebPanel\bin\Release\Mpc3WebPanel.cpz

[CmdletBinding()]
param(
    [string]$SolutionPath = (Join-Path $PSScriptRoot '..\crestron\Mpc3WebPanel.sln'),
    [string]$Configuration = 'Release',
    [int]$WaitMaxSeconds = 180
)

$ErrorActionPreference = 'Stop'

$SolutionPath = (Resolve-Path $SolutionPath).Path
if (-not (Test-Path $SolutionPath)) {
    Write-Host "ERROR: solution not found: $SolutionPath" -ForegroundColor Red
    exit 1
}

# Regenerate Web\Assets.cs from the .html/.css/.js sources before kicking
# off the DTE build. Cheap (read 3 files, write 1) and keeps the inline
# assets in sync without anyone having to remember.
Write-Host "Regenerating Web/Assets.cs from sources..." -ForegroundColor Cyan
& (Join-Path $PSScriptRoot 'Gen-WebPanelAssets.ps1')

Write-Host "Launching VS 2008 DTE..." -ForegroundColor Cyan
$dte = New-Object -ComObject VisualStudio.DTE.9.0
$dte.UserControl = $false

try {
    Write-Host "Opening solution: $SolutionPath" -ForegroundColor Cyan
    $dte.Solution.Open($SolutionPath)
    Start-Sleep -Seconds 3   # plugin loads its own targets here

    $sb = $dte.Solution.SolutionBuild
    $sb.SolutionConfigurations.Item($Configuration).Activate()

    Write-Host "Building ($Configuration)..." -ForegroundColor Cyan
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $sb.Build($false)

    while ($sb.BuildState -ne 3 -and $sw.Elapsed.TotalSeconds -lt $WaitMaxSeconds) {
        Start-Sleep -Milliseconds 500
    }
    $sw.Stop()

    if ($sb.BuildState -ne 3) {
        Write-Host "ERROR: build timed out after $WaitMaxSeconds seconds" -ForegroundColor Red
        exit 2
    }

    $rc = $sb.LastBuildInfo
    if ($rc -eq 0) {
        Write-Host "Build succeeded in $([math]::Round($sw.Elapsed.TotalSeconds, 1))s" -ForegroundColor Green
    } else {
        Write-Host "WARNING: $rc project(s) failed to build" -ForegroundColor Yellow
    }

    Start-Sleep -Seconds 3   # let the plugin's post-build packaging finish
} finally {
    Write-Host "Quitting DTE..." -ForegroundColor Cyan
    try { $dte.Quit() } catch { }
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($dte) | Out-Null
    [GC]::Collect()
    [GC]::WaitForPendingFinalizers()
}

$cpz = Get-ChildItem (Split-Path $SolutionPath -Parent) -Filter 'Mpc3WebPanel*.cpz' -Recurse -ErrorAction SilentlyContinue |
       Sort-Object LastWriteTime -Descending | Select-Object -First 1

if ($cpz) {
    Write-Host ''
    Write-Host "PRODUCED:  $($cpz.FullName)" -ForegroundColor Green
    Write-Host "Size:      $([math]::Round($cpz.Length / 1024, 1)) KB"
    Write-Host "Modified:  $($cpz.LastWriteTime)"
} else {
    Write-Host ''
    Write-Host "WARNING: no .cpz produced. The SIMPL# Pro plugin may have failed silently." -ForegroundColor Yellow
    Write-Host "         Open $SolutionPath in VS 2008 manually and try Build > Rebuild." -ForegroundColor Yellow
    exit 3
}
