<#
.SYNOPSIS
  Launch the MPC3 Web Remote as a standalone Windows app.

.DESCRIPTION
  Serves web-remote/ via python's http.server on localhost, then opens
  Microsoft Edge in --app mode pointing at it. The Edge window has no
  browser chrome, no tabs, no address bar — it looks and acts like a
  native app. When the app window is closed, the local server stops.

  The Edge profile is isolated under %LOCALAPPDATA%\MPC3WebRemote so it
  gets its own taskbar identity and doesn't share cookies or extensions
  with regular Edge.

.PARAMETER Port
  Local TCP port for the HTTP server. Defaults to 8765. If busy, the
  script tries the next 10 ports.

.PARAMETER NoLaunch
  Start the server only — don't open Edge. Useful when you want to hit
  http://localhost:<port>/ from another browser or device on the LAN.

.PARAMETER InstallShortcut
  Create a Start Menu / Desktop shortcut named "MPC3 Web Remote" that
  re-runs this script, then exit. No server is started during install.

.EXAMPLE
  .\Start-WebRemote.ps1
  Starts on 8765 and opens the app window.

.EXAMPLE
  .\Start-WebRemote.ps1 -InstallShortcut
  Creates "MPC3 Web Remote" shortcuts so you can launch from Start Menu.
#>

[CmdletBinding()]
param(
    [int]$Port = 8765,
    [switch]$NoLaunch,
    [switch]$InstallShortcut
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$appName = 'MPC3 Web Remote'

function Write-Info($msg)  { Write-Host "[mpc3-web]  $msg" -ForegroundColor Cyan }
function Write-Warn2($msg) { Write-Host "[mpc3-web] !$msg" -ForegroundColor Yellow }
function Write-Err2($msg)  { Write-Host "[mpc3-web] X $msg" -ForegroundColor Red }

# ---------------- Install shortcut and exit ----------------
if ($InstallShortcut) {
    $script = Join-Path $root 'Start-WebRemote.ps1'
    $iconCandidate = Join-Path $root 'app-icon.ico'
    $target = "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
    $args = "-NoLogo -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$script`""
    $startMenuDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
    foreach ($dest in @($startMenuDir, [Environment]::GetFolderPath('Desktop'))) {
        $lnkPath = Join-Path $dest "$appName.lnk"
        $wsh = New-Object -ComObject WScript.Shell
        $lnk = $wsh.CreateShortcut($lnkPath)
        $lnk.TargetPath = $target
        $lnk.Arguments = $args
        $lnk.WorkingDirectory = $root
        if (Test-Path $iconCandidate) { $lnk.IconLocation = $iconCandidate }
        $lnk.Description = 'MPC3 Living Room soft remote'
        $lnk.Save()
        Write-Info "Shortcut created: $lnkPath"
    }
    return
}

# ---------------- Pre-flight ----------------
$python = (Get-Command python -ErrorAction SilentlyContinue).Source
if (-not $python) { $python = (Get-Command python3 -ErrorAction SilentlyContinue).Source }
if (-not $python) {
    Write-Err2 'No python in PATH. Install Python 3 or change this script to use another static server.'
    exit 1
}

$cfg = Join-Path $root 'config.js'
if (-not (Test-Path $cfg)) {
    Write-Err2 "config.js missing. Copy config.example.js to config.js and edit credentials."
    exit 1
}

# Find a free port starting at $Port
function Test-PortFree([int]$p) {
    try {
        $l = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $p)
        $l.Start(); $l.Stop(); return $true
    } catch { return $false }
}
$chosen = $null
for ($p = $Port; $p -lt $Port + 10; $p++) {
    if (Test-PortFree $p) { $chosen = $p; break }
}
if (-not $chosen) {
    Write-Err2 "No free port found in range $Port..$($Port+9)"
    exit 1
}
if ($chosen -ne $Port) { Write-Warn2 "Port $Port busy, using $chosen instead." }

# ---------------- Start the HTTP server ----------------
$url = "http://localhost:$chosen/"
Write-Info "Serving $root at $url"
# Use a quoted Arguments string (compatible with both PS 5.1 / .NET Framework and PS 7).
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $python
$psi.Arguments = "-m http.server $chosen --bind 127.0.0.1"
$psi.WorkingDirectory = $root
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError  = $true
$psi.CreateNoWindow = $true
$server = [System.Diagnostics.Process]::Start($psi)
if (-not $server) { Write-Err2 'Failed to launch python http.server'; exit 1 }

# Wait briefly for the listener to bind
$ready = $false
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Milliseconds 100
    if (-not (Test-PortFree $chosen)) { $ready = $true; break }
}
if (-not $ready) {
    Write-Warn2 'Server did not bind within 3s, continuing anyway.'
}

# ---------------- Launch Edge in --app mode ----------------
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
if (-not (Test-Path $edge)) { $edge = "${env:ProgramFiles}\Microsoft\Edge\Application\msedge.exe" }

$edgeProc = $null
if (-not $NoLaunch) {
    if (Test-Path $edge) {
        $profileDir = Join-Path $env:LOCALAPPDATA 'MPC3WebRemote\edge-profile'
        if (-not (Test-Path $profileDir)) { New-Item -ItemType Directory -Path $profileDir -Force | Out-Null }
        $edgeArgs = @(
            "--app=$url",
            "--user-data-dir=$profileDir",
            '--window-size=760,520',
            '--no-first-run',
            '--no-default-browser-check'
        )
        $edgeProc = Start-Process -FilePath $edge -ArgumentList $edgeArgs -PassThru
        Write-Info "Edge app window started (PID $($edgeProc.Id))."
    } else {
        Write-Warn2 'Edge not found, opening default browser instead.'
        Start-Process $url
    }
} else {
    Write-Info 'Server running. Open in any browser. Ctrl+C here to stop.'
}

# ---------------- Wait / clean up ----------------
try {
    if ($edgeProc) {
        # Wait for the app window to close, then tear down the server.
        $edgeProc.WaitForExit()
        Write-Info 'Edge app window closed. Stopping server.'
    } else {
        Write-Info 'Press Ctrl+C to stop.'
        while (-not $server.HasExited) { Start-Sleep -Seconds 1 }
    }
} finally {
    if ($server -and -not $server.HasExited) {
        try { $server.Kill($true) } catch { try { $server.Kill() } catch {} }
    }
}
