#Requires -Version 7.0
<#
.SYNOPSIS
  One-command build: restore, Release build (warnings are errors), all unit tests, both publishes.

.DESCRIPTION
  Fails on the first failing step and on any compiler, analyzer, NuGet or MSBuild warning in the output (they are
  already errors through Directory.Build.props; the scan is a second line of defence). Needs only the .NET 10 SDK.
  Builds, tests and publishes never need the desktop lock.

  Output:
    publish\framework-dependent\Shotgun.exe   (+ managed dlls and native Skia/HarfBuzz/ANGLE; needs the .NET 10 runtime)
    publish\self-contained\Shotgun.exe        (single file: trimmed + ReadyToRun; what users run)
    Both folders also get LICENSE and THIRD-PARTY-NOTICES.txt (src\Shotgun.App\Notices.targets).

.EXAMPLE
  pwsh -NoProfile -File tools\build.ps1
#>
[CmdletBinding()]
param(
    [switch] $SkipTests,
    [switch] $SkipPublish
)

$ErrorActionPreference = 'Stop'
$env:AVALONIA_TELEMETRY_OPTOUT = '1'   # belt and braces: Avalonia.BuildServices is excluded in the csproj
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
# One stamp for everything this run builds; the app shows it as "Build ..." (Shotgun.App.csproj reads the variable).
$env:ShotgunBuildStamp = (Get-Date).ToString('yyyy-MM-dd HH:mm', [cultureinfo]::InvariantCulture)
$repo = Split-Path $PSScriptRoot -Parent
$sln = Join-Path $repo 'Shotgun.slnx'
$app = Join-Path $repo 'src\Shotgun.App\Shotgun.App.csproj'
$fd = Join-Path $repo 'publish\framework-dependent'
$sc = Join-Path $repo 'publish\self-contained'
$total = [System.Diagnostics.Stopwatch]::StartNew()
$warnings = [System.Collections.Generic.List[string]]::new()

function Invoke-Step([string] $name, [string[]] $dotnetArgs) {
    Write-Host "==> $name" -ForegroundColor Cyan
    Write-Host "    dotnet $($dotnetArgs -join ' ')" -ForegroundColor DarkGray
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    & dotnet @dotnetArgs 2>&1 | ForEach-Object {
        $line = "$_"
        if ($line -match ':\s+warning\s+[A-Z]+[A-Z0-9]*\d+') { $script:warnings.Add($line) }
        Write-Host $line
    }
    $code = $LASTEXITCODE
    Write-Host ("    {0} in {1:F1} s (exit {2})" -f $name, $sw.Elapsed.TotalSeconds, $code) -ForegroundColor DarkGray
    if ($code -ne 0) { throw "$name failed (exit $code)" }
}

Invoke-Step 'restore' @('restore', $sln)
Invoke-Step 'build (Release)' @('build', $sln, '-c', 'Release', '--no-restore')
if (-not $SkipTests) {
    Invoke-Step 'unit tests' @('test', '--solution', $sln, '-c', 'Release', '--no-build')
}
if (-not $SkipPublish) {
    Remove-Item -Recurse -Force $fd, $sc -ErrorAction SilentlyContinue
    Invoke-Step 'publish framework-dependent' @('publish', $app, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false', '-o', $fd)
    Invoke-Step 'publish self-contained single file' @('publish', $app, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:PublishSingleFile=true', '-o', $sc)
}

$unique = $warnings | Sort-Object -Unique
if ($unique.Count -gt 0) {
    Write-Host "Warnings found ($($unique.Count)):" -ForegroundColor Red
    $unique | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    throw "build produced warnings"
}

Write-Host ''
Write-Host "BUILD OK in $([int]$total.Elapsed.TotalSeconds) s: 0 warnings$(if (-not $SkipTests) { ', all tests passed' })" -ForegroundColor Green
Write-Host "Build $env:ShotgunBuildStamp (shown in the tray tooltip and under Settings > General > About)"
if (-not $SkipPublish) {
    $fdBytes = (Get-ChildItem $fd -Recurse -File | Measure-Object Length -Sum).Sum
    $scExe = Get-Item (Join-Path $sc 'Shotgun.exe')
    '{0,-36} {1,14:N0} bytes ({2:F1} MiB)' -f 'framework-dependent (folder)', $fdBytes, ($fdBytes / 1MB)
    '{0,-36} {1,14:N0} bytes ({2:F1} MiB)' -f 'self-contained single file', $scExe.Length, ($scExe.Length / 1MB)
    $extra = Get-ChildItem $sc -File | Where-Object Name -notin 'Shotgun.exe', 'LICENSE', 'THIRD-PARTY-NOTICES.txt'
    if ($extra) { Write-Host "note: self-contained folder also has: $($extra.Name -join ', ')" -ForegroundColor Yellow }
}
