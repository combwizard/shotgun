# Measurements

Timings, memory and pixel comparisons, with the budgets `tools\gate.ps1` enforces. How to run them is in
[Testing](TESTING.md).

## The gate

Measured 2026-11-10 with mixed DPI (one monitor at 150 %, the others at 100 %). Self-contained exe, 5 fresh processes, medians; budgets from `docs/budgets.json`. Every run includes the full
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

## Settings

These figures are for the main window, from `--measure-settings` in the same gate run, with the window never activated.
The budgets are about 1.3 times the worst of ten runs at the switch-over (2026-11-11, `docs/FRICTION.md` P12-10).

| Measure | Budget | Switch-over (worst of 10) |
| --- | --- | --- |
| Open: the call to the first frame on screen | 105 ms | 80.8 ms |
| Reopen (the second open in the same process) | 55 ms | 42.0 ms |
| Slowest first visit to a screen (Output) | 60 ms | 44.3 ms |
| Memory kept 5 s after closing, private working set / private bytes | 35 / 40 MB | 26.9 / 28.8 MB |

No closed window survives a full collection, and nothing of it is built before it opens (0 screen factory calls in
the idle run). With an HDR output on a desktop where nothing moves, a capture waits 100 ms for a DXGI image and then
falls back ([Known gaps](ARCHITECTURE.md#known-gaps)): the gate's hotkey-to-overlay median was 181-186 ms that night for this build and for the one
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

## Editor updates

These are medians from `--bench-editor` on the primary monitor, where a "frame" is one vsync (6.9 ms). The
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

## Screen against export

`--selftest-wysiwyg --synthetic-frame`: 0 differing pixels on a 100 % and a 150 % monitor,
full image (300,124 compared pixels each) and crop (249,084 each). Excluded: the DWM border ring, 2,276 pixels, all
identical at 100 % and all tinted by DWM at 150 %.

## Annotating on the screen

Measured with `--selftest-onscreen` on the real desktop, in 4 runs of 5 captures, with all monitors at 100 % that
evening. Hotkey to overlay took 62-91 ms (the same path as the editor window's 73 ms gate median); hotkey to toolbar
visible 69-99 ms, about 8-15 ms after the overlay, which it never delays; region confirmed to shown with its handles
8-29 ms (the tools are usable throughout: the toolbar is up from the hotkey). 0 differing pixels between the overlay
and the export: 342,000 pixels (a region resized and moved after annotating, 12 annotations) and 180,000 (a region
across two monitors), every run, no pixel excluded. While editing, the frozen frame and the overlay slices are held as
while selecting (private working set about 158 MB on the real desktop), plus 256 KB per tile an annotation touches (7
tiles, 1.8 MB, for the tour's 12 annotations); 5 s after the capture the private working set is 111 MB (budget 130).

## GDI capture

GDI, as tuned in phase 1: each monitor is captured on its own thread;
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
[`docs/FRICTION.md`](FRICTION.md).

## GDI against DXGI Desktop Duplication

Measured in phase 4 (V1.md 2.4) on a multi-monitor desktop with mixed DPI, all outputs SDR.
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
still desktop no image comes at all (phase 5; see [Known gaps](ARCHITECTURE.md#known-gaps)).

The "driver keeps memory" above was the driver holding the released staging texture's memory after the device was
gone. Releasing the device with `ClearState`, `Flush` and `IDXGIDevice3::Trim` first frees it (3-11 ms, off the
hotkey path; `docs/FRICTION.md` P6-7). Re-measured with one output in HDR (`--compare-backends gdi,dxgi`, 4 runs each,
medians), DXGI for every output is now within budget: hotkey to overlay 81.9 ms vs GDI 87.0 ms, capture 54.8 vs
61.7 ms, after one capture 121.5 vs 117.1 MB, idle 49.9 vs 47.6 MB. `auto` still uses GDI for SDR outputs; switching
needs the full A/B of the decision rule (V1.md 2.4).

## HDR

Measured with `auto`, with one output in HDR (SDR white 264 nits) and the others SDR. The user switched HDR on; no
test touches it. SDR content in our own window on the HDR output comes back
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
