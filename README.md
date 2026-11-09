# Shotgun

A minimal, fast screenshot tool for Windows 11, built to replace ShareX for one workflow: press a hotkey, select a
region (or snap to a window), annotate, and get the image on the clipboard and into a folder. C# / .NET 10 +
Avalonia 12 (Win32 backend, Skia), Win32 through CsWin32. The spec is [`docs/V1.md`](docs/V1.md).

**Status: v1 phase 2 (editor).** Working end to end: tray app, Ctrl+PrtScn, frozen multi-monitor capture, overlay
with window snap, magnifier and keyboard precision, the annotation editor (eleven tools, palette, stroke sizes,
unlimited undo, zoom, crop) with a single rendering path for screen and export, clipboard (PNG + CF_DIBV5) and folder
output, settings persistence, logging, and the permanent test harness. Spool-and-move output, the full Settings UI and
toasts (phase 3), and HDR / DXGI capture come later.

## Build

Needs Windows 10/11 x64, the .NET 10 SDK (`global.json` pins 10.0.401, later feature bands roll forward) and
PowerShell 7. One command restores, builds Release (warnings are errors), runs every unit test and publishes both
flavours:

```powershell
pwsh -NoProfile -File tools\build.ps1
```

| Output | What |
| --- | --- |
| `publish\self-contained\Shotgun.exe` | Single file, trimmed + ReadyToRun, no runtime needed (~58.5 MiB). What users run. |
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
- **Editor:** the selection 1:1 in physical pixels (fitted when larger than 80 % of the monitor), with a floating
  acrylic toolbar below it (drag its grip to move the editor). Enter / Done copies and saves, then closes; Ctrl+C
  copies and Ctrl+S saves, both staying open; Esc closes, but with annotations or a crop it first asks once, inline
  (a second Esc discards, any other key keeps editing).

  | Tool | Key | Use |
  | --- | --- | --- |
  | Select | V | Click to select (topmost wins), drag to move (Shift: one axis), handles to resize, Delete to remove, arrows nudge 1 px (Shift: 10). Double-click text to edit it. |
  | Rectangle, Ellipse | R, E | Drag; Shift = square / circle. |
  | Line, Arrow | L, A | Drag; Shift = 45-degree steps. |
  | Pen | P | Freehand, smoothed. |
  | Highlighter | H | Drag a marker rectangle; multiplied, so dark text under it stays dark. |
  | Text | T | Click, type (Unicode, IME, emoji); Enter commits, Shift+Enter new line, Esc commits. |
  | Step counter | N | Click to place 1, 2, 3...; deleting one renumbers the rest. |
  | Pixelate | X | Drag; destructive in the saved image (block means of the original pixels; stroke size = block size, at least 10 px). |
  | Crop | C | Drag the final image bounds, drag inside to move, handles to resize, double-click inside to reset. Applied on export. |

  Palette: eight swatches (the first is the system accent) and three stroke sizes (also keys 1, 2, 3); a pick
  restyles the selected annotation (or the text being typed) and is remembered in settings.json. Newly drawn shapes
  are selected, so a colour picked right after drawing restyles them. Ctrl+Z undoes, Ctrl+Y and Ctrl+Shift+Z redo,
  without limit (while typing, Ctrl+Z discards the typing). Ctrl+0 fits, Ctrl+1 shows 100 %, Ctrl+wheel zooms around
  the cursor, the wheel / Shift+wheel / middle-drag pan, and the toolbar's percentage toggles fit and 100 %.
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
| `--selftest` | Unattended end-to-end flow including one of every annotation tool, exit 0 on success (see Testing). |
| `--selftest-dpi` | The seven mixed-DPI checks from `bakeoff/SPIKE.md`. Exit 0 = all pass on a mixed-DPI layout; 3 = all pass but no monitor is above 100 % (not verified); 1 = a check failed. `--shots-dir DIR` also saves `dpi_*.png` evidence (real desktop content: keep it local; `screenshots/` is gitignored). |
| `--selftest-wysiwyg` | Editor on screen vs exported PNG, every annotation type, on the 100 % primary and the high-DPI monitor (see Testing). Exit codes as for `--selftest-dpi`. `--shots-dir DIR` saves the screen grabs and exports, plus `ui_*.png` views of the toolbar and chrome (acrylic shows a blur of the desktop: keep those local). |
| `--synthetic-frame` | Capture a deterministic test pattern instead of the desktop (`TestPattern` in Core). Everything downstream runs unchanged; runs are reproducible and their evidence images are safe to commit. |
| `--bench-editor FILE` | Opens the editor on synthetic 800x500 and 3840x2160 captures and times preview / commit / undo updates and a full render; writes JSON. Visible: run it under the lock. |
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

Every GUI test drives the app's own handlers through flags: no synthetic input, ever. Pointer samples go to the
editor view's `HandlePointer` in DIPs (the same entry point real pointer events use, so zoom and DPI conversion are
exercised), keys to the window's `HandleKey`, typed text to `HandleTextInput`, IME composition to the controller.
Visible runs take the desktop lock and always run with an isolated profile and a hard timeout through
`tools/with-lock.ps1`:

```powershell
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 120 --selftest --exit-after 90
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 150 --selftest-dpi --exit-after 120
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 150 --selftest-wysiwyg --synthetic-frame --exit-after 120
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
byte for byte. Then one of every annotation tool through the editor's handlers (Shift constraints checked, text
with Shift+Enter, accents, CJK and emoji), select + Delete with step renumbering, Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z,
move, resize by handle, restyle, double-click text edit, an IME composition, crop, the zoom keys; the canvas equals a
from-scratch render; Copy + Save of the annotated image (one encode, same bytes, decoded == the canvas crop the
editor shows); the picked colour and stroke are in settings.json; Esc asks inline, the second Esc closes. Then Esc
and right-click cancel the overlay; Enter confirms a snapped window and Enter in the editor delivers to clipboard
and folder; a second launch exits 0 and opens Settings in this instance.

`--selftest-wysiwyg` opens the editor 1:1 on a 720x420 selection on the 100 % primary and on the 150 % monitor,
draws one of every annotation type through the tools, reads the editor's own client area back from the composed
desktop (toolbar cloaked: its shadow falls on the image) and compares it with the exported PNG, then crops and
compares again. Each comparison runs with DWM corner rounding off on our window, excluding only the DWM border ring
(this decides the exit code), and as shipped with rounded corners, excluding corner squares too (informational:
DWM's corner treatment touches a few pixels beyond the ring; `docs/FRICTION.md` P2-11).

Unit tests (167): Core (pipeline, settings, geometry, IO, plus the editor model: undo / redo invariants, hit
testing, Shift constraints, resize, step numbering, palette and style persistence round-trip, pixelate maths, text
editing with grapheme clusters and IME composition, scene diff and tile runs); Rendering (a golden image per
annotation type and one with all of them at 150 %, region updates bit-identical to a full render over 160 random
edits at two scales, footprints cover every changed pixel, pixelate reads only original pixels and is uniform block
means, crisp rectangles, multiply highlighter, step renumbering, CJK / emoji fallback, caret stops); Tools (every
tool through the real controller and renderer: creation, clicks that create nothing, Shift, select / move / resize,
handles in drawing tools, Delete, nudges, text and IME, undo while typing, restyle and its persistence event, crop,
committing changes no pixel, a 60-step random walk keeping the canvas exact with undo / redo through every state,
pen smoothing, shortcuts).

## Measured (gate, 2026-11-10, mixed DPI: DISPLAY1 at 150 %, three monitors at 100 %)

Self-contained exe, 5 fresh processes, medians; budgets from `docs/budgets.json`. Every run includes the full
annotation tour of `--selftest`.

| Measure | Budget | Phase 2 | Phase 1 |
| --- | --- | --- | --- |
| Hotkey to overlay on screen | 95 ms | 87.5 ms (75.9-93.3) | 84.9 ms |
| Selection confirmed to editor on screen | 50 ms | 39.7 ms (37.8-51.3) | 40.6 ms |
| Cold start to tray | 350 ms | 272 ms | 254 ms |
| Idle, private working set / private bytes | 60 / 150 MB | 49.1 / 125.6 MB | 39.6 / 115.7 MB |
| After one capture, private working set | 130 MB | 115.1 MB | 109.6 MB |
| Self-contained single file | 75 MB | 58.5 MiB | 57.3 MiB |
| UI thread block during output | 50 ms | N/A until phase 3 | N/A |

Keeping the editor open fast took three fixes (`docs/FRICTION.md` P2-16 to P2-18): no blocking gen-2 GC on the
confirm path (Avalonia reports bitmap memory as GC pressure; the frozen frame, crop and canvas no longer do, and a
background gen-2 runs while the user is choosing a region), and a toolbar that stays shown, cloaked and parked
off-screen between sessions, owned by the editor at the Win32 level.

**Editor updates** (`--bench-editor`, primary 3440x1440 at 144 Hz, medians; a "frame" is one vsync, 6.9 ms). The
UI thread re-renders only the changed 256-px tiles of the canvas and copies them into the displayed bitmap:

| Update | 800x500 at 100 %: UI thread / on screen | 3840x2160 fitted at 53 %: UI thread / on screen | Re-rendered at 4K |
| --- | --- | --- | --- |
| Rectangle drag preview (small / 3000x1700) | 0.2 / 6.9 ms | 0.7 / 7.0 ms, 2.7 / 6.9 ms | 0.13 / 2.5 MP |
| Ellipse drag preview (3000x1700) | 0.3 / 7.0 ms | 5.0 / 12.8 ms | 6.8 MP (bounding box) |
| Arrow, pixelate, highlighter previews | 0.3-0.4 / 7.0 ms | 1.2-3.3 / 7.0 ms | 0.5-3.3 MP |
| Pen stroke sample, text keystroke, undo | 0.3-0.5 / 7.0 ms | 0.4-0.6 / 7.0 ms | 0.13 MP |
| Full render of the scene, for comparison | 1.2 ms | 29 ms | 8.3 MP |

Committing a gesture re-renders nothing (the preview already was the renderer's output). At fit zoom the view uses
bilinear filtering while the canvas is changing and high quality 200 ms after the last change: high quality rebuilds
mipmaps of the whole bitmap on every change, which cost an extra frame at 4K (P2-12). Encoding the 4K PNG once for
export takes ~160 ms on a worker thread.

**WYSIWYG** (`--selftest-wysiwyg --synthetic-frame`): 0 differing pixels on DISPLAY4 (100 %) and DISPLAY1 (150 %),
full image (300,124 compared pixels each) and crop (249,084 each). Excluded: the DWM border ring, 2,276 pixels, all
identical at 100 % and all tinted by DWM at 150 %.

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
                               CapturePipeline + OutputStage + EditorSession (canvas, incremental tiles), the editor
                               model (annotations, DocumentState + EditHistory, EditorController, text editing,
                               hit testing / handles), settings + JSON source-gen + store, geometry, PixelBuffer,
                               TestPattern, IFileSystem / IClock, logging facade
src/Shotgun.Rendering/         SkiaSharp + HarfBuzzSharp only: SkiaImageRenderer (the one renderer for screen and
                               export, tiled), TextEngine (shaping, font fallback), PngEncoder / PngDecoder
src/Shotgun.Tools/             net10.0, Core only: the eleven editor tools (seam 2), registered in AppHost.Compose
src/Shotgun.Platform.Windows/  CsWin32: monitors/DPI, GDI capture, window snap, hotkey window, clipboard, DWM,
                               single instance, rolling file log, cursor, memory counters, Explorer launcher
src/Shotgun.App/               Shotgun.exe: AppHost (composition root), tray, overlay, editor window / view / toolbar,
                               Settings placeholder, notification, destinations, harness (--selftest, --selftest-dpi,
                               --selftest-wysiwyg, --bench-editor, --measure, --synthetic-frame)
tests/Shotgun.Core.Tests/      pipeline order and encode-once, settings round-trip and corruption, geometry, IO,
                               the editor model (history, hit testing, constraints, text editing, scene diff)
tests/Shotgun.Rendering.Tests/ golden images per annotation type (synthetic), region == full render, footprints,
                               pixelate, text, PNG round trip, flattening on white
tests/Shotgun.Tools.Tests/     the tools through the real controller and renderer
tools/                         build.ps1, with-lock.ps1, gate.ps1
docs/                          V1.md (spec), budgets.json, FRICTION.md
```

Dependency direction: Core has no dependencies; Rendering, Tools and Platform.Windows depend on Core only; App
composes all four. Core knows the annotation kinds (the model) but never a concrete tool. The pipeline is fixed
(capture, optional editor, encode once, destinations with the clipboard before the folder); features plug into one
of the three seams in `AppHost.Compose`. `bakeoff/` is the read-only stack bake-off
the design came from; the root build files skip it.
