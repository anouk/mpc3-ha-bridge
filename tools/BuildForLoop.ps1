# BuildForLoop.ps1
#
# Wrapper around Build-Cpz.ps1 designed to be invoked by a Windows
# scheduled task running as the interactive user. Captures all output
# to .build.log and writes the exit code to .build.done so a poller
# in another session (e.g. Claude Code) can detect completion.
#
# Lifecycle:
#   .build.lock   - present while the build is running
#   .build.log    - full captured output (stdout + stderr + warning + info)
#   .build.done   - present only after the build exits; contents = exit code
#                   (0 = success, anything else = failure)
#
# Poller pattern:
#   1. Delete .build.done before triggering the task (so an old marker
#      can't be mistaken for a fresh result).
#   2. schtasks /run /tn "MPC3-Build"
#   3. Wait until .build.done exists AND .build.lock does not.
#   4. Read .build.done for exit code, .build.log for diagnostics.

[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo

# Stale markers from a prior run would confuse the poller — clean them
# up at the start of every invocation so the new run owns the files.
Remove-Item -ErrorAction SilentlyContinue '.build.done', '.build.log'
Set-Content -Path '.build.lock' -Value ("started {0:s}" -f (Get-Date)) -Encoding ascii

$exitCode = 99
try {
    # *>&1 folds every stream (errors, warnings, info, verbose) into the
    # success stream so a single Tee-Object captures the lot.
    & "$repo\tools\Build-Cpz.ps1" *>&1 | Tee-Object -FilePath '.build.log'
    $exitCode = if ($LASTEXITCODE -ne $null) { $LASTEXITCODE } else { 0 }
} catch {
    "EXCEPTION: $_" | Out-File -Append -Encoding utf8 '.build.log'
    $exitCode = 98
} finally {
    Set-Content -Path '.build.done' -Value ([string]$exitCode) -Encoding ascii
    Remove-Item -ErrorAction SilentlyContinue '.build.lock'
}
