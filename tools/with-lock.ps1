#Requires -Version 7.0
<#
.SYNOPSIS
  Runs one visible or timed Shotgun invocation under the shared desktop lock (see README, Testing).

.DESCRIPTION
  - Takes D:\Projects\Shotgun\.desktop.lock atomically (CreateNew). If it is held, waits 5-10 s and retries; a lock
    whose file is older than 6 minutes is stale. A stale lock is taken over by an atomic rename to a name of our own
    (only one waiter's rename can succeed), and the renamed file is checked to be the stale lock that was seen; then
    the waiter competes for a new lock with CreateNew like everyone else. (Deleting it instead let two waiters that
    both saw it stale each delete it, the second deleting the first one's new lock.) While the run lasts the lock is
    touched every 30 s, so a long --measure is never mistaken for stale.
  - Refuses to run without --exit-after.
  - Adds an isolated --profile-dir under .test-profiles\ unless one was passed, and deletes it afterwards
    (rule 7). A profile passed by the caller is left for the caller to delete.
  - Starts exactly one process, with each argument passed verbatim (ProcessStartInfo.ArgumentList, no string
    joining), waits up to -TimeoutSec, and on overrun kills only that PID and its descendants (processes it started).
  - Releases the lock in `finally`, only if it still holds our marker.
  - Exit code: the child's, 124 on timeout.

.EXAMPLE
  pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 120 --selftest --exit-after 90

.EXAMPLE
  & tools\with-lock.ps1 -Exe $exe -TimeoutSec 180 --selftest-dpi --exit-after 150 --shots-dir screenshots

.NOTES
  App arguments go last, after the script's own parameters. Do not put a bare `--` before them under `pwsh -File`
  (PowerShell rejects it there); in-session `&` accepts both forms. Do not name a parameter $Args (automatic
  variable) and do not pass a string[] through -File: both broke the spike's wrapper.
#>
# PositionalBinding off: otherwise PowerShell gives -TimeoutSec, -LockWaitSec... implicit positions and the first
# app argument binds to one of them.
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory)] [string] $Exe,
    [int] $TimeoutSec = 180,
    [int] $LockWaitSec = 1200,
    [string] $Owner = "shotgun-test",
    [switch] $KeepProfile,
    # Tests of this script only (tools/test-with-lock.ps1): a lock file other than the shared desktop lock.
    [string] $LockPath = "",
    [Parameter(ValueFromRemainingArguments)] [string[]] $AppArgs = @()
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$lock = if ($LockPath) { $LockPath } else { Join-Path $repo '.desktop.lock' }
$staleAfter = [TimeSpan]::FromMinutes(6)

$exePath = (Resolve-Path -LiteralPath $Exe).Path
$childArgs = [System.Collections.Generic.List[string]]::new()
foreach ($a in $AppArgs) { if ($a -ne '--') { $childArgs.Add($a) } }
if (-not $childArgs.Contains('--exit-after')) { throw "refusing to run without --exit-after N" }

$ownedProfile = $null
if (-not $childArgs.Contains('--profile-dir')) {
    $ownedProfile = Join-Path $repo (".test-profiles\{0:yyyyMMdd-HHmmss}-{1}" -f (Get-Date), [Guid]::NewGuid().ToString('N').Substring(0, 6))
    New-Item -ItemType Directory -Path $ownedProfile -Force | Out-Null
    $childArgs.Add('--profile-dir')
    $childArgs.Add($ownedProfile)
}

function Write-Step([string] $text) { Write-Host ("[with-lock {0:HH:mm:ss}] {1}" -f (Get-Date), $text) }

$marker = "$Owner pid=$PID $(Get-Date -Format o)"
$acquired = $false
$exitCode = 1
$proc = $null
try {
    $deadline = (Get-Date).AddSeconds($LockWaitSec)
    while (-not $acquired) {
        try {
            $fs = [System.IO.File]::Open($lock, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::Read)
            try {
                $bytes = [System.Text.Encoding]::UTF8.GetBytes($marker)
                $fs.Write($bytes, 0, $bytes.Length)
            }
            finally { $fs.Dispose() }
            $acquired = $true
        }
        catch [System.IO.IOException] {
            $item = Get-Item -LiteralPath $lock -ErrorAction SilentlyContinue
            $holder = Get-Content -LiteralPath $lock -Raw -ErrorAction SilentlyContinue
            if ($item -and ((Get-Date) - $item.LastWriteTime) -gt $staleAfter) {
                $seenWrite = $item.LastWriteTimeUtc
                $grave = "$lock.stale-$([Guid]::NewGuid().ToString('N'))"
                $took = $false
                try { [System.IO.File]::Move($lock, $grave); $took = $true } catch { } # another waiter got there first
                if ($took) {
                    $moved = Get-Item -LiteralPath $grave
                    if ($moved.LastWriteTimeUtc -eq $seenWrite -and ((Get-Content -LiteralPath $grave -Raw) -eq $holder)) {
                        Write-Step "stale lock (older than $($staleAfter.TotalMinutes) min, held by: $holder) - taken over"
                        Remove-Item -LiteralPath $grave -Force -ErrorAction SilentlyContinue
                    }
                    else {
                        # Between our look and our rename someone replaced the stale lock with a live one: put it back.
                        try { [System.IO.File]::Move($grave, $lock) } catch { Write-Step "WARNING: could not restore a live lock moved by mistake: $_" }
                        Start-Sleep -Seconds (Get-Random -Minimum 5 -Maximum 11)
                    }
                }
            }
            elseif ((Get-Date) -gt $deadline) {
                throw "desktop lock still held after $LockWaitSec s by: $holder"
            }
            else {
                Write-Step "lock held by: $holder - waiting"
                Start-Sleep -Seconds (Get-Random -Minimum 5 -Maximum 11)
            }
        }
    }
    Write-Step "lock acquired"

    $psi = [System.Diagnostics.ProcessStartInfo]::new($exePath)
    $psi.UseShellExecute = $false
    foreach ($a in $childArgs) { $psi.ArgumentList.Add($a) }
    $proc = [System.Diagnostics.Process]::Start($psi)
    Write-Step "started PID $($proc.Id): $([System.IO.Path]::GetFileName($exePath)) $($childArgs -join ' ')"

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $finished = $false
    while (-not $finished -and $sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        $slice = [Math]::Min(30000, [int](($TimeoutSec - $sw.Elapsed.TotalSeconds) * 1000) + 1)
        $finished = $proc.WaitForExit($slice)
        if (-not $finished) { (Get-Item -LiteralPath $lock).LastWriteTime = Get-Date } # heartbeat: not stale
    }
    if ($finished) {
        $proc.WaitForExit() # flush async state
        $exitCode = $proc.ExitCode
        Write-Step "PID $($proc.Id) exited with $exitCode after $([int]$sw.Elapsed.TotalSeconds) s"
    }
    else {
        Write-Step "PID $($proc.Id) still running after $TimeoutSec s - killing that PID and its descendants"
        $proc.Kill($true)
        [void]$proc.WaitForExit(10000)
        $exitCode = 124
    }
}
finally {
    if ($proc -and -not $proc.HasExited) {
        try { $proc.Kill($true); [void]$proc.WaitForExit(10000) } catch { }
    }
    if ($acquired -and (Test-Path -LiteralPath $lock) -and ((Get-Content -LiteralPath $lock -Raw) -eq $marker)) {
        Remove-Item -LiteralPath $lock -Force
        Write-Step "lock released"
    }
    if ($ownedProfile -and -not $KeepProfile) {
        for ($i = 0; $i -lt 10 -and (Test-Path -LiteralPath $ownedProfile); $i++) {
            try { Remove-Item -LiteralPath $ownedProfile -Recurse -Force } catch { Start-Sleep -Milliseconds 500 }
        }
        if (Test-Path -LiteralPath $ownedProfile) { Write-Step "WARNING: could not delete isolated profile $ownedProfile" }
        else { Write-Step "isolated profile deleted" }
    }
    elseif ($ownedProfile) {
        Write-Step "isolated profile kept: $ownedProfile"
    }
}
exit $exitCode
