#Requires -Version 7.0
<#
.SYNOPSIS
  Writes the documentation pictures (docs/user/images/*.png) with --docs-shots, under the desktop lock.

.DESCRIPTION
  Runs the published app once through tools\with-lock.ps1 (the shared desktop lock, a process timeout, --exit-after)
  with an isolated profile of its own, which it deletes afterwards. The app renders every picture itself from its own
  views over a generated desktop (docs/TESTING.md): nothing of the real desktop, profile or monitor layout is in them.
  The pictures are written to a temporary folder first and copied to -OutDir only when the run succeeded, so a failed
  run never leaves a half-updated set.

.PARAMETER Exe
  The Shotgun.exe to run (default: publish\self-contained\Shotgun.exe; run tools\build.ps1 first).

.PARAMETER OutDir
  Where the pictures go (default: docs\user\images).

.PARAMETER WithLock
  The with-lock.ps1 to run through (default: this repository's). A git worktree passes the main checkout's, so the
  lock is the one every session on this desktop shares.

.EXAMPLE
  pwsh -NoProfile -File tools\docs-shots.ps1
#>
[CmdletBinding()]
param(
    [string] $Exe = "",
    [string] $OutDir = "",
    [string] $WithLock = "",
    [int] $TimeoutSec = 150
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (-not $Exe) { $Exe = Join-Path $repo 'publish\self-contained\Shotgun.exe' }
if (-not $OutDir) { $OutDir = Join-Path $repo 'docs\user\images' }
if (-not $WithLock) { $WithLock = Join-Path $PSScriptRoot 'with-lock.ps1' }
if (-not (Test-Path -LiteralPath $Exe)) { throw "no ${Exe}: run tools\build.ps1 first" }

$tag = "docs-shots-{0:yyyyMMdd-HHmmss}-{1}" -f (Get-Date), [Guid]::NewGuid().ToString('N').Substring(0, 6)
$profileDir = Join-Path $repo ".test-profiles\$tag"
$stage = Join-Path ([System.IO.Path]::GetTempPath()) $tag
New-Item -ItemType Directory -Path $profileDir -Force | Out-Null
try {
    & pwsh -NoProfile -File $WithLock -Exe $Exe -TimeoutSec $TimeoutSec -Owner 'docs-shots' --profile-dir $profileDir --docs-shots $stage --exit-after ($TimeoutSec - 30)
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        $result = Join-Path $profileDir 'docs-shots-result.json'
        if (Test-Path -LiteralPath $result) { Get-Content -LiteralPath $result | Write-Host }
        throw "--docs-shots exited with $code"
    }
    New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
    $files = Get-ChildItem -LiteralPath $stage -Filter '*.png'
    foreach ($f in $files) { Copy-Item -LiteralPath $f.FullName -Destination $OutDir -Force }
    Write-Host ("{0} pictures written to {1}" -f $files.Count, (Resolve-Path -LiteralPath $OutDir))
}
finally {
    foreach ($d in @($stage, $profileDir)) {
        for ($i = 0; $i -lt 10 -and (Test-Path -LiteralPath $d); $i++) {
            try { Remove-Item -LiteralPath $d -Recurse -Force } catch { Start-Sleep -Milliseconds 500 }
        }
    }
}
