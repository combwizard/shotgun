#Requires -Version 7.0
<#
.SYNOPSIS
  Performance gate: runs --measure on the self-contained publish under the desktop lock, with an isolated profile,
  and compares the results to docs\budgets.json. Prints a PASS/FAIL table; exit code 0 only if every applicable
  budget passes and every self-test run succeeded.

.DESCRIPTION
  Budget keys map to measurement keys by name:
    <metric>_median_max   -> measurement[<metric>].median <= limit
    <metric>_max          -> measurement[<metric>] (a number, or .max of a stats object) <= limit
    self_contained_single_file_mb_max -> size of publish\self-contained\Shotgun.exe in MiB
  A budget with no measurement is N/A (none since phase 3, which made the output UI-block budget measurable) and does not fail
  the gate; the table says so.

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

if ($Build) {
    & (Join-Path $PSScriptRoot 'build.ps1')
    if ($LASTEXITCODE) { throw "build failed" }
}
if (-not (Test-Path -LiteralPath $Exe)) { throw "$Exe not found: run tools\build.ps1 first (or pass -Build)" }

$measureExit = 0
if (-not $MeasurementFile) {
    $MeasurementFile = Join-Path $repo ("artifacts\gate\measure-{0:yyyyMMdd-HHmmss}.json" -f (Get-Date))
    New-Item -ItemType Directory -Force -Path (Split-Path $MeasurementFile) | Out-Null
    # Each selftest child has --exit-after 60 and the harness kills a child at 75 s; leave room for all of them.
    # The --measure-settings child has --exit-after 90 and is killed at 105 s.
    $exitAfter = $Runs * 80 + $IdleSeconds + 150
    $measureArgs = @('--measure', $MeasurementFile, '--runs', "$Runs", '--idle-seconds', "$IdleSeconds", '--exit-after', "$exitAfter")
    if ($Note) { $measureArgs += @('--measure-note', $Note) }
    & (Join-Path $PSScriptRoot 'with-lock.ps1') -Exe $Exe -TimeoutSec ($exitAfter + 30) @measureArgs
    $measureExit = $LASTEXITCODE
    if (-not (Test-Path -LiteralPath $MeasurementFile)) { throw "--measure wrote no results (exit $measureExit)" }
}

$m = Get-Content -LiteralPath $MeasurementFile -Raw | ConvertFrom-Json -AsHashtable
$b = Get-Content -LiteralPath $Budgets -Raw | ConvertFrom-Json -AsHashtable

function Get-Measured([string] $key) {
    if ($key -eq 'self_contained_single_file_mb_max') {
        return [Math]::Round((Get-Item -LiteralPath $Exe).Length / 1MB, 2)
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

$rows = foreach ($key in $b.Keys | Where-Object { $_ -ne 'description' } | Sort-Object) {
    $limit = [double]$b[$key]
    $measured = Get-Measured $key
    $result = if ($null -eq $measured) { 'N/A' } elseif ($measured -le $limit) { 'PASS' } else { 'FAIL' }
    [pscustomobject]@{ Budget = $key; Limit = $limit; Measured = $measured; Result = $result }
}
$runsOk = [int]($m['successful_runs'] ?? 0)
$runsWanted = [int]($m['runs'] ?? $Runs)
$rows = @($rows) + [pscustomobject]@{ Budget = 'selftest runs succeeded'; Limit = $runsWanted; Measured = $runsOk; Result = $(if ($runsOk -eq $runsWanted) { 'PASS' } else { 'FAIL' }) }

Write-Host ''
Write-Host "Gate: $MeasurementFile" -ForegroundColor Cyan
Write-Host "Exe:  $Exe ($('{0:N0}' -f (Get-Item -LiteralPath $Exe).Length) bytes)"
$rows | Format-Table -AutoSize @{ L = 'Budget'; E = { $_.Budget } }, @{ L = 'Limit'; E = { $_.Limit }; A = 'Right' },
    @{ L = 'Measured'; E = { if ($null -eq $_.Measured) { '-' } else { '{0:N2}' -f $_.Measured } }; A = 'Right' }, @{ L = 'Result'; E = { $_.Result } } | Out-Host

$fails = @($rows | Where-Object Result -eq 'FAIL')
$na = @($rows | Where-Object Result -eq 'N/A')
if ($na.Count) { Write-Host "N/A (not measurable in this phase): $($na.Budget -join ', ')" -ForegroundColor Yellow }
if ($measureExit -ne 0) { Write-Host "note: --measure exited with $measureExit" -ForegroundColor Yellow }
if ($fails.Count -gt 0 -or $measureExit -ne 0) {
    Write-Host "GATE FAILED: $($fails.Count) budget(s) over limit" -ForegroundColor Red
    exit 1
}
Write-Host "GATE PASSED" -ForegroundColor Green
exit 0
