# Shotgun

A minimal, fast screenshot tool for Windows 11, built to replace ShareX for one workflow: press a hotkey, select a
region (or snap to a window), annotate, and get the image on the clipboard and into a folder. C# / .NET 10 +
Avalonia 12 (Win32 backend, Skia), Win32 through CsWin32. The spec is [`docs/V1.md`](docs/V1.md).

**Status: v1 phase 1 (foundation).** Working end to end: tray app, Ctrl+PrtScn, frozen multi-monitor capture,
overlay with window snap, magnifier and keyboard precision, a minimal editor (Copy / Save / Done / Close), clipboard
(PNG + CF_DIBV5) and folder output, settings persistence, logging, and the permanent test harness. Annotation tools
(phase 2), spool-and-move output, the full Settings UI and toasts (phase 3), and HDR / DXGI capture come later.

## Build

Needs Windows 10/11 x64, the .NET 10 SDK (`global.json` pins 10.0.401, later feature bands roll forward) and
PowerShell 7. One command restores, builds Release (warnings are errors), runs every unit test and publishes both
flavours:

```powershell
pwsh -NoProfile -File tools\build.ps1
```

| Output | What |
| --- | --- |
| `publish\self-contained\Shotgun.exe` | Single file, trimmed + ReadyToRun, no runtime needed (~57 MiB). What users run. |
| `publish\framework-dependent\` | `Shotgun.exe` + dlls (~26 MiB), needs the .NET 10 desktop runtime. |

Unit tests alone: `dotnet test --solution Shotgun.slnx -c Release` (xUnit v3 on Microsoft.Testing.Platform;
`global.json` opts `dotnet test` into MTP mode). Golden images for rendering tests are synthetic; regenerate them
after an intended rendering change with `SHOTGUN_UPDATE_GOLDEN=1` and review the PNG.

## Run

Start `publish\self-contained\Shotgun.exe`. No window opens; a tray icon appears.

- **Ctrl+PrtScn**, a left click on the tray icon, or the tray's **Capture region** starts a capture. If the hotkey is
  taken by another app (for example ShareX), a notification says so and the tray tooltip reads "hotkey unavailable".
- **Overlay:** drag to select, or hover to snap to a window (the desktop snaps to the monitor) and click. Arrow keys
  move the cursor 1 px (Shift: 10 px); Enter takes the hovered snap rectangle; Esc or right-click cancels.
- **Editor:** the selection 1:1 in physical pixels (fitted when larger than 80 % of the monitor). Enter / Done copies
  and saves, then closes; Ctrl+C copies; Ctrl+S saves; Esc closes.
- Tray menu: **Capture region**, **Open save folder**, **Settings** (read-only in phase 1), **Quit**. Launching
  Shotgun again opens Settings in the running instance.

Files: settings in `%APPDATA%\Shotgun\settings.json` (hand-editable; a corrupt file is renamed to
`settings.json.bad-<timestamp>` and defaults are used), logs in `%LOCALAPPDATA%\Shotgun\logs` (daily, kept 7 days,
never window titles), images in `Pictures\Shotgun` as `yyyy-MM-dd_HH-mm-ss.png` (collisions get `-1`, `-2`, never
overwritten).

## Command-line flags

| Flag | Purpose |
| --- | --- |
| `--profile-dir DIR` | Isolated profile: settings, logs, spool and saved images all under `DIR`. **Required** for every automated mode (the app refuses to start without it). Also scopes the single-instance mutex, so a test never signals a real running Shotgun. |
| `--exit-after N` | Hard exit after N seconds (automated modes default to 120). |
| `--capture` | Start a capture after the startup warm-up, as if the hotkey was pressed. |
| `--selftest` | Unattended phase-1 flow, exit 0 on success (see Testing). |
| `--selftest-dpi` | The seven mixed-DPI checks from `bakeoff/SPIKE.md`. Exit 0 = all pass on a mixed-DPI layout; 3 = all pass but no monitor is above 100 % (not verified); 1 = a check failed. `--shots-dir DIR` also saves `dpi_*.png` evidence (real desktop content: keep it local; `screenshots/` is gitignored). |
| `--measure FILE` | Runs `--selftest` in N fresh processes (`--runs N`, default 5) plus one idle process (`--idle-seconds S`, default 60), each with its own isolated profile under `--profile-dir`, and writes statistics to `FILE`. |
| `--force-theme light\|dark` | In-app theme override; no system setting is touched. |
| `--open-settings` | Open Settings at startup; `--on-monitor DISPLAYn\|index` picks the monitor. |
| `--capture-backend gdi\|auto` | Capture backend (only GDI exists in phase 1; `dxgi` arrives with HDR). |
| `--debug-log-titles` | Allow window titles in the log (off by default). |

Internal flags used by `--measure` for its children: `--child-result FILE`, `--post-wait S`, `--idle-measure S`,
`--measure-note TEXT`. Unknown flags make the app exit with code 2 instead of starting.

Comparison switches (environment, for measurements only): `SHOTGUN_CAPTURE_MODE=serial|single`,
`SHOTGUN_CAPTURE_BANDS=N`.

## Testing (in-process only)

Every GUI test drives the app's own handlers through flags: no synthetic input, ever. Visible runs take the
desktop lock and always run with an isolated profile and a hard timeout through `tools/with-lock.ps1`:

```powershell
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 120 --selftest --exit-after 90
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 150 --selftest-dpi --exit-after 120
pwsh -NoProfile -File tools\gate.ps1          # --measure under the lock, compared to docs\budgets.json
```

`with-lock.ps1` takes `.desktop.lock` atomically (waits, treats locks older than 6 minutes as stale, heartbeats
during long runs), refuses to run without `--exit-after`, adds and afterwards deletes an isolated
`--profile-dir` under `.test-profiles\` unless you pass one, passes each argument verbatim, kills only the PID it
started on timeout, and releases the lock in `finally`. Put the app's flags last and do not insert a bare `--`.

`--selftest` checks, in order: checked `RegisterHotKey` (a probe chord registers, its duplicate is reported as a
conflict); capture with frame-time stats over 300 ms of simulated hovering; the frozen frame is real desktop
content; arrow-key nudges; an 800x500 selection; editor 1:1; Copy (PNG + CF_DIBV5 and nothing else); Save into the
isolated profile; saved PNG bytes == clipboard PNG bytes, encoded exactly once; decoded PNG == the frozen-frame crop
byte for byte; Esc closes; Esc and right-click cancel the overlay; Enter confirms a snapped window and Enter in the
editor delivers to clipboard and folder; a second launch exits 0 and opens Settings in this instance.

## Measured (gate, 2026-11-09, mixed DPI: DISPLAY1 at 150 %, three monitors at 100 %)

Self-contained exe, 5 fresh processes, medians; budgets from `docs/budgets.json`.

| Measure | Budget | Measured |
| --- | --- | --- |
| Hotkey to overlay on screen | 95 ms | 84.9 ms (82.7-90.8) |
| Selection confirmed to editor on screen | 50 ms | 40.6 ms |
| Cold start to tray | 350 ms | 254 ms |
| Idle, private working set / private bytes | 60 / 150 MB | 39.6 / 115.7 MB |
| After one capture, private working set | 130 MB | 109.6 MB |
| Self-contained single file | 75 MB | 57.3 MiB |
| UI thread block during output | 50 ms | N/A until phase 3 |

Capture backend (V1.md 2.4: measure, record here). GDI only in phase 1. Each monitor is captured on its own thread;
monitors above 4 MP are split into two bands; all threads BitBlt straight into one shared section (no copies).
Measured on this machine (self-contained build; first capture of a process / overlay on screen, medians of 3-4 runs):

| Mode | Capture | Overlay |
| --- | --- | --- |
| Parallel, primary in 2 bands (default, 5 threads) | 62 ms | 89 ms |
| Parallel, one thread per monitor (4 threads) | 71 ms | 99 ms |
| Parallel, every monitor in 2 bands (8 threads) | 67 ms | 92 ms |
| Serial, one monitor after another | 101 ms | 139 ms |
| One BitBlt of the whole virtual screen (the spike's method) | 87-99 ms | 125-139 ms |

Run-to-run noise on a live desktop is about ±5 ms. The full investigation, including what did not help, is in
[`docs/FRICTION.md`](docs/FRICTION.md).

## Layout

```
Shotgun.slnx, Directory.Build.props, Directory.Packages.props, global.json, .editorconfig
src/Shotgun.Core/              net10.0, no Windows/Avalonia: seams (ICaptureSource, IEditorTool, IOutputDestination),
                               CapturePipeline + OutputStage + EditorSession, settings + JSON source-gen + store,
                               geometry (physical px), PixelBuffer, IFileSystem / IClock, logging facade
src/Shotgun.Rendering/         SkiaSharp only: SkiaImageRenderer (screen and export), PngEncoder / PngDecoder
src/Shotgun.Platform.Windows/  CsWin32: monitors/DPI, GDI capture, window snap, hotkey window, clipboard, DWM,
                               single instance, rolling file log, cursor, memory counters, Explorer launcher
src/Shotgun.App/               Shotgun.exe: AppHost (composition root), tray, overlay, editor, Settings placeholder,
                               notification, destinations, harness (--selftest, --selftest-dpi, --measure)
tests/Shotgun.Core.Tests/      pipeline order and encode-once, settings round-trip and corruption, geometry, IO
tests/Shotgun.Rendering.Tests/ golden image on a synthetic test card, PNG round trip, flattening on white
tools/                         build.ps1, with-lock.ps1, gate.ps1
docs/                          V1.md (spec), budgets.json, FRICTION.md
```

Dependency direction: Core has no dependencies; Rendering and Platform.Windows depend on Core only; App composes
all three. The pipeline is fixed (capture, optional editor, encode once, destinations with the clipboard before the
folder); features plug into one of the three seams in `AppHost.Compose`. `bakeoff/` is the read-only stack bake-off
the design came from; the root build files skip it.
