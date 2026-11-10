#Requires -Version 7.0
<#
.SYNOPSIS
  Regression test for with-lock.ps1's stale-lock takeover: several waiters see the same stale lock at once and only
  one may hold the lock at a time.

.DESCRIPTION
  Uses a lock file in a temp folder (-LockPath), never the shared desktop lock, and a child that only sleeps (pwsh
  run from a batch file): nothing is shown on the desktop. Four with-lock instances start together against a lock
  that is 10 minutes old; each child records its start and end. Passes when every instance exited 0 and no two
  children ran at the same time. Exit code 0 = pass, 1 = fail.

.EXAMPLE
  pwsh -NoProfile -File tools\test-with-lock.ps1
#>
$ErrorActionPreference = 'Stop'
$withLock = Join-Path $PSScriptRoot 'with-lock.ps1'
$dir = Join-Path ([System.IO.Path]::GetTempPath()) ("shotgun-lock-test-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $dir | Out-Null
try {
    $lock = Join-Path $dir 'test.lock'
    Set-Content -LiteralPath $lock -Value 'crashed-holder pid=0' -NoNewline
    (Get-Item -LiteralPath $lock).LastWriteTime = (Get-Date).AddMinutes(-10)
    $log = Join-Path $dir 'runs.txt'
    $sleeper = Join-Path $dir 'sleeper.ps1'
    # The child: logs start / end with a high-resolution timestamp, sleeps 2 s. Extra arguments are ignored.
    Set-Content -LiteralPath $sleeper -Value @"
Add-Content -LiteralPath '$log' -Value ("start {0} {1}" -f `$PID, [DateTime]::UtcNow.Ticks)
Start-Sleep -Seconds 2
Add-Content -LiteralPath '$log' -Value ("end {0} {1}" -f `$PID, [DateTime]::UtcNow.Ticks)
"@
    $pwsh = (Get-Process -Id $PID).Path
    # with-lock binds dash-prefixed tokens to its own parameters, so the child is a batch file that runs pwsh itself.
    $child = Join-Path $dir 'sleeper.cmd'
    Set-Content -LiteralPath $child -Value "@`"$pwsh`" -NoProfile -File `"$sleeper`""
    $jobs = 1..4 | ForEach-Object {
        $profile = Join-Path $dir "profile$_"
        Start-Job -ScriptBlock {
            param($withLock, $lock, $pwsh, $child, $profile)
            & $pwsh -NoProfile -File $withLock -Exe $child -TimeoutSec 60 -LockWaitSec 120 -LockPath $lock -Owner "lock-test" `
                --exit-after 30 --profile-dir $profile *>&1 | Out-Null
            $LASTEXITCODE
        } -ArgumentList $withLock, $lock, $pwsh, $child, $profile
    }
    $codes = $jobs | Wait-Job -Timeout 300 | Receive-Job
    $jobs | Remove-Job -Force
    $events = Get-Content -LiteralPath $log | ForEach-Object { $p = $_ -split ' '; [pscustomobject]@{ Kind = $p[0]; Pid = $p[1]; Ticks = [long]$p[2] } } | Sort-Object Ticks
    $running = 0; $maxRunning = 0
    foreach ($e in $events) { if ($e.Kind -eq 'start') { $running++ } else { $running-- }; $maxRunning = [Math]::Max($maxRunning, $running) }
    $starts = @($events | Where-Object Kind -eq 'start').Count
    Write-Host "exit codes: $($codes -join ', '); children run: $starts; most at once: $maxRunning; stale leftovers: $(@(Get-ChildItem $dir -Filter 'test.lock.stale-*').Count)"
    if ($starts -eq 4 -and $maxRunning -eq 1 -and @($codes | Where-Object { $_ -ne 0 }).Count -eq 0 -and -not (Test-Path -LiteralPath $lock)) {
        Write-Host 'PASS: one holder at a time after a stale lock' -ForegroundColor Green
        exit 0
    }
    Write-Host 'FAIL' -ForegroundColor Red
    exit 1
}
finally {
    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
}
