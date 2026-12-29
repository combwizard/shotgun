#Requires -Version 7.0
<#
.SYNOPSIS
  Performance gate: runs --measure on the self-contained publish under the desktop lock, with an isolated profile and
  the GDI capture backend pinned, and compares the results to docs\budgets.json. Prints a PASS/FAIL table; exit code 0
  only if every budget passes, every child run succeeded and the measurement used the pinned backend.

.DESCRIPTION
  Budget keys map to measurement keys by name:
    <metric>_median_max   -> measurement[<metric>].median <= limit
    <metric>_max          -> measurement[<metric>] (a number, or .max of a stats object) <= limit
    self_contained_single_file_mb_max -> size of the measured exe in MiB (exe_bytes, else the file's size)
  A budget with no measurement FAILS (a renamed measurement must not pass as N/A), unless its key is listed in the
  budget file's "optional" array, which makes it N/A.

  Every budgeted run uses --capture-backend gdi: with an HDR output, `auto` captures it through DXGI, whose wait for a
  frame on a desktop where nothing moves (docs/ARCHITECTURE.md, Known gaps) makes the hotkey path depend on the desktop. When an HDR
  output exists, --measure also records a few `auto` runs under "auto_pass"; the gate prints them as report only and
  never fails on them.

  The child exit codes recorded in the measurement (selftest_exit_codes, settings_exit_code, idle_exit_code) must be 0,
  also when an existing file is re-checked with -MeasurementFile.

.EXAMPLE
  pwsh -NoProfile -File tools\gate.ps1
  pwsh -NoProfile -File tools\gate.ps1 -Build -Runs 5
  pwsh -NoProfile -File tools\gate.ps1 -MeasurementFile artifacts\gate\measure-20261109-213000.json   # re-check only
#>
[CmdletBinding()]
param(
    [switch] $Build,
    [int] $Runs = 5,
    [int] $IdleSeconds = 60,
    [string] $Exe,
    [string] $Budgets,
    [string] $MeasurementFile,
    [string] $Note
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $Exe) { $Exe = Join-Path $repo 'publish\self-contained\Shotgun.exe' }
if (-not $Budgets) { $Budgets = Join-Path $repo 'docs\budgets.json' }
$pinnedBackend = 'gdi'

if ($Build) {
    & (Join-Path $PSScriptRoot 'build.ps1')
    if ($LASTEXITCODE) { throw "build failed" }
}

$measureExit = 0
if (-not $MeasurementFile) {
    if (-not (Test-Path -LiteralPath $Exe)) { throw "$Exe not found: run tools\build.ps1 first (or pass -Build)" }
    $MeasurementFile = Join-Path $repo ("artifacts\gate\measure-{0:yyyyMMdd-HHmmss}.json" -f (Get-Date))
    New-Item -ItemType Directory -Force -Path (Split-Path $MeasurementFile) | Out-Null
    # Each selftest child has --exit-after 60 and the harness kills a child at 75 s; leave room for all of them, for the
    # --measure-settings child (--exit-after 90, killed at 105 s) and for up to three report-only auto runs.
    $exitAfter = $Runs * 80 + $IdleSeconds + 150 + 3 * 80
    $measureArgs = @('--measure', $MeasurementFile, '--runs', "$Runs", '--idle-seconds', "$IdleSeconds", '--capture-backend', $pinnedBackend, '--exit-after', "$exitAfter")
    if ($Note) { $measureArgs += @('--measure-note', $Note) }
    & (Join-Path $PSScriptRoot 'with-lock.ps1') -Exe $Exe -TimeoutSec ($exitAfter + 30) @measureArgs
    $measureExit = $LASTEXITCODE
    if (-not (Test-Path -LiteralPath $MeasurementFile)) { throw "--measure wrote no results (exit $measureExit)" }
}

$m = Get-Content -LiteralPath $MeasurementFile -Raw | ConvertFrom-Json -AsHashtable
$b = Get-Content -LiteralPath $Budgets -Raw | ConvertFrom-Json -AsHashtable
$optional = @($b['optional'] ?? @())
$metaKeys = @('description', 'optional')

function Get-Measured([string] $key) {
    if ($key -eq 'self_contained_single_file_mb_max') {
        if ($m.ContainsKey('exe_bytes') -and $null -ne $m['exe_bytes']) { return [Math]::Round([double]$m['exe_bytes'] / 1MB, 2) }
        if (Test-Path -LiteralPath $Exe) { return [Math]::Round((Get-Item -LiteralPath $Exe).Length / 1MB, 2) }
        return $null
    }
    if ($key.EndsWith('_median_max')) {
        $metric = $key.Substring(0, $key.Length - '_median_max'.Length)
        if ($m.ContainsKey($metric) -and $m[$metric] -is [System.Collections.IDictionary]) { return [double]$m[$metric]['median'] }
        return $null
    }
    if ($key.EndsWith('_max')) {
        $metric = $key.Substring(0, $key.Length - '_max'.Length)
        if (-not $m.ContainsKey($metric) -or $null -eq $m[$metric]) { return $null }
        $v = $m[$metric]
        if ($v -is [System.Collections.IDictionary]) { return [double]$v['max'] }
        return [double]$v
    }
    return $null
}

foreach ($o in $optional) { if (-not $b.ContainsKey($o)) { throw "budgets: '$o' is listed as optional but is not a budget" } }

$rows = foreach ($key in $b.Keys | Where-Object { $_ -notin $metaKeys } | Sort-Object) {
    $limit = [double]$b[$key]
    $measured = Get-Measured $key
    $result = if ($null -eq $measured) { if ($key -in $optional) { 'N/A' } else { 'MISSING' } } elseif ($measured -le $limit) { 'PASS' } else { 'FAIL' }
    [pscustomobject]@{ Budget = $key; Limit = "$limit"; Measured = $(if ($null -eq $measured) { '-' } else { '{0:N2}' -f $measured }); Result = $result }
}

# The runs themselves: every selftest child ok, every recorded child exit code 0, the pinned backend.
$runsOk = [int]($m['successful_runs'] ?? 0)
$runsWanted = [int]($m['runs'] ?? $Runs)
$rows = @($rows) + [pscustomobject]@{ Budget = 'selftest runs succeeded'; Limit = "$runsWanted"; Measured = "$runsOk"; Result = $(if ($runsOk -eq $runsWanted) { 'PASS' } else { 'FAIL' }) }
$selftestCodes = @($m['selftest_exit_codes'] ?? @())
$badSelftest = @($selftestCodes | Where-Object { $_ -ne 0 })
$rows += [pscustomobject]@{ Budget = 'selftest exit codes'; Limit = 'all 0'; Measured = $(if ($selftestCodes.Count) { $selftestCodes -join ',' } else { '-' }); Result = $(if ($selftestCodes.Count -eq $runsWanted -and $badSelftest.Count -eq 0) { 'PASS' } else { 'FAIL' }) }
foreach ($codeKey in 'settings_exit_code', 'idle_exit_code') {
    $code = $m[$codeKey]
    $rows += [pscustomobject]@{ Budget = $codeKey; Limit = '0'; Measured = $(if ($null -eq $code) { '-' } else { "$code" }); Result = $(if ($null -ne $code -and [int]$code -eq 0) { 'PASS' } else { 'FAIL' }) }
}
$backend = $m['capture_backend']
$rows += [pscustomobject]@{ Budget = 'capture backend pinned'; Limit = $pinnedBackend; Measured = $(if ($backend) { $backend } else { '-' }); Result = $(if ($backend -eq $pinnedBackend) { 'PASS' } else { 'FAIL' }) }

Write-Host ''
Write-Host "Gate: $MeasurementFile" -ForegroundColor Cyan
if (Test-Path -LiteralPath $Exe) { Write-Host "Exe:  $Exe ($('{0:N0}' -f (Get-Item -LiteralPath $Exe).Length) bytes)" }
$rows | Format-Table -AutoSize @{ L = 'Budget'; E = { $_.Budget } }, @{ L = 'Limit'; E = { $_.Limit }; A = 'Right' },
    @{ L = 'Measured'; E = { $_.Measured }; A = 'Right' }, @{ L = 'Result'; E = { $_.Result } } | Out-Host

# Report only: the `auto` backend with an HDR output (never a budget, never a failure).
$auto = $m['auto_pass']
if ($auto -is [System.Collections.IDictionary]) {
    Write-Host "Report only, not a budget: --capture-backend auto with $($auto['hdr_outputs']) HDR output(s), $($auto['successful_runs'])/$($auto['runs']) runs ok" -ForegroundColor Cyan
    $report = foreach ($k in 'hotkey_to_overlay_ms', 'capture_ms', 'post_capture_private_bytes_mb', 'post_capture_private_working_set_mb') {
        $s = $auto[$k]
        if ($s -is [System.Collections.IDictionary]) { [pscustomobject]@{ Measure = $k; Median = '{0:N2}' -f [double]$s['median']; Max = '{0:N2}' -f [double]$s['max'] } }
    }
    $report += [pscustomobject]@{ Measure = 'captures that fell back to GDI'; Median = "$($auto['captures_fell_back']) of $($auto['captures'])"; Max = '' }
    $report | Format-Table -AutoSize | Out-Host
    $reasons = @($auto['fallback_reasons'] ?? @())
    if ($reasons.Count) { Write-Host "  fallback: $($reasons -join '; ')" -ForegroundColor DarkGray }
}
elseif ($backend -eq $pinnedBackend) {
    Write-Host "No auto pass recorded (no HDR output when measured): auto is GDI on an all-SDR desktop." -ForegroundColor DarkGray
}

$fails = @($rows | Where-Object { $_.Result -in 'FAIL', 'MISSING' })
$na = @($rows | Where-Object Result -eq 'N/A')
$missing = @($rows | Where-Object Result -eq 'MISSING')
if ($na.Count) { Write-Host "N/A (optional, not measured): $($na.Budget -join ', ')" -ForegroundColor Yellow }
if ($missing.Count) { Write-Host "MISSING (a budget without a measurement; renamed? list it under ""optional"" if that is intended): $($missing.Budget -join ', ')" -ForegroundColor Red }
if ($measureExit -ne 0) { Write-Host "note: --measure exited with $measureExit" -ForegroundColor Yellow }
if ($fails.Count -gt 0 -or $measureExit -ne 0) {
    Write-Host "GATE FAILED: $($fails.Count) check(s) failed" -ForegroundColor Red
    exit 1
}
Write-Host "GATE PASSED" -ForegroundColor Green
exit 0
