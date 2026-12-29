# Testing

The flags for automated runs, the self-tests and the unit tests. Building is in [Build from source](user/building.md),
the flags meant for users in [Command line](user/command-line.md).

## Command-line flags

| Flag | Purpose |
| --- | --- |
| `--profile-dir DIR` | Isolated profile: settings, logs, spool and saved images all under `DIR`. **Required** for every automated mode (the app refuses to start without it). Also scopes the single-instance mutex, so a test never signals a real running Shotgun. |
| `--exit-after N` | Hard exit after N seconds (automated modes default to 120). |
| `--capture` | Start a capture after the startup warm-up, as if the hotkey was pressed. |
| `--selftest` | Unattended end-to-end flow including one of every annotation tool, exit 0 on success. |
| `--selftest-dpi` | The seven mixed-DPI checks. Exit 0 = all pass on a mixed-DPI layout; 3 = all pass but no monitor is above 100 % (not verified); 1 = a check failed. `--shots-dir DIR` also saves `dpi_*.png` evidence (real desktop content: keep it local; `screenshots/` is gitignored). |
| `--selftest-wysiwyg` | Editor on screen vs exported PNG, every annotation type, on the 100 % primary and the high-DPI monitor. Exit codes as for `--selftest-dpi`. `--shots-dir DIR` saves the screen grabs and exports, plus `ui_*.png` views of the toolbar and chrome (screen grabs: keep those local). |
| `--selftest-onscreen` | Annotating on the screen (V1.md 1.4.1) through the app's own handlers: toolbar placement on every monitor, every tool, region adjustments, the discard question, capture triggers, and overlay vs exported PNG. Exit codes as for `--selftest-dpi`; `--shots-dir DIR` saves the screen grabs and exports. |
| `--synthetic-frame` | Capture a deterministic test pattern instead of the desktop (`TestPattern` in Core). Everything downstream runs unchanged; runs are reproducible and their evidence images are safe to commit. |
| `--bench-editor FILE` | Opens the editor on synthetic 800x500 and 3840x2160 captures and times preview / commit / undo updates and a full render; writes JSON. Visible: run it under the lock. |
| `--measure FILE` | Runs `--selftest` in N fresh processes (`--runs N`, default 5) plus one idle process (`--idle-seconds S`, default 60), each with its own isolated profile under `--profile-dir`, and writes statistics to `FILE`. A `--capture-backend` given to it is passed on to the children. With `--compare-backends gdi,dxgi` it is an interleaved A/B instead: N rounds of one child per backend (order alternating), then one idle child per backend, statistics per backend. |
| `--force-theme light\|dark` | In-app theme override; no system setting is touched. |
| `--open-settings [screen[#key]]` | Open Settings at startup, on the last screen or on the one named, scrolled to a row or section with its card flashed and its control focused (`general`, `capture#capture.hotkey`, `editor#defaults`); an unknown screen or key opens the first screen and logs a warning. `--on-monitor DISPLAYn\|index` picks the monitor. |
| `--selftest-output` | The output pipeline checks. `--real-unc` also tries one real, unresolvable share (`\\shotgun-test.invalid\share`) once. |
| `--selftest-settings` | Settings (`docs/SETTINGS.md` 2, 4, 6) driven through its own handlers. `--shots-dir DIR` writes every screen in both themes, rendered from the window itself (synthetic content and the test profile). |
| `--selftest-theme` | The look of `docs/SETTINGS.md` section 5, in-process: Fluent switches, sliders, accent buttons and the focus ring use the Shotgun accent (not the Windows one) in both themes, the toolbar and toast are solid on the `Overlay` and `Line2` tokens, every text token reaches 4.5:1 for every accent candidate, toasts honour reduced motion. `--shots-dir DIR` writes the accent sample sheets (`accent_<name>_<theme>.png`, `contact_<theme>.png`): rendered off screen from generated content, no desktop. |
| `--docs-shots DIR` | The pictures of the website and the user docs (`docs/user/images/`), written to `DIR`: the app's own views over a generated desktop, both themes, rendered off screen. Exit 0 when every file was written. `tools\docs-shots.ps1` runs it. |
| `--accent orange\|violet\|pink\|blue` | Another accent candidate, in-app, for automated runs only (sample runs; nothing is saved). |
| `--fake-target ok\|slow\|unreachable\|failing` | The save folder behaves like a healthy, slow (3 s writes), hung or failing share; for trying the spool by hand. Needs `--profile-dir`. |
| `--capture-backend gdi\|dxgi\|auto` | Capture backend (V1.md 2.4). `auto` (the default) uses DXGI Desktop Duplication for HDR outputs and the measured faster backend for SDR outputs; `gdi` and `dxgi` force one backend for every output (DXGI still falls back to GDI per output when duplication fails). |
| `--selftest-capture` | GDI vs DXGI on the same static content, per-output timing, access-lost recovery, HDR state and tone-mapping cost. |
| `--selftest-faults` | Injected failures and edge cases through the app's own code paths. |
| `--debug-log-titles` | Allow window titles in the log (off by default). |

### Internal flags

Internal flags used by `--measure`, `--selftest-output` and `--selftest-faults` for their children: `--child-result
FILE`, `--post-wait S`, `--idle-measure S`, `--measure-note TEXT`, `--selftest-spool-recovery`, `--selftest-quit-flush`,
`--selftest-session-end parked|overlay|editor` (Windows shutting down, asked of its own windows only),
`--selftest-settings-startup` (started on a seeded settings.json: the start-up toast and what is saved),
`--measure-settings` (the main window's `settings_open_ms`, `settings_reopen_ms`, `settings_slowest_first_visit_ms` and
`settings_retained_private_ws_mb` / `_bytes_mb`, run by `--measure` after the self-test runs). With
`--capture-backend gdi` and an HDR output, `--measure` also runs a few `--selftest` children with `auto` and records
them under `auto_pass` (report only).
Unknown flags and out-of-range numbers make the app exit with code 2 instead of starting.

### Comparison switches

Comparison switches (environment, honoured only by automated runs: `--selftest*`, `--measure` and its children; a
normal start ignores them): `SHOTGUN_CAPTURE_MODE=serial|single`, `SHOTGUN_CAPTURE_BANDS=N` (GDI);
`SHOTGUN_SDR_BACKEND=gdi|dxgi` (what `auto` uses for SDR outputs), `SHOTGUN_DXGI_KEEP=nothing|device|duplication`,
`SHOTGUN_DXGI_FIRST_FRAME_MS=N` (DXGI).

## Running the self-tests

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

### The desktop lock

`with-lock.ps1` takes `.desktop.lock` atomically (waits, treats locks older than 6 minutes as stale and takes a stale
one over by an atomic rename, so only one waiter wins; heartbeats during long runs), refuses to run without
`--exit-after`, adds and afterwards deletes an isolated
`--profile-dir` under `.test-profiles\` unless you pass one, passes each argument verbatim, kills only the PID it
started on timeout, and releases the lock in `finally`. Put the app's flags last and do not insert a bare `--`.

### --docs-shots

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

### --selftest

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

### --selftest-output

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

### --selftest-settings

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

### --selftest-capture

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

### The Run key

Launch at sign-in writes the HKCU Run key only for the real profile; any run with `--profile-dir` keeps the value in
a file inside the profile instead, and every automated run reads the real Run key before and after and fails if it
changed.

### --selftest-wysiwyg

`--selftest-wysiwyg` opens the editor 1:1 on a 720x420 selection on the 100 % primary and on the 150 % monitor,
draws one of every annotation type through the tools, reads the editor's own client area back from the composed
desktop (toolbar cloaked: its shadow falls on the image) and compares it with the exported PNG, then crops and
compares again. It must find 0 differing pixels with DWM corner rounding off on our window, ring excluded (this
decides the exit code); the as-shipped rounded pass (ring and corner squares excluded) is logged for information:
DWM's rounded-window composition touches a stray pixel outside our bitmap now and then (`docs/FRICTION.md` P2-11,
P5-16).

### --selftest-onscreen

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

### --selftest-faults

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

## Unit tests

Core (pipeline, settings, geometry, IO, file name patterns and sanitizing with hostile input,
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
