# Shotgun

A minimal, fast screenshot tool for Windows 11, built to replace ShareX for one workflow: press a hotkey, select a
region (or snap to a window), annotate, and get the image on the clipboard and into a folder. C# / .NET 10 +
Avalonia 12 (Win32 backend, Skia), Win32 through CsWin32. The spec is [`docs/V1.md`](docs/V1.md).

The user documentation is in [`docs/user/`](docs/user/index.md) and the landing page in `site/`; both are published
by `.github/workflows/pages.yml` (see [Build from source](docs/user/building.md) for previewing them). This README
is for working on Shotgun itself.

**Status: v1 phase 4 (capture backends: DXGI Desktop Duplication and HDR).** These work end to end:

- The tray app, Ctrl+PrtScn and frozen multi-monitor capture.
- The overlay with window snap, magnifier and keyboard precision.
- The annotation editor (eleven tools, palette, stroke sizes, unlimited undo, zoom, crop), with a single rendering
  path for screen and export. It opens in its own window after the selection or (optionally) right on the frozen
  screen, like ShareX.
- The output pipeline: clipboard, then the folder through a local spool with background moves, timeouts and retries,
  then a toast.
- File name patterns, Settings (a main window with a rail of screens, undo and redo), launch at sign-in, logging and
  the permanent test harness.
- Two capture backends, GDI and DXGI Desktop Duplication, chosen per output, with HDR outputs tone-mapped to sRGB.

## Build

Needs Windows 10/11 x64, the .NET 10 SDK (`global.json` pins 10.0.401, later feature bands roll forward) and
PowerShell 7. One command restores, builds Release (warnings are errors), runs every unit test and publishes both
flavours:

```powershell
pwsh -NoProfile -File tools\build.ps1
```

| Output | What |
| --- | --- |
| `publish\self-contained\Shotgun.exe` | Single file, trimmed + ReadyToRun, no runtime needed (~59.7 MiB). What users run. |
| `publish\framework-dependent\` | `Shotgun.exe` + dlls (~26 MiB), needs the .NET 10 desktop runtime. |

Unit tests alone: `dotnet test --solution Shotgun.slnx -c Release` (xUnit v3 on Microsoft.Testing.Platform;
`global.json` opts `dotnet test` into MTP mode). Golden images for rendering tests are synthetic; regenerate them
after an intended rendering change with `SHOTGUN_UPDATE_GOLDEN=1` and review the PNG.

## Run

Start `publish\self-contained\Shotgun.exe`. No window opens; a tray icon appears.

- **Ctrl+PrtScn** (or the shortcut set in Settings) or the tray's **Capture region**
  starts a capture. If the shortcut is taken by another app (for example ShareX), a toast says so, the tray tooltip
  reads "hotkey unavailable" and Settings shows the conflict next to the shortcut. While the editor is open, a
  capture closes it first. If the editor has annotations or a crop, though, the capture does not start. The editor
  comes forward and asks inline ("Discard your edits?"). Press the shortcut again (or **Discard**) to discard them and
  capture, or Esc to discard without capturing. Any other key keeps editing.
- **Overlay:** drag to select, or hover to snap to a window (the desktop snaps to the monitor) and click. Type a size
  (`256x942`) for a fixed rectangle that follows the cursor; mouse wheel zooms the view 1/2/4/8× around the cursor for
  pixel-precise drags (Shift+wheel jumps to 8× or 1×; zoom ends once a region exists). Arrow keys move the cursor 1 px
  (Shift: 10 px). Enter takes the hovered snap, the typed size or the drag. Esc clears a typed size or a drag first,
  then cancels. Right-click cancels.
- **Annotate** (Settings, Capture): *In the editor window* (the default, below), *On the screen* (the next bullet) or
  *Off* (the selection goes straight to the outputs).
- **On the screen** (V1.md 1.4.1): the editor's toolbar appears on the frozen screen with the overlay, at the top of
  the monitor the cursor is on, and follows the cursor from monitor to monitor. The first tool, **Region** (C, the
  Crop button), selects as the overlay always does (drag, or hover and click a window). Once there is a region, its
  handles resize it, a drag inside moves it, a drag outside draws a new one and a double-click inside removes it.
  Every other tool works anywhere on the frozen screen, before or after the region exists. The region decides what is
  saved. Once it exists, everything outside it (annotations included) is dimmed, and before that, drawing shows the
  screen undimmed. While picking a region, typed size and wheel zoom work as on the plain overlay. After a region
  exists the frozen screen stays 1:1. While you drag, the toolbar moves to the
  bottom of the monitor when the cursor or the region reaches it. Enter or Done copies and saves, Ctrl+C copies,
  Ctrl+S saves, and each of them closes the overlay (without a region they take the window under the cursor, or its
  monitor). Esc or right-click closes. With annotations it first asks in the toolbar ("Discard your edits?"), and Esc
  again discards. Keys, colours, sizes, undo and text editing are the same as in the editor window.
- **Editor** (with Annotate set to *In the editor window*):
  the selection 1:1 in physical pixels (fitted when larger than 80 % of the monitor's work area, and centred in it),
  with a floating toolbar (solid, in Shotgun's own palette and accent: `docs/SETTINGS.md` section 5)
  below it (drag its grip to move the editor). On a work area narrower than the one-row toolbar (~1120 DIP, e.g. a
  1366x768 laptop at 125 %) the palette and stroke sizes move to a second row. Enter / Done copies and saves, then
  closes. Ctrl+C
  copies and Ctrl+S saves, and the editor stays open for both (*Copy also saves* and *Save also copies* in Settings
  make each do both, here and on the screen). Esc closes, but with annotations or a crop it first asks once, inline
  (a second Esc discards, any other key keeps editing).

  | Tool | Key | Use |
  | --- | --- | --- |
  | Select | V | Click to select (topmost wins; rectangles and ellipses are picked on their outline, so what lies inside them stays clickable, and anywhere inside once selected), drag to move (Shift: one axis), handles to resize (a click on a handle changes nothing; the handle keeps where it was grabbed), Delete to remove, arrows nudge 1 px (Shift: 10). Double-click text to edit it, even under a box or a highlighter. |
  | Rectangle, Ellipse | R, E | Drag; Shift = square / circle. |
  | Line, Arrow | L, A | Drag; Shift = 45-degree steps. |
  | Pen | P | Freehand, smoothed. |
  | Highlighter | H | Drag a marker rectangle; multiplied, so dark text under it stays dark. The white swatch draws a yellow marker and black a light grey one (white would not show, black would hide the text). |
  | Text | T | Click, type (Unicode, IME, emoji); Enter commits, Shift+Enter new line, Esc commits. A click on existing text edits it, even under a box or a highlighter. |
  | Step counter | N | Click to place 1, 2, 3...; deleting one renumbers the rest. |
  | Pixelate | X | Drag; destructive in the saved image (block means of the original pixels; stroke size = block size, at least 10 px; leftover pixels are spread over the blocks, so no block at the edges is thinner). |
  | Crop | C | Drag the final image bounds (a drag back to where it started crops nothing), drag inside to move, handles to resize, double-click inside to reset. Applied on export. |

  Palette: eight swatches (the first is Shotgun's accent, `docs/SETTINGS.md` 5.1; also Shift+1 to Shift+8, and [ / ] step through them) and
  three stroke sizes (also keys 1, 2, 3). Picking one restyles the selected annotation, the text being typed or the
  shape being drawn or dragged (as one undo step with it), and the pick is remembered in settings.json. It only changes
  what that kind shows: a stroke size does nothing to a highlighter and a colour does nothing to pixelate, and neither
  records an undo step. Newly
  drawn shapes are selected, so a colour picked right after drawing restyles them. Ctrl+Z undoes, Ctrl+Y and
  Ctrl+Shift+Z redo, without limit (while typing, Ctrl+Z discards the typing and Ctrl+Y does nothing). Ctrl+0 fits,
  Ctrl+1 shows 100 %, Ctrl+wheel zooms around the cursor, the wheel / Shift+wheel / middle-drag pan, and the toolbar's
  percentage toggles fit and 100 %. The Done tooltip says what Done does with the current output settings.
- **Output** (Done, or a capture with the editor off): the image is encoded to PNG once. The clipboard gets PNG +
  CF_DIBV5 first, on a dedicated clipboard thread (handing a 4K image to Windows copies ~58 MB, which the UI thread
  never waits for). Then the folder. The PNG is written to the local spool (`%LOCALAPPDATA%\Shotgun\spool`, temp file
  + atomic rename, with a `.json` sidecar naming the target), and a background worker moves it to the save folder. It
  copies the file to a temp name there and renames it, so nobody reading the share ever sees half a file. A move that
  takes more than 10 s, or fails, leaves the image in the spool ("Saved locally, will retry"). It is retried after
  30 s, 2 min, 10 min and then every 10 min, at once when another image reaches that folder, at every start of
  Shotgun, and on **Retry now** in Settings. Names come from the file name pattern and are sanitized (letters and
  digits of any script, space, `-_.()`; reserved names like `CON` get a `_` prefix; 120 characters at most). A name
  that is already taken gets `-1`, `-2`, so nothing is overwritten.
- **Toast:** bottom right of the primary work area, with a thumbnail, the status and the path; it never takes focus,
  hides after 4 s (hovering keeps it), and a click opens Explorer with the file selected. "Saved locally" toasts have
  an **Open spool folder** button; images that reach the folder later get a "Saved" toast of their own.
- **Tray menu:** **Capture region**, **Open save folder**, **Open spool folder** (only while images are waiting),
  **Settings**, **Quit**. The tray tooltip shows how many images are waiting and when this copy was built. Launching
  Shotgun again opens Settings in the running instance.
- **Settings** (`docs/SETTINGS.md`): Shotgun's main window, opened by the tray's **Settings**, a second launch, a
  toast's **Open Settings** or `--open-settings`. It is built only then, and asking for it again while it is open
  brings it forward.
  A rail on the left (Alt+1 to Alt+5) holds *Capture*, *Output*, *Editor*, *General* and, at the bottom, *Status*;
  each settings page has an "On this page" list of its sections. Every change applies at once and is saved
  atomically; **Undo** and **Redo** in the top bar (Ctrl+Z, Ctrl+Y) take back the changes made while the window is
  open, and a row that differs from its default has a reset button. A new profile starts dark. You can choose Light,
  or have it follow the Windows theme live, and a saved choice is kept.
  *Capture*: the shortcut field (click **Record** and press the new chord; a modifier is needed except for PrtScn
  and F1-F24; it registers before it is saved, so a conflict is shown under the row while the old shortcut stays;
  **Clear** goes back to Ctrl+PrtScn), where the tools are (in the editor window, on the screen, off; a
  `settings.json` from before this setting keeps its choice). *Output*: copy to the clipboard, save to a folder, the
  folder (typed, or **Browse**, which never starts in a network folder, with its reachability under it), the file
  name pattern with a live preview and token chips, how long a move may take, the waiting images with **Retry now**
  and **Open spool folder**. *Editor*: default colour and stroke. *General*: the app theme, launch at sign-in (the
  HKCU Run key), the version and **Open logs folder**. *Status*: the shortcut's registration, the save folder, the
  spool and the app, live. A rail dot marks a screen that needs attention (shortcut not registered, folder
  unreachable, images waiting).

File name tokens: `{yyyy}` `{yy}` `{MM}` `{dd}` `{HH}` `{hh}` `{tt}` `{mm}` `{ss}` `{fff}`, `{counter}` (increases with
every saved image that uses it) and `{monitor}` (1 = primary). Default `{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}`.

Files: settings in `%APPDATA%\Shotgun\settings.json` (hand-editable; a corrupt file is renamed to
`settings.json.bad-<timestamp>`, defaults are used and a toast says so), logs in `%LOCALAPPDATA%\Shotgun\logs` (daily,
kept 7 days, never window titles), the spool in `%LOCALAPPDATA%\Shotgun\spool` (a spooled image whose sidecar is
missing or corrupt goes to the current save folder; a corrupt sidecar is kept as `.bad-<timestamp>`), images in
`Pictures\Shotgun` unless another folder is set.

## Command-line flags

| Flag | Purpose |
| --- | --- |
| `--profile-dir DIR` | Isolated profile: settings, logs, spool and saved images all under `DIR`. **Required** for every automated mode (the app refuses to start without it). Also scopes the single-instance mutex, so a test never signals a real running Shotgun. |
| `--exit-after N` | Hard exit after N seconds (automated modes default to 120). |
| `--capture` | Start a capture after the startup warm-up, as if the hotkey was pressed. |
| `--selftest` | Unattended end-to-end flow including one of every annotation tool, exit 0 on success (see Testing). |
| `--selftest-dpi` | The seven mixed-DPI checks. Exit 0 = all pass on a mixed-DPI layout; 3 = all pass but no monitor is above 100 % (not verified); 1 = a check failed. `--shots-dir DIR` also saves `dpi_*.png` evidence (real desktop content: keep it local; `screenshots/` is gitignored). |
| `--selftest-wysiwyg` | Editor on screen vs exported PNG, every annotation type, on the 100 % primary and the high-DPI monitor (see Testing). Exit codes as for `--selftest-dpi`. `--shots-dir DIR` saves the screen grabs and exports, plus `ui_*.png` views of the toolbar and chrome (screen grabs: keep those local). |
| `--selftest-onscreen` | Annotating on the screen (V1.md 1.4.1) through the app's own handlers: toolbar placement on every monitor, every tool, region adjustments, the discard question, capture triggers, and overlay vs exported PNG (see Testing). Exit codes as for `--selftest-dpi`; `--shots-dir DIR` saves the screen grabs and exports. |
| `--synthetic-frame` | Capture a deterministic test pattern instead of the desktop (`TestPattern` in Core). Everything downstream runs unchanged; runs are reproducible and their evidence images are safe to commit. |
| `--bench-editor FILE` | Opens the editor on synthetic 800x500 and 3840x2160 captures and times preview / commit / undo updates and a full render; writes JSON. Visible: run it under the lock. |
| `--measure FILE` | Runs `--selftest` in N fresh processes (`--runs N`, default 5) plus one idle process (`--idle-seconds S`, default 60), each with its own isolated profile under `--profile-dir`, and writes statistics to `FILE`. A `--capture-backend` given to it is passed on to the children. With `--compare-backends gdi,dxgi` it is an interleaved A/B instead: N rounds of one child per backend (order alternating), then one idle child per backend, statistics per backend. |
| `--force-theme light\|dark` | In-app theme override; no system setting is touched. |
| `--open-settings [screen[#key]]` | Open Settings at startup, on the last screen or on the one named, scrolled to a row or section with its card flashed and its control focused (`general`, `capture#capture.hotkey`, `editor#defaults`); an unknown screen or key opens the first screen and logs a warning. `--on-monitor DISPLAYn\|index` picks the monitor. |
| `--selftest-output` | The output pipeline checks (see Testing). `--real-unc` also tries one real, unresolvable share (`\\shotgun-test.invalid\share`) once. |
| `--selftest-settings` | Settings (`docs/SETTINGS.md` 2, 4, 6) driven through its own handlers (see Testing). `--shots-dir DIR` writes every screen in both themes, rendered from the window itself (synthetic content and the test profile). |
| `--selftest-theme` | The look of `docs/SETTINGS.md` section 5, in-process: Fluent switches, sliders, accent buttons and the focus ring use the Shotgun accent (not the Windows one) in both themes, the toolbar and toast are solid on the `Overlay` and `Line2` tokens, every text token reaches 4.5:1 for every accent candidate, toasts honour reduced motion. `--shots-dir DIR` writes the accent sample sheets (`accent_<name>_<theme>.png`, `contact_<theme>.png`): rendered off screen from generated content, no desktop. |
| `--docs-shots DIR` | The pictures of the website and the user docs (`docs/user/images/`), written to `DIR`: the app's own views over a generated desktop, both themes, rendered off screen (see Testing). Exit 0 when every file was written. `tools\docs-shots.ps1` runs it. |
| `--accent orange\|violet\|pink\|blue` | Another accent candidate, in-app, for automated runs only (sample runs; nothing is saved). |
| `--fake-target ok\|slow\|unreachable\|failing` | The save folder behaves like a healthy, slow (3 s writes), hung or failing share; for trying the spool by hand. Needs `--profile-dir`. |
| `--capture-backend gdi\|dxgi\|auto` | Capture backend (V1.md 2.4). `auto` (the default) uses DXGI Desktop Duplication for HDR outputs and the measured faster backend for SDR outputs; `gdi` and `dxgi` force one backend for every output (DXGI still falls back to GDI per output when duplication fails). |
| `--selftest-capture` | GDI vs DXGI on the same static content, per-output timing, access-lost recovery, HDR state and tone-mapping cost (see Testing). |
| `--selftest-faults` | Injected failures and edge cases through the app's own code paths (see Testing). |
| `--debug-log-titles` | Allow window titles in the log (off by default). |

Internal flags used by `--measure`, `--selftest-output` and `--selftest-faults` for their children: `--child-result
FILE`, `--post-wait S`, `--idle-measure S`, `--measure-note TEXT`, `--selftest-spool-recovery`, `--selftest-quit-flush`,
`--selftest-session-end parked|overlay|editor` (Windows shutting down, asked of its own windows only),
`--selftest-settings-startup` (started on a seeded settings.json: the start-up toast and what is saved),
`--measure-settings` (the main window's `settings_open_ms`, `settings_reopen_ms`, `settings_slowest_first_visit_ms` and
`settings_retained_private_ws_mb` / `_bytes_mb`, run by `--measure` after the self-test runs). With
`--capture-backend gdi` and an HDR output, `--measure` also runs a few `--selftest` children with `auto` and records
them under `auto_pass` (report only).
Unknown flags and out-of-range numbers make the app exit with code 2 instead of starting.

Comparison switches (environment, honoured only by automated runs: `--selftest*`, `--measure` and its children; a
normal start ignores them): `SHOTGUN_CAPTURE_MODE=serial|single`, `SHOTGUN_CAPTURE_BANDS=N` (GDI);
`SHOTGUN_SDR_BACKEND=gdi|dxgi` (what `auto` uses for SDR outputs), `SHOTGUN_DXGI_KEEP=nothing|device|duplication`,
`SHOTGUN_DXGI_FIRST_FRAME_MS=N` (DXGI).

## Testing (in-process only)

Every GUI test drives the app's own handlers through flags and never sends synthetic input. Pointer samples go to the
editor view's `HandlePointer` in DIPs (the same entry point real pointer events use, so zoom and DPI conversion are
exercised), keys to the window's `HandleKey`, typed text to `HandleTextInput`, IME composition to the controller.
Visible runs take the desktop lock and always run with an isolated profile and a hard timeout through
`tools/with-lock.ps1`:

```powershell
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 120 --selftest --exit-after 90
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 150 --selftest-dpi --exit-after 120
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 150 --selftest-wysiwyg --synthetic-frame --exit-after 120
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 170 --selftest-onscreen --synthetic-frame --exit-after 140
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 200 --selftest-output --synthetic-frame --exit-after 170
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 150 --selftest-settings --exit-after 120 --shots-dir screenshots\settings
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 150 --selftest-capture --exit-after 120
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 120 --selftest --capture-backend dxgi --exit-after 90
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 150 --selftest-faults --exit-after 120
pwsh -NoProfile -File tools\with-lock.ps1 -Exe publish\self-contained\Shotgun.exe -TimeoutSec 180 --selftest-theme --exit-after 150 --shots-dir screenshots\theme
pwsh -NoProfile -File tools\test-with-lock.ps1  # the lock script itself, on a temporary lock (no desktop)
pwsh -NoProfile -File tools\gate.ps1          # --measure (GDI pinned) under the lock, compared to docs\budgets.json
```

`with-lock.ps1` takes `.desktop.lock` atomically (waits, treats locks older than 6 minutes as stale and takes a stale
one over by an atomic rename, so only one waiter wins; heartbeats during long runs), refuses to run without
`--exit-after`, adds and afterwards deletes an isolated
`--profile-dir` under `.test-profiles\` unless you pass one, passes each argument verbatim, kills only the PID it
started on timeout, and releases the lock in `finally`. Put the app's flags last and do not insert a bare `--`.

`--docs-shots DIR` (`pwsh -NoProfile -File tools\docs-shots.ps1`: the published exe, the desktop lock, its own isolated
profile, the pictures into `docs\user\images\`) renders the documentation pictures, every one from the app's own views,
renderer and theme tokens over a generated 1920 x 1080 desktop at 2x (`Harness/DocsDesktop.cs`: a gradient, a taskbar,
three invented windows), in the light and the dark theme: the editor with annotations drawn through the real tools and
its toolbar, the toolbar alone, annotating on the screen, the overlay mid-drag and snapped to a window (synthetic snap
candidates), the two output toasts and every Settings screen. Nothing appears on the desktop: the views render in no
window, and the Settings window and the toast are placed off every monitor. What would show this machine is presented
instead (`AppHost.Presented`): the shortcut as registered, `\\server\share\Screenshots` as reachable (never touched), a
synthetic settings path, the capture backend line and the preview's time. Window pictures sit on a stage with the
corners, border and shadow DWM would draw.

`--selftest` checks, in order: checked `RegisterHotKey` (a probe chord registers, its duplicate is reported as a
conflict); capture with frame-time stats over 300 ms of simulated hovering; the frozen frame is real desktop
content; arrow-key nudges; a typed size (`80x50` follows the cursor, Esc clears it without cancelling); pick-time
zoom at 4× (four screen pixels move the cursor one image pixel, a drag gives a rectangle in image pixels); an 800x500
selection; editor 1:1; Copy (PNG + CF_DIBV5 and nothing else); Save into the
isolated profile; saved PNG bytes == clipboard PNG bytes, encoded exactly once; decoded PNG == the frozen-frame crop
byte for byte. Then one of every annotation tool through the editor's handlers (Shift constraints checked, text
with Shift+Enter, accents, CJK and emoji), select + Delete with step renumbering, Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z,
move, resize by handle, restyle, double-click text edit, an IME composition, crop, the zoom keys; the canvas equals a
from-scratch render; Copy + Save of the annotated image (one encode, same bytes, decoded == the canvas crop the
editor shows); the picked colour and stroke are in settings.json; Esc asks inline, the second Esc closes. Then Esc
and right-click cancel the overlay; Enter confirms a snapped window and Enter in the editor (Done) delivers to the
clipboard and, through the spool, the folder (the file lands in the save folder, the spool is empty again), then the
"Saved" toast appears at the bottom right with thumbnail and path and is never the foreground window; a dispatcher
heartbeat (~1 ms) measures the longest UI-thread block from Done until the toast
(`ui_thread_max_block_ms_during_output`); a second launch exits 0 and opens Settings in this instance.

`--selftest-output` (editor off, a switchable fake in front of the save folder, the heartbeat running throughout):
the clipboard's UI-thread cost for a 4K image (noise, ~25 MB PNG, and desktop-like); a local save (same bytes as the
clipboard, spool empty, toast placement, auto-hide after 4 s, hover keeps it); a hostile pattern and `NUL` end to
end; collisions `-1` to `-3` with the existing file untouched; an unreachable folder (the fake hangs like a dead SMB
server): the image is accepted into the spool in ~0.1 s, the move times out after 10 s, image and sidecar stay in the
spool, toast "Saved locally, will retry", tray count; the folder comes back and the scheduled retry delivers it; a
real failure (a file where the folder should be), fixed, then **Retry now**; with `--real-unc`, one attempt at
`\\shotgun-test.invalid\share`; and a child process whose prepared spool (image + sidecar, corrupt sidecar, orphan
image, stale sidecar, temp file) must be delivered and cleaned at startup. It fails if the UI thread is ever blocked
50 ms or the toast becomes the foreground window.

`--selftest-settings` (the main window, never activated; key events are raised on its own controls and
`WM_NCHITTEST` is sent only to its own window): no screen factory runs before it opens; it is hidden until its first
frame and has no backdrop; the top bar's hit test, normal and maximised; every value of every row set through its
control and checked live and in settings.json, then undone and redone (the shortcut through the hotkey gate, on probe
chords only); slider drags and typing as one undo entry, the number box's snapping and clamping, reset; a pending and
a refusing gate; the shortcut field (live modifiers, refusals, a conflict with the old shortcut kept, Esc, focus loss,
PrtScn on key-up, Clear, Alt+digit and Ctrl+Z taken while recording); the folder field (reachable, will be created,
unreachable, invalid entries kept, the picker's result and start location); the file name field (preview, unknown
token, `CON`, 300 characters, chips); the spool row and Retry now; Ctrl+Z / Ctrl+Y / Alt+digit; deep links; the "On
this page" anchors; one Tab stop per list; launch at sign-in through the profile fake; the Status screen; the
attention dots; state.json and reopening; then every way of opening Settings: the tray menu's Settings item (through
the native menu's own click path), a second launch (this profile's single-instance signal) and the "Shortcut
unavailable" toast's **Open Settings** (to `capture#capture.hotkey`), each with the window closed and open.
settings.json must equal the live settings.

`--selftest-capture` (V1.md 2.4; nothing is switched, HDR included): every monitor must have a DXGI output with the
same rectangle (HDR state, SDR white level and rotation are reported); on every monitor in turn the editor shows a
synthetic test pattern 1:1 (toolbar cloaked, square corners), GDI and DXGI capture the whole desktop three times
each, interleaved, DXGI both with a kept device and with the shipped policy that keeps nothing (so every one of those
captures waits for a new duplication's first image; meanwhile the pattern window re-renders its unchanged pixels so
DWM keeps presenting its output), and inside our own window (DWM border ring excluded) they must
agree pixel for pixel, with DXGI having really read that output and no GDI fallback (a rotated output is covered:
DXGI turns it upright); per-output timing of both; captures reuse the cached output description; access lost,
simulated by releasing our own duplication, falls back to GDI for that output with the right pixels and the next
capture creates a new duplication (also with kept duplications, where an unchanged desktop is served from the kept
frame and is still exact); an unexpected (non-DXGI) exception costs only that output's DXGI read; on an output that is
already in HDR, SDR content in our window must come back within ±1 code value, otherwise that is reported as not
verifiable; and the tone-mapping cost on synthetic 3840x2160 float16 frames (SDR only, and 30 % highlights), with the
SDR one checked for passthrough. Before all of that, while the process is still cold, it tone-maps a realistic
synthetic desktop frame (white page, text, UI, a small HDR video) 16 times about 60 ms apart, single-threaded and as
four concurrent conversions, with SDR white held just below and just above its exact level. Only the video may take
the per-pixel path, SDR content must come back exactly, and no run may be slow (this catches the tiering slowdown of
`docs/FRICTION.md` P6-3). `--selftest` reports the tone-map time of every HDR capture it makes, and `--measure`
collects them (`hdr_tone_map_ms_per_capture`). `--selftest` and `--selftest-dpi` pass with `--capture-backend gdi`
and `dxgi` too.

Launch at sign-in writes the HKCU Run key only for the real profile; any run with `--profile-dir` keeps the value in
a file inside the profile instead, and every automated run reads the real Run key before and after and fails if it
changed.

`--selftest-wysiwyg` opens the editor 1:1 on a 720x420 selection on the 100 % primary and on the 150 % monitor,
draws one of every annotation type through the tools, reads the editor's own client area back from the composed
desktop (toolbar cloaked: its shadow falls on the image) and compares it with the exported PNG, then crops and
compares again. It must find 0 differing pixels with DWM corner rounding off on our window, ring excluded (this
decides the exit code); the as-shipped rounded pass (ring and corner squares excluded) is logged for information:
DWM's rounded-window composition touches a stray pixel outside our bitmap now and then (`docs/FRICTION.md` P2-11,
P5-16).

`--selftest-onscreen` (Annotate set to *On the screen* in its isolated profile; pointer samples in physical pixels go to
the on-screen editor's `Pointer`, the entry point the overlay windows' real pointer events use, keys to its
`HandleKey`, text to `HandleTextInput`, IME composition to the overlay's own IME client; the real cursor never moves):
on the 100 % primary and the high-DPI monitor, the toolbar is on screen after the hotkey (timed) and follows the
cursor to every monitor (top centre of the work area, at that monitor's DPI); a drag towards it moves it to the bottom
exactly once and it stays there; a rectangle drawn before any region (rendered tiles on the overlay); a 720 x 420
region picked by the overlay's own drag with the view zoomed to 4× (timed: confirm to shown; the zoom is back at 1×
once the region exists); one of every annotation inside it; select, move,
resize, two undos and redos, a double-click text edit and an IME composition; the region resized by its handle and
moved, annotations untouched; then the composed desktop inside the region must equal the exported PNG with 0
differing pixels (no exclusions); Enter delivers to the clipboard and the folder (one encode, saved bytes == exported
bytes). Then a region spanning two monitors that share an edge (a mixed-DPI pair first) with annotations across the
edge, compared the same way, finished with Ctrl+S (save only, closes). Then Esc with annotations asks inline (Shift
alone does not answer, another key keeps editing), a capture trigger with annotations asks and a second trigger
discards and captures, right-click and Esc without annotations close, and Ctrl+C without a region copies what a click
would take and closes.

`--selftest-faults`: the overlay warm-up step fails on purpose at startup (the app runs, the other steps run, the
startup toast queued before it is shown); exceptions nobody catches (a dispatcher callback, an async void, an
unobserved task) are logged and the app keeps running; a capture that throws ends in an error toast with nothing left
on screen, and the next capture works; a Copy whose encode throws reports the failure with an error toast, and the
next Copy works; a capture triggered while the editor has edits asks first (another key keeps editing, Esc discards
without a capture, a second trigger or **Discard** captures; without edits it captures at once); a capture cancelled
before its capture task starts leaves no overlay shown; every icon-only toolbar control has an accessible name,
Shift+3, ] and [ pick colours, the Done tooltip follows the output settings; a WM_SETTINGCHANGE posted to our own
watcher window re-reads the monitor layout and re-warms the overlays; a changed move timeout reaches the spool at once;
and a child process with slow settings writes changes a setting and quits at once: it is on disk afterwards. Three more children send WM_QUERYENDSESSION, as Windows
does at shutdown, to their own windows (parked, with a capture overlay up, with an editor holding edits): every window
agrees, the app exits and the setting changed just before is on disk.

Unit tests (578): Core (pipeline, settings, geometry, IO, file name patterns and sanitizing with hostile input,
collision naming, the spool with an in-memory file system and a fake clock: success, temp-then-rename order, the 10 s
timeout, a late finish, the backoff schedule, retry now, a delivery waking the others, startup retry, both crash
windows, corrupt and invalid sidecars, orphans, a spool image deleted by hand, an image spooled during recovery, a
failure reported after the target rename, leftover temp files at the target, the move timeout read per attempt; the
shortcut recorder, chord validation, the launch-at-sign-in fake; plus capture maths: float16 decoding of all 65,536
patterns, the tone-mapping curve (SDR passthrough within ±1 at five white levels, SDR white stays 255, monotonic, never
above 1, hue kept, no NaN or negative output, gamut mapping), rotated surfaces copied upright, the backend selection
rule, the duplication acquire loop against a scripted fake, the comparison switches; plus the editor model: undo /
redo invariants, hit testing (outline bands, text under other annotations), Shift constraints, resize, step
numbering, palette and style persistence round-trip, half-pixel sizes, pixelate maths (a property test over 3,000
random areas: exact tiling, no block thinner than the block size), text editing with grapheme clusters and IME
composition, scene diff and tile runs); Rendering (a golden image per annotation type and one with all of them at
150 %, region updates bit-identical to a full render over 160 random edits at two scales, footprints cover every
changed pixel, pixelate reads only original pixels and is uniform block means with no thin edge blocks, crisp
rectangles, multiply highlighter and its white / black markers, step renumbering, CJK / emoji fallback, caret stops);
Tools (every tool through the real controller and renderer: creation, clicks that create nothing, Shift, select /
move / resize, a click on a handle and the grab offset, no collapse on resize, handles in drawing tools, Delete,
nudges, text and IME (a click elsewhere keeps an open composition), undo and redo while typing, restyle and its
persistence event, a pick during a drag, picks with no visible effect, a lost pointer capture, crop (a drag back to
its start), committing changes no pixel, a 60-step random walk keeping the canvas exact with undo / redo through every
state, retired render buffers freed after ten copy cycles and after a borrowing delivery, pen smoothing, shortcuts);
App (out-of-range command-line numbers, the Explorer reveal of a path with a comma, the snap filter for transparent
layered windows, an invalidation during an output query, editor and Settings placement in the work area, the file
name counter after a failed spool write, the on-screen toolbar's placement: following the cursor's monitor at its DPI,
inside the work area, out of a dragging cursor's or the region's way and never flickering back). Plus the on-screen
editor's model: version 1 `openEditorAfterCapture` migrating to `annotate`, the editor host chosen per run and
`FinalOutputs`, a tile rendered on its own equal to the same tile of a full render for every kind, and a whole-frame
session's sparse canvas exporting exactly the full render of its crop after every edit while holding only touched
tiles.

## Measured (gate, 2026-11-10, mixed DPI: DISPLAY1 at 150 %, three monitors at 100 %)

Self-contained exe, 5 fresh processes, medians; budgets from `docs/budgets.json`. Every run includes the full
annotation tour of `--selftest`.

| Measure | Budget | Phase 4 | Phase 3 | Phase 2 | Phase 1 |
| --- | --- | --- | --- | --- | --- |
| Hotkey to overlay on screen | 100 ms | 83.3 ms (82.5-95.0) | 86.7 ms (82.6-102.1) | 87.5 ms (75.9-93.3) | 84.9 ms |
| Selection confirmed to editor on screen | 50 ms | 32.8 ms (32.4-34.5) | 42.0 ms (36.3-46.1) | 39.7 ms (37.8-51.3) | 40.6 ms |
| Cold start to tray | 350 ms | 263 ms | 273 ms | 272 ms | 254 ms |
| Idle, private working set / private bytes | 60 / 150 MB | 47.8 / 127.5 MB | 47.5 / 124.1 MB | 49.1 / 125.6 MB | 39.6 / 115.7 MB |
| After one capture, private working set | 130 MB | 117.2 MB | 117.2 MB | 115.1 MB | 109.6 MB |
| Self-contained single file | 75 MB | 60.4 MiB | 59.7 MiB | 58.5 MiB | 57.3 MiB |
| UI thread block during output (max of 5) | 50 ms | 21.9 ms (median 13.6) | 19.2 ms (median 13.0) | N/A | N/A |

The hotkey-to-overlay budget was raised from 95 to 100 ms in phase 4: single runs on a live desktop swing by about
as much as the old margin. Phase 4 runs the default `--capture-backend auto`, which is GDI on an all-SDR desktop.

**Settings** (the main window, `--measure-settings` in the same gate run, never activated; budgets at about 1.3 times
the worst of ten runs at the switch-over, 2026-11-11, `docs/FRICTION.md` P12-10):

| Measure | Budget | Switch-over (worst of 10) |
| --- | --- | --- |
| Open: the call to the first frame on screen | 105 ms | 80.8 ms |
| Reopen (the second open in the same process) | 55 ms | 42.0 ms |
| Slowest first visit to a screen (Output) | 60 ms | 44.3 ms |
| Memory kept 5 s after closing, private working set / private bytes | 35 / 40 MB | 26.9 / 28.8 MB |

No closed window survives a full collection, and nothing of it is built before it opens (0 screen factory calls in
the idle run). With an HDR output on a desktop where nothing moves, a capture waits 100 ms for a DXGI image and then
falls back (Known gaps): the gate's hotkey-to-overlay median was 181-186 ms that night for this build and for the one
before it alike, and 67-70 ms with `--capture-backend gdi`. Since the review fixes (`docs/FRICTION.md` P13-14) every
budgeted run uses `--capture-backend gdi`; two gate runs measured hotkey to overlay 69.3 / 68.1 ms and every budget
passed, settings ones included (retained 26.9 / 25.0 MB working set, 27.6 / 26.0 MB private bytes). The gate's
report-only `auto` pass on the same desktop: 185.1 / 184.6 ms, 3 of 3 captures fell back to GDI.

The clipboard costs the UI thread under 1 ms for a 4K image (`--selftest-output`); the work itself, 25-55 ms for a
4K image whose PNG does not compress, runs on the clipboard thread.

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

**Annotating on the screen** (`--selftest-onscreen`, real desktop, 4 runs of 5 captures, all monitors at 100 % that
evening): hotkey to overlay 62-91 ms (the same path as the editor window's 73 ms gate median); hotkey to toolbar
visible 69-99 ms, about 8-15 ms after the overlay, which it never delays; region confirmed to shown with its handles
8-29 ms (the tools are usable throughout: the toolbar is up from the hotkey). 0 differing pixels between the overlay
and the export: 342,000 pixels (a region resized and moved after annotating, 12 annotations) and 180,000 (a region
across two monitors), every run, no pixel excluded. While editing, the frozen frame and the overlay slices are held as
while selecting (private working set about 158 MB on the real desktop), plus 256 KB per tile an annotation touches (7
tiles, 1.8 MB, for the tour's 12 annotations); 5 s after the capture the private working set is 111 MB (budget 130).

Capture backend (V1.md 2.4: measure, record here). GDI, as tuned in phase 1: each monitor is captured on its own thread;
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

**GDI vs DXGI Desktop Duplication** (phase 4, V1.md 2.4; a multi-monitor desktop with mixed DPI, all outputs SDR).
Pixel identity (`--selftest-capture`, our own window showing a synthetic pattern on each monitor in turn, three
interleaved pairs per monitor): **0 differing pixels in 3,047,088 compared**, a rotated output included. Timing, first
capture of fresh processes, interleaved A/B (`--measure --compare-backends gdi,dxgi`), 6 runs per backend, medians:

| Backend | Hotkey to overlay | Capture | After one capture, working set | Idle working set / private bytes |
| --- | --- | --- | --- | --- |
| GDI | 82.3 ms | 54.8 ms | 116.9 MB | 48.1 / 124.5 MB |
| DXGI, nothing kept between captures | 76.6 ms (69.8-97.5) | 50.9 ms | **135.3 MB** (budget 130) | 48.6 / 123.0 MB |
| DXGI, device kept warm | 68.2 ms | 45.6 ms | **168.2 MB** | **99.6 / 189.8 MB** (budgets 60 / 150) |

Later captures (warm device, `--selftest-capture`): DXGI 21.8 ms vs GDI 45.2 ms for the whole desktop. DXGI is faster,
but only within the memory budgets when nothing is kept, and then its working set after a capture is over budget
(the driver keeps memory after the device is released). **Decision: `auto` uses GDI for SDR outputs and DXGI for HDR
outputs** (GDI cannot read HDR). DXGI keeps nothing between captures: one device per adapter is created for the
capture (17-19 ms) and released afterwards off the hotkey path. A new duplication delivers its image with the next
present of that output, usually within a refresh. Empty frames and WAIT_TIMEOUTs are waited through, in slices of
at most 5 ms, until 100 ms have passed; then that output falls back to GDI. DWM presents only what changes, so on a
still desktop no image comes at all (phase 5; see Known gaps).

The "driver keeps memory" above was the driver holding the released staging texture's memory after the device was
gone. Releasing the device with `ClearState`, `Flush` and `IDXGIDevice3::Trim` first frees it (3-11 ms, off the
hotkey path; `docs/FRICTION.md` P6-7). Re-measured with one output in HDR (`--compare-backends gdi,dxgi`, 4 runs each,
medians), DXGI for every output is now within budget: hotkey to overlay 81.9 ms vs GDI 87.0 ms, capture 54.8 vs
61.7 ms, after one capture 121.5 vs 117.1 MB, idle 49.9 vs 47.6 MB. `auto` still uses GDI for SDR outputs; switching
needs the full A/B of the decision rule (V1.md 2.4).

**HDR, measured** (one output in HDR: 3440x1440, SDR white 264 nits, peak 450 nits, 10 bpc; the other three SDR;
`auto`; the user switched HDR on, no test touches it). SDR content in our own window on the HDR output comes back
exact: 0 pixels beyond ±1, max delta 0, in every `--selftest-capture` run. On this GPU SDR white arrives as the half
just below 264 / 80 (3.2988). The tone map counts anything up to 2^-10 above white as SDR content too, so a GPU that
rounds to the nearest half (3.3008) also stays on the fast path. `--measure`, 10 fresh processes each, same desktop,
before (07a93da) and after the fixes of issues #32 and #33 (`docs/FRICTION.md` P6-3 to P6-7):

| Measure | Budget | Before | After |
| --- | --- | --- | --- |
| HDR output tone map, every capture after the warm-up (40) | | 2.9 / 37.3 / 45.2 ms (min / median / max) | 2.2 / 2.6 / 3.2 ms |
| Hotkey to overlay on screen | 100 ms | 95.5 ms (75.5-104.9) | 77.2 ms (69.3-89.6) |
| Capture, whole desktop | | 73.4 ms | 46.3 ms |
| After one capture, private working set / private bytes | 130 MB | 145.9 / 240.9 MB | 121.6 / 205.1 MB |
| Idle, private working set / private bytes | 60 / 150 MB | 87.2 / 172.7 MB | 53.1 / 135.7 MB |

The gate (`tools/gate.ps1`, 5 runs, 60 s idle) passes with HDR on: hotkey to overlay 75.4 ms, editor 30.9 ms, cold
start 261 ms, after one capture 121.2 MB, idle 49.9 / 128.6 MB, UI block during output 7.8 ms. The tone map was slow
because of tiered compilation, not because of the content (P6-3): the per-pixel loop called a method that the
runtime was still call-counting or profiling, from 15 threads at once. Tone mapping a synthetic 3840x2160 float16
frame now takes 1.8-2.2 ms for SDR content and 3.3-3.8 ms with 30 % highlights. A realistic desktop frame (white page,
text, a small HDR video) takes 2.4 ms from a cold process (first run 5 ms), 9.9 ms single-threaded and 6.7 ms each
for four concurrent conversions. The highlight path now handles 0 pixels on a normal desktop (it was 10 before the
white margin).

## Adding a tool / annotation kind

A tool that only edits existing kinds (a new way to draw a rectangle) is one class implementing `IEditorTool` in
`src/Shotgun.Tools/` plus one `tools.Register(...)` line in `AppHost.Compose`. A new annotation kind touches exactly
these files, and the compiler names every one you miss:

1. `src/Shotgun.Core/Editor/Annotations.cs`: a `sealed record` deriving from `Annotation` (or from `BoxAnnotation` /
   `SegmentAnnotation` for rectangle- or segment-shaped kinds, which bring bounds, handles, resize and move). The
   abstract members are its geometry: `Kind`, `StyleUse`, `Translate`, `Bounds`, `HitTest`, `HandlePoints`, `Resize`,
   `Footprint` (every pixel its painter can touch), and `Accept`. Add a `Visit` overload for it to
   `IAnnotationVisitor<T>` in the same file.
2. `src/Shotgun.Rendering/AnnotationPainter.cs`: the new `Visit` method draws it (the build fails until it exists).
3. `src/Shotgun.Tools/`: the tool that creates it (`IEditorTool`; implement `IToolGesture.Restyle` so a colour or
   stroke pick during the drag applies to it).
4. `src/Shotgun.App/AppHost.cs`, `Compose`: `tools.Register(new YourTool())`.
5. Tests: add the kind to `KindNames` / `Make` in `tests/Shotgun.Rendering.Tests/AnnotationRenderingTests.cs` (a
   golden image, and the region == full render and footprint tests pick it up), a tool test in
   `tests/Shotgun.Tools.Tests/ToolTests.cs`, and a line in `EditorDriver.DrawEverything` so `--selftest` and
   `--selftest-wysiwyg` draw it (and in `OnScreenSelfTest`'s `DrawEverything` for `--selftest-onscreen`).

## Known gaps

- DXGI on a still desktop: Desktop Duplication only gets a frame when DWM presents the output, and DWM presents only
  what changes. A duplication created for the capture (nothing is kept between captures, P4-7) therefore gets no image
  while nothing on that output moves, and the output falls back to GDI after 100 ms. For SDR outputs `auto` uses GDI
  anyway. For an **HDR** output the fallback is Windows' own clipped SDR conversion instead of the tone-mapped image.
  Keeping the duplication alive for HDR outputs would fix it, at the memory cost measured in P4-7; that is a decision
  for later (issue #34). In practice it is rare: with one output in HDR, 51 of 51 real `auto` captures on a normal
  desktop got a DXGI frame for it. `--selftest-capture` keeps its own test window presenting (unchanged pixels) so it
  measures what it should (`docs/FRICTION.md` P5-9). The gate pins `--capture-backend gdi` for every budget, so its
  result does not depend on whether the desktop moved; with an HDR output it reports a few `auto` runs and how many of
  their captures fell back, without failing on them (P13).
- Annotating on the screen: annotation sizes follow one DPI per capture (the region's monitor, or where the first
  annotation is drawn), as in the editor window; on a region spanning a 100 % and a 150 % monitor a stroke has the same
  pixel width on both. The magnifier shows the frozen frame without annotations. While the Region tool is active its
  handles and size label sit on the region's edge; any other tool shows the region unobstructed. The toolbar only
  uses the top and bottom of a monitor: a region that covers both (a whole monitor) stays partly under it. The
  on-screen editor's own code is not warmed at startup (the overlay, renderer and tools are), so the first on-screen
  capture of a process shows its toolbar a few ms later than the next ones.
- High-contrast themes are not supported: the editor, toolbar, overlay, toasts and Settings use their own colours and
  do not switch to the system's high-contrast palette. (Icon-only controls do have accessible names, and colours can
  be picked from the keyboard.)

## Layout

```
Shotgun.slnx, Directory.Build.props, Directory.Packages.props, global.json, .editorconfig
src/Shotgun.Core/              net10.0, no Windows/Avalonia: seams (ICaptureSource, IEditorTool, IOutputDestination),
                               CapturePipeline + OutputStage + EditorSession (canvas, incremental tiles), the editor
                               model (annotations, DocumentState + EditHistory, EditorController, text editing,
                               hit testing / handles), settings + JSON source-gen + store, geometry, PixelBuffer,
                               TestPattern, IFileSystem / IClock, file name patterns and sanitizing, the Spooler
                               (spool and move, retries, recovery), shortcut recorder, logging facade
src/Shotgun.Rendering/         SkiaSharp + HarfBuzzSharp only: SkiaImageRenderer (the one renderer for screen and
                               export, tiled), TextEngine (shaping, font fallback), PngEncoder / PngDecoder
src/Shotgun.Tools/             net10.0, Core only: the eleven editor tools (seam 2), registered in AppHost.Compose
src/Shotgun.Platform.Windows/  CsWin32: monitors/DPI, GDI and DXGI capture (vtable COM calls), HDR detection, display
                               change watcher, window snap, hotkey window, clipboard and the
                               clipboard thread, DWM, single instance, Run key registration, rolling file log, cursor,
                               memory counters, Explorer launcher
src/Shotgun.App/               Shotgun.exe: AppHost (composition root), tray, overlay, editor window / view / toolbar,
                               the on-screen editor (OnScreenEditor: the same controller, tools, key map and chrome
                               painter on the overlay, with the toolbar's placement),
                               Settings, toast, destinations (clipboard, spool-backed folder, fake target), harness
                               (--selftest, --selftest-dpi, --selftest-wysiwyg, --selftest-onscreen, --selftest-output, --selftest-settings,
                               --selftest-capture,
                               --bench-editor, --measure, --synthetic-frame)
tests/Shotgun.Core.Tests/      pipeline order and encode-once, settings round-trip and corruption, geometry, IO,
                               file name patterns, the spool state machine, the shortcut recorder, the editor model
tests/Shotgun.Rendering.Tests/ golden images per annotation type (synthetic), region == full render, footprints,
                               pixelate, text, PNG round trip, flattening on white
tests/Shotgun.Tools.Tests/     the tools through the real controller and renderer
tests/Shotgun.App.Tests/       App and Platform logic with no window: command line, Explorer reveal, snap filter, the
                               display-output cache, editor and Settings placement, the file name counter
tools/                         build.ps1, with-lock.ps1 (+ test-with-lock.ps1), gate.ps1
docs/                          V1.md (spec), SETTINGS.md, BACKLOG.md, budgets.json, FRICTION.md: for developers
docs/user/                     the user documentation (MkDocs Material: mkdocs.yml, docs-theme/, requirements-docs.txt);
                               its pictures in docs/user/images/ are generated (--docs-shots)
site/                          the landing page (index.html, styles.css, site.js), stage.ps1 and preview.ps1
.github/workflows/pages.yml    publishes site/ at the root and the docs under /docs/
```

Dependency direction: Core has no dependencies; Rendering, Tools and Platform.Windows depend on Core only; App
composes all four. Core knows the annotation kinds (the model) but never a concrete tool. The pipeline is fixed
(capture, optional editor, encode once, destinations with the clipboard before the folder); features plug into one
of the three seams in `AppHost.Compose`.
