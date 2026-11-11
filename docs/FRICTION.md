# FRICTION.md: Shotgun v1

Log of every build error, API mismatch, doc gap and runtime surprise, in order, per phase. Same format as
the Avalonia spike's friction log (not kept in the repo). Entries are numbered `P<phase>-<n>`; code comments refer to these numbers.

Tags: **STALE-KNOWLEDGE** (my memory of the API was wrong or out of date), **MISSING-DOCS** (docs absent,
incomplete or misleading, including behaviour found only by experiment), **MY-MISTAKE** (the API was fine, I got it
wrong, including tooling slips). `—` marks findings that are not friction but worth keeping (measurements, design).

## Phase 1: foundation (2026-11-09)

Stack: .NET SDK 10.0.401, Avalonia 12.1.6, SkiaSharp 3.119.4, CsWin32 0.3.369, xUnit v3 4.0.3.
Method: port from the Avalonia spike (known-good against Avalonia 12.1.6); new APIs checked against the shipped
XML docs first (SkiaSharp 3.119.4 has no XML docs for net10.0, so the net10.0-android copy was read instead).

### Build rounds

| # | Tag | Errors | What | Iterations |
| --- | --- | --- | --- | --- |
| P1-1 | MY-MISTAKE (prevented) | 0 | The new root `Directory.Build.props` / `Directory.Packages.props` would also apply to the Avalonia spike's project (MSBuild walks up the tree): central package management would have broken the read-only spike's inline versions. Both files skipped any project under the spike's directory; verified with `dotnet msbuild -getProperty` (evaluation only, nothing written). The skip was removed when the bake-off left the repo. | 0 |
| P1-2 | MY-MISTAKE | 4 | Core R1 at `AnalysisLevel=latest-recommended`: CA1720 (parameter `pointer` "contains a type name") x3, CA1711 (`WriteNew`: "New" suffix). Renamed to `sample`, `WriteUnique`. | 1 |
| P1-3 | STALE-KNOWLEDGE | 1 | SkiaSharp 3.119.4: `SKCodec.GetPixels(SKImageInfo, IntPtr, int rowBytes)` does not exist; the third parameter is `SKCodecOptions`. Row bytes come from the `SKImageInfo`. | 1 |
| P1-4 | MY-MISTAKE | 1 | NETSDK1135: `SupportedOSPlatformVersion` 10.0.17763 is higher than the `TargetPlatformVersion` (7.0) of plain `net10.0-windows`. Removed it and used the spike's documented `OperatingSystem.IsWindowsVersionAtLeast(10)` guard for `GetDpiForMonitor` (CA1416). The spike's FRICTION R4/R5 had both facts. | 1 |
| P1-5 | STALE-KNOWLEDGE | 3 | CsWin32 0.3.369: `HWND.Value` is `void*`, so returning it as `nint` needs a cast. The spike's code had the casts; I dropped them while rewriting. | 1 |
| P1-6 | MY-MISTAKE | 1 | `_ = PInvoke.GetWindowThreadProcessId(...)` inside `EnumWindows((hwnd, _) => ...)`: `_` was the lambda's LPARAM parameter, not a discard, so it was an assignment of `uint` to `LPARAM`. | 1 |
| P1-7 | MY-MISTAKE | 2 | CA2201: `OutOfMemoryException` is reserved by the runtime; GlobalAlloc failures now throw `InvalidOperationException` with the size. | 1 |
| P1-8 | — (unexplained) | 1 | CS1061: `string.ReplaceLineEnds(string)` "not found" in Shotgun.Platform.Windows (net10.0-windows), although it has existed since .NET 6. Not investigated further; replaced by two `Replace` calls. | 1 |
| P1-9 | mixed | 95 | First whole-solution build. MY-MISTAKE: CA1707 (underscores in member names) x77 on xUnit test names (the recommended analyzer set applies to test projects too; now `tests/.editorconfig` turns CA1707 off with a reason), a missing `using` (2), CA1001 (`AppHost` owns disposables, so it is now `IDisposable`), CA1859 (interface-typed local; suppressed inline because the HDR phase adds a second backend). STALE-KNOWLEDGE: xUnit v3's analyzer xUnit1051 wants `TestContext.Current.CancellationToken` passed to every call that takes a token (x13). | 1 |
| P1-10 | STALE-KNOWLEDGE | 1 | `dotnet test`: "Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK". xUnit v3 4.x runs on Microsoft.Testing.Platform (MTP) only; the .NET 10 SDK needs `global.json` `"test": { "runner": "Microsoft.Testing.Platform" }`, and the command is `dotnet test --solution X` / `--project X`. `xunit.runner.visualstudio` and `Microsoft.NET.Test.Sdk` were dropped. | 1 |
| P1-11 | MISSING-DOCS | 1 test | System.Text.Json source generation with `init` accessors: a member missing from the JSON is set to `default(T)` instead of keeping the property initializer (`"output": { "copyToClipboard": false }` turned `saveToFolder` false). The generator builds init-only properties through an object initializer that sets all of them. Settings records now use `set` (immutability by convention, `with` still works). | 1 |
| P1-12 | STALE-KNOWLEDGE | 1 test | System.Text.Json's default encoder escapes `+` and non-ASCII: the hotkey was written as `"Ctrl+PrtScn"`. settings.json is a local, never-HTML file, so it is written with `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` (a second context built from the generated options). A static initializer for that context hit CS8602 (partial-class init order), so it is lazy. | 2 |
| P1-13 | MY-MISTAKE | 1 | IL2026 at the self-contained publish (trimming): `JsonArray.Add<T>(int)` is trim-unsafe. The trim analyzer only ran at publish, so `EnableTrimAnalyzer` is now on for every App build: trim issues fail `dotnet build`. | 1 |
| P1-14 | MY-MISTAKE (tooling) | — | `tools/with-lock.ps1`: with `[CmdletBinding()]` PowerShell gives every parameter an implicit position, so the first app argument (`--selftest`) bound to `-LockWaitSec` and the script stopped at binding (no process started, no lock taken). Fixed with `PositionalBinding = $false`. Found in review before that: a local `$appArgs` list would have silently replaced the `$AppArgs` parameter (PowerShell variable names are case-insensitive). Also verified: under `pwsh -File`, a bare `--` before app arguments is rejected, so the script documents "no `--`". | 1 |

### Runtime (found by running; no compile error)

| # | Tag | What | Iterations |
| --- | --- | --- | --- |
| P1-15 | MISSING-DOCS | Idle commit was bimodal: 125 MB in most 20-60 s idle runs, 174-175 MB in two (gate budget 150 MB; the spike reported the same bimodality). The spike's warm-up showed the four overlays at full monitor size, committing ~250 MB of swap chains that parking then had to give back, and the driver sometimes kept ~50 MB. Parking itself was verified to work every time (both composition batches rendered, windows at the 32x39 minimum). Fix: the warm-up never creates full-size swap chains; it renders on small windows with 1x1 slices. Idle is now 108-111 MB in every run and the warm-up takes 60-75 ms instead of 125-340 ms; every later capture grows the windows from parked size anyway, so latency did not change. | 6 idle runs + 2 experiments |
| P1-16 | MY-MISTAKE | Quitting raced the pipeline: `CancelCurrent()` called `Cancel()` on a `CancellationTokenSource` already disposed by the run's continuation (an ObjectDisposedException, logged and harmless). The source is now cleared atomically before it is disposed, and a late cancel is ignored. | 1 |
| P1-17 | — | Parallel per-monitor BitBlt, first version: each thread BitBlt'ed into its own DIB, then copied the tile into the frame with alpha forced to 255. The copy cost 5-12 ms per thread (page faults on fresh memory). Now the frame is one pagefile-backed section and every thread creates its own DIB section over that same section with the full-frame stride (`CreateDIBSection(..., hSection, 0)`), so each BitBlt writes straight into its monitor's place: no per-monitor buffer and no copy. Alpha is fixed in place per tile (AVX2). | 1 |
| P1-18 | — | Capture mode comparison (self-contained R2R build, all monitors 100 %, 3 runs each, first capture / overlay on screen): **parallel 58-64 / 95-98 ms**, serial per monitor 101-102 / 139 ms, one BitBlt of the whole virtual screen (the spike's method) 87-99 / 125-139 ms. Per-monitor BitBlts only partly overlap (DWM read-back is partly serialized: a 1920x1080 tile takes as long as the 3440x1440 one when they run together), but parallel still beats a single BitBlt by ~30 ms here. On this day the single BitBlt was slower than the spike's 55-65 ms, so absolute numbers drift with machine state. | 9 runs |
| P1-19 | MY-MISTAKE | Confirm to editor was 57 ms (budget 50; spike 35). 19 ms passed before the editor was even shown: the selection's `TaskCompletionSource` used `RunContinuationsAsynchronously` (a dispatcher round trip the spike's synchronous handler never paid) and parking the four overlays (four resizes) ran before the editor. Now the continuation runs inline and parking is posted at background priority after the overlays are cloaked. Result: 30-37 ms. | 1 |
| P1-20 | MY-MISTAKE | After P1-15 the first hover frame took 45-51 ms (the spike's worst was 7.7 ms). On 32x39 px warm-up windows the magnifier, its blurred shadow and the readout pill were drawn off-window, so their GPU shaders compiled on the user's first real hover. The warm-up windows are now 360x360 px with the cursor near their top-left. Worst hover frame is 8-12 ms. | 1 |
| P1-21 | MISSING-DOCS | `--selftest-dpi` cases 5 and 7 failed (77,686 of 216,576 editor pixels differ; the Settings hover snapped to another window): in automated runs the editor and Settings are shown without activation (the harness must never take focus), and Windows keeps a non-activated window below the user's foreground window. `SetWindowPos(HWND_TOP, SWP_NOACTIVATE)` had no effect. Interactive captures are unaffected (WM_HOTKEY grants foreground rights and the editor is activated). Harness processes now create their editor and Settings windows topmost (set once, never toggled, given spike FRICTION #11). The checks then pass with 0 differing pixels. | 3 runs |
| P1-22 | MY-MISTAKE | Interactive captures were ~25 ms slower than automated ones (overlays shown at 108 vs ~80 ms): all four overlay windows were shown activated, one after another, before the first frame. Now they are shown without activation and only the cursor's monitor is activated, once, after the overlay is on screen. | 1 |
| P1-23 | MY-MISTAKE (tooling) | Edit-script slips: PowerShell flattens `@(@(a, b))` to `@(a, b)`, so a one-pair replace loop matched single characters and changed nothing (3 compile errors followed). Also a measurement parser read with-lock output that goes to `Write-Host` (not the pipeline) and re-read an old log; the 9 runs were re-parsed from their kept profiles. Multi-line edits now use the editor tool, and all script runs dump to profiles that are parsed afterwards. | 2 |
| P1-24 | — | A gate run gave hotkey to overlay 98.4 ms (earlier 89.8 ms): single runs on a live desktop swing by about as much as the margin. An interleaved A/B (4 runs per cell; first capture of a process, overlay on screen): showing the four overlay windows DWM-cloaked and empty **during** the capture beat showing them after it, 95.9 vs 101.9-109.0 ms median; warm-up size (tiny vs 360 px) made no difference. DWM does not compose cloaked windows, so they are neither visible nor in the frame; `--selftest` now checks that the frozen frame is real desktop content (hundreds of distinct colours), not our black windows. | 16 runs |
| P1-25 | — | GDI capture tiles, interleaved A/B (4 runs each): whole monitors on 4 threads: first capture 71.3 ms, overlay 99.2 ms. Every monitor in 2 bands (8 threads): 66.8 / 92.4 ms. **Only monitors above 4 MP (the 3440x1440 primary) in 2 bands, 5 threads: 62.2 / 89.2 ms; later captures 56.8 ms.** 3 bands everywhere (12 threads): 93.0 / 117.4 ms. The slowest tile sets the pace, and too many concurrent read-backs contend. Default: 2 bands above 4 MP (`SHOTGUN_CAPTURE_BANDS` overrides for comparisons). | 24 runs |
| P1-26 | MY-MISTAKE | `--selftest-dpi` case 7 failed after P1-24: the snap border read #005EA6 instead of the accent #0078D4 (22 % darker), the harness's topmost Settings window's DWM shadow lying over our overlay. A re-shown window keeps its old z-order slot; the old flow had re-asserted HWND_TOPMOST only by accident (the un-park SetWindowPos). Any always-on-top window opened since the last capture would have covered the overlay for real users too. Overlays now go to the top of the topmost band on every show. | 2 runs |
| P1-27 | — (environment) | For most of this phase every monitor reported 96 DPI (an independent PerMonitorV2 query agreed): the mixed-DPI layout the checks need (a monitor above 100 %) was not present, and automated runs never change system DPI. `--selftest-dpi` then ran every check on DISPLAY1 at 100 % (32/32) and exited 3 ("precondition not met"), never a false 0. When DISPLAY1 was set back to 150 %, every DPI run and the gate were repeated on the real layout (P1-28 to P1-30 came out of that): 32/32, exit 0. | — |
| P1-28 | — | On the mixed layout the gate failed hotkey to overlay (97.8 ms) although frames rendered at 83 ms: the render thread's "all overlays rendered" callback was posted to the UI thread before uncloaking, and that hop cost up to ~10 ms when the UI thread was busy. Cloaking is a DWM attribute, not thread-affine, so the render thread now uncloaks directly (under a lock shared with `End()`, so a cancelled capture can never be uncloaked) and `DwmFlush` is timed on a worker. | 3 runs |
| P1-29 | MISSING-DOCS | Instrumenting the UI thread during the capture showed one `Show()` of a hidden overlay window blocking 42-52 ms in every run while the capture threads' screen BitBlts were in flight (the other three shows took 2-6 ms), apparently waiting on the same window-manager lock. Parked overlays are now never hidden: they stay shown, cloaked, tiny and at -32000,-32000 (no input can reach them), and a capture only moves them back. UI work during the capture fell from 64-79 ms to 8 ms; first overlay median 85.4 ms (A/B, 4 runs each). A side effect: a moved window gets a real WM_DPICHANGED, so the hidden-window DPI bounce (spike FRICTION #16) no longer triggers on this path. | 8 runs |
| P1-30 | — | Rejected: drawing each monitor's slice into its cloaked window as soon as its tile was captured, to overlap the GPU texture upload with the remaining BitBlts. It made things worse (frames rendered at 88 vs 78 ms, A/B 4 runs each): the uploads compete with DWM's read-back. Removed. | 8 runs |

### Totals (phase 1)

- **Iterations to first clean build:** Core 2, Rendering 2, Platform.Windows 3; the first whole-solution build (App + tests) failed on analyzers (P1-9) and the second was clean. The App's XAML compiled first time.
- **Compile-error rounds:** 10 (Core R1, Rendering R1, Platform R1, Platform R2, solution R1, the STJ context CS8602, the flattened edit script, publish IL2026, a CA1826 in a late unit test, plus the with-lock binding failure as a tooling round).
- **Stale-knowledge count:** 5 (SKCodec.GetPixels signature, CsWin32 `HWND.Value` is `void*`, xUnit1051, xUnit v3 on MTP vs .NET 10 `dotnet test`, STJ escaping of `+`).
- **Missing-docs count:** 4 (STJ source-gen init-only defaults, bimodal idle commit after full-size warm-up, non-activated windows cannot rise above the foreground window, `Show()` blocking during screen BitBlts) plus 1 unexplained (`ReplaceLineEnds`).
- **My-mistake count:** 14 (P1-1, -2, -4, -6, -7, -9, -13, -14, -16, -19, -20, -22, -23, -26).
- **Runtime fix rounds:** 11 (P1-15, -16, -17, -19, -20, -21, -22, -24, -26, -28, -29), each found by `--selftest`, `--selftest-dpi`, the gate or the logs, never by a person looking at the screen.
- **Fallbacks to raw Win32 for UI:** none. Win32 (CsWin32) is used for capture, monitors and DPI, window snap, the hotkey message window, the clipboard, DWM attributes, our own window placement, the single-instance event and memory counters.


## Phase 2: editor (2026-11-09)

Stack unchanged (.NET SDK 10.0.401, Avalonia 12.1.6, SkiaSharp 3.119.4), plus HarfBuzzSharp 8.3.1.3 used directly
(the version Avalonia.HarfBuzz already pins). Method: annotation model, document, history and controller in Core;
tools in a new Core-only project `Shotgun.Tools`; every SkiaSharp / HarfBuzz / Avalonia API checked against a scratch
probe program or reflection before use. New APIs were probed in a throwaway console project outside the repo.

### Build rounds

| # | Tag | Errors | What | Iterations |
| --- | --- | --- | --- | --- |
| P2-1 | MY-MISTAKE | 7 | CA1716: `ISegmentAnnotation.End` and then `To` are Visual Basic keywords (interface members and their parameters are checked); CA1720: a parameter named `pointer` "contains a type name" (the same rule as P1-2). The segment ends are now `Tail` / `Tip`, the parameter `sample`. | 3 |
| P2-2 | MY-MISTAKE (tooling) | 21 | The file-writing tooling turned `\uXXXX` escapes into the raw characters: a C# `' '` char literal became a raw LINE SEPARATOR, which C# treats as a line break (CS1010 cascade); raw zero-width joiners ended up invisible in test strings. Separately, the shell collapsed `\\` to `\` inside heredocs and twice failed to parse a heredoc containing Python triple quotes. Now: `(char)0x2028`, escapes restored by script, multi-line edits written as script files. | 2 |
| P2-3 | STALE-KNOWLEDGE | 1 | SkiaSharp 3.119: `SKTypeface.GetTableData(tag)` throws for a table the font lacks (HarfBuzz asks for optional tables), so `TryGetTableData` is required; `SKFont.GetGlyphBounds` does not exist, bounds come from `GetGlyphWidths(glyphs, widths, bounds)`. | 1 |
| P2-4 | STALE-KNOWLEDGE | 1 | xUnit v3: `TheoryData<T>` enumerates `TheoryDataRow<T>`, not `object[]` (CS0021 on `row[0]`). | 1 |
| P2-5 | MY-MISTAKE | 4 | Avalonia `Border` has no `FontFamily` (CS0117; set on the window instead); CA1859 x2 (private helpers returning interfaces); CA1001 on `EditorView`, which owns a per-session `WriteableBitmap` released by `Detach` (suppressed with that reason; making the control `IDisposable` cascaded CA1001 to the window). | 2 |
| P2-6 | MY-MISTAKE | 1 | CS0119 in the harness driver: a method named `Key` hid the `Avalonia.Input.Key` enum inside its own class. | 1 |

### Runtime and design (found by tests, the self-tests or measurement)

| # | Tag | What | Iterations |
| --- | --- | --- | --- |
| P2-7 | MISSING-DOCS | `SKFontManager.MatchFamily("Segoe UI Variable")` returns null; DirectWrite exposes the named families "Segoe UI Variable Text / Display / Small", and Skia draws their named instances (advance of "W" at 24 px: 18.68 at weight 400, 19.32 at 600). HarfBuzzSharp 8.3.1.3 has no API for variation coordinates, so a HarfBuzz face built from the font tables shapes the default instance. Glyph ids, clusters and kerning come from HarfBuzz; each glyph's base advance comes from Skia for the instance it draws (advance = Skia width + HarfBuzz advance - HarfBuzz nominal advance). Faces read individual tables on demand, so a 20 MB CJK fallback font never lands in private memory. Fallback per text element via `MatchCharacter` (Yu Gothic UI for CJK on this machine) and Segoe UI Emoji for emoji sequences; COLR emoji, ZWJ families and skin tones render in colour on the CPU raster backend. | probe |
| P2-8 | MISSING-DOCS | Skia's anti-aliased scan conversion depends on the clip rectangle: the same path drawn with a different clip differs by 1-5 levels at a few pixels (1 pixel after adding an ellipse over a pen stroke, 5 after adding a rectangle). Found by the randomized "region update == full render" unit test (160 edits x 2 scales). Fix: 256-px tiles are the unit of rasterisation; the clip is always exactly one tile, full renders included, so a tile's pixels are a pure function of scene and tile. The test then passes for every edit. | 2 |
| P2-9 | STALE-KNOWLEDGE | Avalonia 12: raising `InputMethod.TextInputMethodClientRequeryRequestedEvent` with a plain `RoutedEventArgs` (fine in 11) throws `InvalidCastException`; the handler adapter casts to `TextInputMethodClientRequeryRequestedEventArgs`. Found by the editor warm-up (logged) and `--selftest-wysiwyg` (the text tool). | 1 |
| P2-10 | MY-MISTAKE | Design bugs found by the tool tests before any GUI run: (a) the crop tool treated every press as "inside the crop" while nothing was cropped, so no crop could ever be drawn; (b) a new arrow started at the previous arrow's tail grabbed that tail's handle (drawing tools now never grab segment tails or pen-stroke box handles, and switching tools clears the selection); (c) committing re-rendered annotations that were value-equal to the preview (the diff now compares values, so a commit changes no pixel and raises no update, which a test asserts). | 3 |
| P2-11 | MISSING-DOCS | WYSIWYG at 150 %: one pixel 11 px from the right edge and 20 px down differed by 1 level, reproducibly, only on dark content. Black probe bands showed no overlay; with DWM corner rounding off on our window (`DWMWCP_DONOTROUND`, a per-window attribute) every image pixel matched except the 1-px DWM border ring (spike FRICTION #27), and at 100 % even the ring matched. DWM's rounded-corner treatment at 150 % reaches further than the visible arc. `--selftest-wysiwyg` now compares twice: with square corners, excluding only the ring (this pass decides the exit code, and has been 0 in every run), and as shipped with rounded corners, also excluding 2-radius corner squares (informational: a later run showed one more stray pixel, delta 1, 7 px from the right edge at 100 %, again only with rounding on). | 6 runs |
| P2-12 | — | 4K editor (3840x2160, fit at 53 %): with the high-quality downscale filter Skia rebuilds the bitmap's mipmaps on every change, so every preview frame took two vsyncs (13.9 ms at 144 Hz) although the UI thread spent 0.3-5 ms; at 100 % zoom the same updates took one (6.9 ms). The view now draws with bilinear while the canvas is changing and switches to high quality 200 ms after the last change. Measured A/B of high / medium / low: only low stays at one vsync. | 4 runs |
| P2-13 | MY-MISTAKE | `SceneDiff.Normalize` merged any two intersecting rectangles into their bounding box, so the four sides of a large outline rectangle (overlapping at the corners) became its whole interior: 6.8 MP re-rendered per preview at 4K instead of 2.4 MP. Merging now requires the union to waste at most 25 %, and the session turns dirty rectangles into runs of whole tiles, each rendered once (unit-tested). | 1 |
| P2-14 | — | Design: a plain multiply with the accent blue made the highlighter an opaque-looking blue box. The marker colour is lightened 35 % towards white before the multiply; dark text under it stays dark (unit-tested). | 1 |
| P2-16 | — | Confirm to editor rose from 39.5 to 42-45.5 ms median over three gates (budget 50, phase 1 40.6). Breakdown from the open log: a blocking gen-2 GC of 4-6 ms inside the open (P2-17), and 5-12 ms re-showing the bigger toolbar (P2-18). After both fixes: no GC during the open, toolbar step 0.2-0.3 ms, confirm to first frame rendered 22-32 ms. | 9 runs |
| P2-17 | MISSING-DOCS | The GC pause came from memory pressure, not from allocation volume: Avalonia's `BitmapMemory` (behind `WriteableBitmap` and the overlay slices) calls `GC.AddMemoryPressure`, and .NET induces a blocking, compacting gen-2 once a few MB of new pressure have accumulated since the last gen-2; whichever allocation crossed the line paid it (first the canvas, then, after the canvas stopped reporting, the editor's `WriteableBitmap`: 5.9 ms pause). `GCLatencyMode.LowLatency` around the open did not stop it (induced collections ignore it; reverted). Fix: buffers that are always disposed deterministically (frozen frame, selection crop, canvas) no longer report pressure (`trackGcPressure: false`), and once the overlay is on screen (the user is choosing, the UI thread idle) a non-blocking background gen-2 is started, so the editor's allocations after confirm stay below the threshold. GC counts during the open are logged (gen0 +0, gen2 +0). | 6 runs |
| P2-18 | MISSING-DOCS | Parking the toolbar (cloaked, off-screen, still shown, like the overlays in P1-29) saved nothing at first: Avalonia hides an owned window together with its owner and clears its `Owner`, so every open re-showed it. The toolbar is now shown unowned in Avalonia's terms and owned at the Win32 level (`GWLP_HWNDPARENT` on our own two windows): it stays above the editor and out of the taskbar, and survives the editor's Hide. CsWin32 0.3.369 cannot generate `SetWindowLongPtr` for an AnyCPU project (`PInvoke001`, it is a 64-bit-only export), so `SetWindowLongPtrW` is declared with `LibraryImport`. Parking also fixed the toolbar's centring on the 150 % monitor (it used to be placed with its 100 % size before the DPI change). | 3 |
| P2-15 | MY-MISTAKE (prevented) | Found in review before running: the self-test's text edit pressed End (end of the current line) where it meant end of text (Down first now), and the view raised `ZoomChanged` from inside `Render`, refreshing the toolbar window during a render pass (now posted to the dispatcher). | 0 |

### Totals (phase 2)

- **Compile-error rounds:** 10 (Core x4: the U+2028 literal, CA1716 `End` + CA1720, CA1716 `To`, a leftover name; Rendering x1;
  App x2; tests x1; harness x1; Platform x1: `SetWindowLongPtr`). No warning reached a published build.
- **Stale-knowledge count:** 3 (SkiaSharp table / glyph-bounds API, xUnit v3 `TheoryDataRow`, Avalonia 12 IME requery args).
- **Missing-docs count:** 5 (Segoe UI Variable named instances vs. HarfBuzz without variations, clip-dependent anti-aliasing in
  Skia raster, DWM corner treatment, Avalonia bitmaps as GC pressure inducing gen-2 collections, Avalonia un-owning and
  hiding owned windows with their owner; plus CsWin32 and `SetWindowLongPtr`).
- **My-mistake count:** 7 (P2-1, -2, -5, -6, -10, -13, -15).
- **Runtime fix rounds:** 9 (P2-8, -9, -10, -11, -12, -13, -16, -17, -18), each found by a unit test, a self-test, the gate
  or the bench, never by a person looking at the screen.
- **Fallbacks to raw Win32 for UI:** two new, both on our own windows only: `WS_EX_NOACTIVATE` on the toolbar
  (`Dwm.SetNoActivate`), so clicking it leaves focus, the IME and the caret in the editor; and Win32 ownership of the
  toolbar by the editor (`Dwm.SetOwner`). Avalonia has a property for neither behaviour.


## Phase 3: output pipeline and settings (2026-11-10)

Stack unchanged (.NET SDK 10.0.401, Avalonia 12.1.6), plus Microsoft.Extensions.TimeProvider.Testing 10.0.0 (tests
only: `FakeTimeProvider` drives the spool's timeout and backoff). Every Avalonia API used for the first time was
checked against the shipped XML docs first (`Classes.Set`, `NativeMenuItem.IsVisible`, `TextTrimming.PathSegmentEllipsis`,
`IStorageProvider.OpenFolderPickerAsync`, `Key.PrintScreen`, `DispatcherPriority`).

### Build rounds

| # | Tag | Errors | What | Iterations |
| --- | --- | --- | --- | --- |
| P3-1 | MY-MISTAKE | 1 | CA1711: a type may not end in `Queue` (`SpoolQueue`). Renamed `Spooler`. | 1 |
| P3-2 | MY-MISTAKE | 2 | Tests: CA1001 (the gated fake file system owned a `ManualResetEventSlim` without being disposable) and CA1859 (an `IReadOnlyList` property that is always a `List`). | 1 |
| P3-3 | STALE-KNOWLEDGE | 1 | CS0618: `TextBox.Watermark` is obsolete in Avalonia 12 ("Use PlaceholderText instead"), in code and in XAML. | 1 |
| P3-4 | MY-MISTAKE | 5 | CS0104: `Path` is ambiguous in a file that imports `Avalonia.Controls.Shapes` (for `Ellipse`); aliased `Path = System.IO.Path`. | 1 |
| P3-5 | MY-MISTAKE | 4 | CsWin32 / C#: `await` is not allowed inside an `unsafe` class (CS4004); the clipboard thread is a safe class with `unsafe` methods for the HWND conversions. | 2 |
| P3-6 | MY-MISTAKE (tooling) | 0 | Removing a file with `git rm --cached` staged the deletion; the index was restored with `git reset` on that path (the deletion itself stays a working-tree change). Python edit scripts with Windows paths need raw strings (`\U` in `C:\Users` is a unicode escape), and one shell heredoc did not survive the quoting of its content: such scripts are now written as files first. | — |

### Runtime and design (found by tests, the self-tests or measurement)

| # | Tag | What | Iterations |
| --- | --- | --- | --- |
| P3-7 | STALE-KNOWLEDGE | Avalonia 12 raises `TextBox.TextChanged` asynchronously, "after text changes and the new text is rendered" (its XML doc), not synchronously as I remembered from 11. Setting the pattern box's text from the Settings harness left the preview stale; the window now reacts to `PropertyChanged` for `TextProperty`. Found by `--selftest-settings`. | 1 |
| P3-8 | MY-MISTAKE | Spool unit tests: the recovery tests checked "nothing pending" before startup recovery had run (trivially true), and two sanitizer expectations were wrong (`CON:` becomes `CON_`, which is not reserved; `<>:\|?*` becomes `_`, a legal name). Tests now await recovery first. | 1 |
| P3-9 | MY-MISTAKE | The backoff test failed about one run in five under full-solution parallelism: the worker computed "next due in 2 min", the test then advanced the fake clock, and only then did the worker create its timer, relative to the already advanced clock. The worker now keeps the absolute due time and computes the delay at the moment it creates the timer; the test lets the worker arm the timer before moving time. 10 of 10 full runs pass. | 2 |
| P3-10 | MISSING-DOCS | 4K clipboard: building CF_DIBV5 and the PNG block on the UI thread took 15-19 ms for a compressible image; moving the building to a worker did not help much, because `SetClipboardData` itself copies each HGLOBAL into system memory on the calling thread: 15-48 ms for a 4K image whose PNG does not compress (25 MB PNG + 33 MB DIB). The Win32 clipboard (not OLE) only needs a thread with a window that keeps pumping messages (other applications send the owner WM_DESTROYCLIPBOARD), so all clipboard work now runs on a dedicated STA thread with a message-only window and its own message loop. UI-thread cost: 0.02-0.6 ms; on the clipboard thread 25-55 ms. Order is unchanged: the folder starts after the clipboard has finished. | 3 |
| P3-11 | MY-MISTAKE | The first output of a process blocked the UI thread for 43 ms (later ones 8-14 ms): the toast window had been created and parked empty, so its first real presentation paid text layout, font set-up and JIT. The startup warm-up now lays out a representative toast (all text styles, a thumbnail, an action button) while it is cloaked and off-screen. First output since: 12-16 ms. | 1 |
| P3-12 | — | Suspected and ruled out: the pre-created acrylic toast window slowing the first capture (single `--selftest` runs gave 93-100 ms to overlay, one 237 ms, while other work was using the desktop). Interleaved A/B with a temporary switch, 3 runs each: with the toast warmed 74.8 / 82.9 / 81.5 ms, without 81.2 / 89.0 / 105.8 ms. The switch was removed; the gate then measured 86.7 ms median. | 6 runs |
| P3-13 | — | Design: the folder destination returns as soon as the image is safe in the local spool; its `OutputResult.Completion` carries the move's outcome. So neither a new capture nor closing the editor ever waits for a slow share (the pipeline's run ends at acceptance), and the toast shows "Saving..." when the move takes over 400 ms and updates in place. A timed-out attempt is not cancelled: over a slow link (a 20 MB PNG at 1 MB/s) it finishes late and counts as delivered, where cancelling would fail every retry the same way. While it hangs, further attempts to that folder wait, so at most one thread per folder is stuck in a dead SMB call. | — |
| P3-14 | — | Real unreachable share, tried once (`\shotgun-test.invalid\share`, a reserved name that cannot resolve): the attempt failed after 5 ms with "The network path was not found", on the spool's worker; the image stayed in the spool and was removed from it so it would not be retried. Hung servers were tested only with the fake target. | 1 run |

### Totals (phase 3)

- **Compile-error rounds:** 7 (Core x1: CA1711; tests x1; App x3: missing using, Watermark + Path, harness names before
  their files existed; Platform x2: unsafe + await, HWND conversions). No warning reached a published build.
- **Stale-knowledge count:** 2 (`TextBox.Watermark` obsolete, `TextChanged` asynchronous).
- **Missing-docs count:** 1 (`SetClipboardData` copies the block on the calling thread).
- **My-mistake count:** 8 (P3-1, -2, -4, -5, -6, -8, -9, -11).
- **Runtime fix rounds:** 5 (P3-7, -8, -9, -10, -11), each found by a unit test, a self-test or a measurement, never by
  a person looking at the screen.
- **Fallbacks to raw Win32 for UI:** one new, on our own window only: `WS_EX_NOACTIVATE` on the toast (as on the
  toolbar), so even a click on it leaves focus where it was. The clipboard thread's message-only window is not UI.


## Phase 4: capture backends, DXGI Desktop Duplication and HDR (2026-11-10)

Stack unchanged (.NET SDK 10.0.401, Avalonia 12.1.6, CsWin32 0.3.369). Method: every DXGI / D3D11 vtable slot and IID
read from the Windows SDK headers (dxgi.h, dxgi1_2.h, dxgi1_5.h, dxgi1_6.h, d3d11.h, d3d11_4.h) and checked by a script
that numbers the C vtable structs; behaviour first probed in two throw-away console programs outside the repo (pixels
kept in memory only, runs under the desktop lock), then in `--selftest-capture` and interleaved `--measure
--compare-backends` A/Bs. No output was in HDR during this phase and tests never switch it on, so HDR is covered by
unit tests on synthetic float16 frames only.

### Build rounds

| # | Tag | Errors | What | Iterations |
| --- | --- | --- | --- | --- |
| P4-1 | MISSING-DOCS (avoided) | 0 | CsWin32 generates COM interfaces as `[ComImport]` types, which need built-in COM marshalling; the trimmed self-contained publish turns that off, so `IDXGIOutputDuplication` and friends would have compiled and then failed at runtime in the shipped exe only. Its README does not say so. The ~20 COM calls are hand-written vtable calls (`Capture/DxgiInterop.cs`, slot indices from the SDK headers, each commented); structs, enums and HRESULTs still come from CsWin32. | 0 |
| P4-2 | MY-MISTAKE | 9 | `[LibraryImport] D3D11CreateDevice` with CsWin32's `D3D_DRIVER_TYPE` / `D3D_FEATURE_LEVEL` / `D3D11_CREATE_DEVICE_FLAG`: SYSLIB1051 and CS0246 in the generated stub, because one source generator never sees another's output. The declaration uses `int` / `uint` and the call casts. | 1 |
| P4-3 | MY-MISTAKE | 6 | CS0051 / CS0053 (a public method taking CsWin32's internal `LUID`, a public property exposing the internal duplicator: now a public `DxgiOutputState` record), CA1822, CS0306 (`void*` cannot be a tuple element: `nint`), CS1764 in a test (a `fixed` pointer inside a lambda), and a hue test comparing floats with xUnit's "decimal places" (it rounds both sides, so 0.960350037 vs 0.960349977 failed: absolute tolerance now). | 4 |
| P4-4 | MY-MISTAKE (tooling) | — | A bash heredoc holding a Python edit script with triple quotes failed to parse again (P2-2, P3-6 knew); edit scripts are files again. Python's text mode also rewrote line endings, so every edited file was re-normalized to its previous ending. | — |

### Runtime and design (found by probes, `--selftest-capture` or measurement)

| # | Tag | What | Iterations |
| --- | --- | --- | --- |
| P4-5 | MISSING-DOCS | **The first frame of a new duplication is empty.** `AcquireNextFrame` returns at once with `LastPresentTime` 0 and a black surface (every pixel differed from GDI). Creating the duplication makes DWM present that output again, so a frame with an image follows after 1-14 more empty frames, 2-10 ms later (about one refresh). Forcing a present with a 1x1 fully transparent layered window of our own on each output (moved by a pixel from its own message-loop thread) made no difference, so it is not used. The duplicator skips empty frames for up to 100 ms (`SHOTGUN_DXGI_FIRST_FRAME_MS`), then that output falls back to GDI for the capture. A kept duplication instead reports "no present" when nothing changed, and its staging texture still holds the current image (checked by `--selftest-capture`). | 2 probes |
| P4-6 | — | D3D11 device cost: in a console probe the first device took 110-195 ms and 52 MB of private bytes (driver load), each further one 16 ms and 15 MB; in the app, where ANGLE already loaded the driver, 17-19 ms. Outputs therefore share one device per adapter (`DxgiDevicePool`): context calls go through a lock and the device is multithread-protected, because DXGI uses it from `AcquireNextFrame` on every output's thread. Copy and Map hold the lock; the conversion into the frame runs in parallel. | 1 |
| P4-7 | — | **Keep policy, measured.** A kept device (interleaved A/B, 6 fresh processes each, first capture): hotkey to overlay 68.2 ms vs GDI 84.4 ms, capture 45.6 vs 56.9 ms, but idle private bytes / working set 190 / 100 MB vs 126 / 48 MB and 168 MB working set after a capture (budgets 150 / 60 / 130). A kept duplication would also skip the one-refresh wait of P4-5 (acquire 0.4 ms instead of 7-10 ms) but adds a staging texture per output (tens of MB) and keeps DWM updating a duplication all day for a tray app that captures a few times an hour. Default: keep nothing (`SHOTGUN_DXGI_KEEP` for comparisons). | 12 runs |
| P4-8 | MY-MISTAKE | The first keep-nothing A/B (6 each) had DXGI slower than GDI (hotkey to overlay 95.7 vs 82.7 ms), but the per-run breakdown showed its frame reaching the UI thread ~25 ms after the backend's own time: releasing the device after each capture ran in the capture call's `finally`, on the hotkey path. It now runs on a pool thread under the capture lock. | 12 runs |
| P4-9 | — | **Backend decision for SDR outputs**, keep-nothing DXGI vs GDI after that fix (interleaved A/B, 6 fresh processes each, first capture): hotkey to overlay 76.6 (69.8-97.5) vs 82.3 (76.3-91.5) ms, capture 50.9 vs 54.8 ms (DXGI includes 17-19 ms of device creation), confirm to editor 33.3 vs 28.4 ms, idle 123 / 49 vs 125 / 48 MB, but the working set after a capture is 135.3 MB (130.9-147.6) vs 116.9 MB, over the 130 MB budget: the driver keeps memory after the device is released. With a kept device it was faster still but broke the idle budgets (P4-7). Both are pixel-identical (P4-10). Rule (V1.md 2.4): DXGI for SDR outputs only if it is at least as fast without a kept device and within every memory budget, so `auto` uses GDI for SDR outputs and DXGI for HDR outputs. | 12 runs |
| P4-10 | — | Pixel identity, `--selftest-capture`: the editor shows a synthetic pattern 1:1 on each monitor in turn, GDI and DXGI capture the whole desktop interleaved, 3 pairs per monitor: **0 differing pixels in 3,047,088 compared** (DWM border ring excluded), both also equal to the pattern, a rotated output included. Whole-monitor comparisons of the live desktop around it differ wherever its content changed between the two captures; in the console probe one monitor also showed a stable 254 px with a difference of 1 level outside our window, not explained. | 2 runs |
| P4-11 | — | Tone mapping (Core, `HdrToneMapper`): SDR pixels take a table lookup per channel indexed by the float16 bit pattern (for positive halves bit order is numeric order, so one compare per channel decides the fast path); highlights decode, gamut-map and scale. 3840x2160 synthetic frames on 24 logical CPUs: SDR-only 3.9 ms (27.9 single-threaded), 30 % highlights 9.4 ms (52.6 single-threaded); SDR passthrough within ±1 on every pixel. The knee is 0.985 of SDR white: that keeps every SDR value within 0.84 code values before rounding, and leaves highlights the top code values only, since an sRGB image has no headroom. | — |
| P4-12 | — | HDR state and the SDR white level come from a cached query (0.47 ms: DXGI factory, adapters, outputs, `GetDesc1`; the DisplayConfig white levels take 0.01 ms). The cache is dropped on `WM_DISPLAYCHANGE` (a hidden top-level window of our own: the hotkey window is message-only and gets no broadcasts), on a layout change and on a lost duplication; the white level of an HDR output is re-read per capture, since its slider sends no display change. 12 DXGI captures in a row made no extra query. | — |
| P4-13 | — | First-capture outliers (phase 3 saw 82-102 ms and one 237 ms): none in the 18 GDI first captures of the three A/Bs (76.2-91.5 ms). The breakdown per run: trigger to capture start 0.25 ms, the backend 52-62 ms, of which the slowest BitBlt tile takes 41-56 ms (which tile is slowest varies from run to run: DWM's read-back, not our code), UI thread during the capture 6 ms, then 15-20 ms to render and 5-8 ms to uncloak and compose. The spread follows the slowest tile; the large outliers came while other work was using the desktop and were not reproduced. DXGI would not remove them within the memory budgets (P4-7, P4-8). | 12 runs |
| P4-14 | — | Access lost, simulated by releasing our own duplication (never by changing a display setting): the capture falls back to GDI for that output with the right pixels, the reason is logged, the description cache is dropped, and the next capture creates a new duplication, with both keep policies. Real causes (UAC's secure desktop, a fullscreen exclusive game, a mode change) take the same path but were not triggered by any test. | 1 run |

### Totals (phase 4)

- **Compile-error rounds:** 6 (Platform x4: generator types in LibraryImport, accessibility, CA1822, `void*` tuple; App x1:
  harness API; tests x1). No warning reached a published build.
- **Stale-knowledge count:** 0.
- **Missing-docs count:** 2 (CsWin32 COM interfaces and trimming; the empty first frame of a new duplication).
- **My-mistake count:** 4 (P4-2, -3, -4, -8).
- **Runtime fix rounds:** 2 (P4-5 empty first frame, P4-8 device release on the hotkey path), both found by a probe or a
  measurement breakdown, never by a person looking at the screen.
- **Fallbacks to raw Win32 for UI:** none. New Win32: DXGI / D3D11 (vtable calls), DisplayConfig, and one hidden window
  of our own for `WM_DISPLAYCHANGE`.


## Phase 5: review fixes (2026-11-10)

An independent review of v1 found one blocker, eight major and about thirty minor issues; all are fixed here (README,
V1.md). Stack unchanged. The spool work (M6) was done by a second agent in its own git worktree, unit tests only, and
copied in after review. Every visible run went through `tools/with-lock.ps1` with an isolated profile.

### Build rounds

| # | Tag | Errors | What | Iterations |
| --- | --- | --- | --- | --- |
| P5-1 | MY-MISTAKE | 1 | CA1716 on the new abstract member `Annotation.Handles`: `Handles` is a Visual Basic keyword, the same rule as P2-1. Now `HandlePoints`. | 1 |
| P5-2 | MY-MISTAKE | 12 | CA1822 twice (`HdrToneMapper.Curve` became static with the knee at 1, `FaultPlan.Fault`), CS9113 (primary-constructor parameters left unread), CS0136 (theory parameters `x`, `y` shadowing loop variables), xUnit1031 / xUnit1051 in the new async tests, CS0246 for `CreatedHDC` (STALE-KNOWLEDGE: CsWin32 0.3.369 returns `HDC` from `CreateCompatibleDC`), a missing `using`, an `IImageEncoder` property still typed `PngEncoder`, and a local left behind by an extracted method. | 5 |
| P5-3 | MY-MISTAKE (tooling) | — | Bash heredocs holding Python edit scripts failed to parse again on quotes and backticks (P2-2, P3-6, P4-4). Every edit is now a spec file applied by a small exact-replacement script that keeps each file's line endings. | — |
| P5-4 | MISSING-DOCS (avoided) | 0 | `SHParseDisplayName` takes an `IBindCtx`, which CsWin32 generates as a `[ComImport]` interface: it would compile and then fail in the trimmed publish (P4-1). `ILCreateFromPath` gives the same item ID list with no COM interface, so the Explorer reveal uses it with `SHOpenFolderAndSelectItems`. | 0 |

### Runtime and design (found by tests, the self-tests or measurement)

| # | Tag | What | Iterations |
| --- | --- | --- | --- |
| P5-5 | MY-MISTAKE | **Pixelate (B1).** The grid was aligned to the top-left and cut at the block size, so the right and bottom edges got blocks of 1-15 px; a 161 x 33 area at 16 px blocks left a 1 px column whose "means" were the original pixels. Each axis now gets floor(length / block) blocks with the remainder spread one pixel each, so no block is thinner than the block size; only an area shorter than a block is one smaller block. A property test over 3,000 random areas checks the tiling. Both golden images that contain a pixelate were regenerated; their differences were confirmed to lie inside the pixelate rectangle only. | 1 |
| P5-6 | — | **Annotation kinds as a seam (M7).** Geometry (bounds, hit test, handles, resize, move, footprint, the finer pen change footprint, which style fields a kind shows, how its selection is framed) moved onto the annotation records as abstract or virtual members, with `BoxAnnotation` / `SegmentAnnotation` bases for the shared shapes. Drawing moved into `AnnotationPainter`, which implements `IAnnotationVisitor<T>` (previously unused), so a kind without a painter is a build error. Text footprints need ink bounds, so `TextLayoutInfo` carries them now (the same float edges the renderer used). Bit-identical: every golden image except the pixelate ones, the region == full render tests and `--selftest-wysiwyg` pass unchanged. | 1 |
| P5-7 | MY-MISTAKE | **Hit testing (M4).** Outline rectangles and ellipses were hit anywhere inside, so a label inside a callout box could not be clicked. They are now hit on their stroke band (tolerance 4 DIP each side), and inside only when selected (to drag them). Text editing (Text tool click, Select double-click) looks for text under the pointer first, whatever lies above it. The `--selftest` tour had to click the circle on its outline: exactly the behaviour change. | 1 |
| P5-8 | — | **Retired render buffers (M5).** Each Copy / Save after an edit kept the previous final image (up to ~33 MB at 4K) until the editor closed, because a delivery might still read it. The image is now borrowed (reference count) by the encode and by each delivery and freed when the last one ends; ten copy cycles keep exactly one image. | 1 |
| P5-9 | MISSING-DOCS | **The first frame of a new duplication, again (M1).** HEAD gave up at the first WAIT_TIMEOUT. Its first `AcquireNextFrame(0)` returned WAIT_TIMEOUT at once, the review's case, and today every output fell back on every capture, HEAD's build included. The loop now waits through WAIT_TIMEOUTs and empty frames until the 100 ms budget is spent. It is a pure state machine in Core (`DuplicationAcquire`) behind a two-method seam, unit-tested with a scripted fake. The first call does not wait; later waits are at most 5 ms. With the whole budget as the wait, duplication creation on the other outputs took 100-220 ms behind it, because a waiting `AcquireNextFrame` holds the adapter's shared, multithread-protected device (P4-6). It still fell back on every output today, for another reason: **a frame only comes when DWM presents, and DWM presents only what changes**. With nothing moving on screen, a fresh duplication gets no frame within any budget. P4-5's "a new duplication makes DWM present again" held only because something on screen was changing then. `--selftest-capture` now keeps its own pattern window re-rendering identical pixels while it captures. With the displays on, 4 of 4 runs passed with no GDI fallback in 3,047,088 compared pixels; several waited through a WAIT_TIMEOUT or empty frames. Runs started after the display timeout (5 min with no user input, displays dimmed or off) fell back on every output: nothing presents then, our window included. **Open:** with `auto`, an HDR output on a still desktop falls back to GDI (clipped HDR); see the README. | 3 |
| P5-10 | MISSING-DOCS | `WM_SETTINGCHANGE` cannot be posted: `PostMessage` fails with ERROR_MESSAGE_SYNC_ONLY (1159), because its lParam can be a pointer. The harness sends it instead, to our own watcher window, on its own thread (a direct call). | 1 |
| P5-11 | MY-MISTAKE | `--selftest-faults` first expected the "Capture failed" toast on screen at once, but non-output toasts queue behind the one showing (the injected "Something went wrong" toast, 8 s). The queueing is right; the check now accepts a toast that is showing or queued. | 1 |
| P5-12 | — | **Capture with edits (M3).** A capture trigger while the editor has annotations or a crop no longer discards them: the editor comes forward and asks with the same inline banner Esc uses ("Shortcut again for a new capture, Esc discards"). A second trigger or Discard discards and captures, Esc discards without capturing, and any other key keeps editing. | 1 |
| P5-13 | — | **Crash handling (M2).** Each startup warm-up step is guarded (a failed step is logged and skipped; the startup toasts still show). Last-resort handlers sit on the UI dispatcher (handled, plus an error toast at most every 10 s), on unobserved tasks (observed) and on the process (logged). A capture or editor command that throws logs the error and shows an error toast. A capture failure used to be reported as a silent "cancel". `--selftest-faults` injects each of these in-process. | 1 |
| P5-14 | — | **HDR knee at SDR white.** With the knee at 0.985, SDR white (the most common pixel of a desktop) came out as 254. An sRGB result has no headroom to roll highlights into anyway, so the curve is now the identity up to white and 1 above it, still hue-preserving (the pixel is scaled with its largest channel). 255 maps to 255 at every white level (unit test). | 1 |
| P5-15 | — | **Output cache race.** An invalidation (HDR switched on, display change) that arrived while a query was running was lost, because the query then stored its stale result. The layout key (device names and rectangles) does not change when only HDR does. A generation counter now makes such a result usable once and never cached (unit test with a blocking fake query). | 1 |
| P5-16 | — | **WYSIWYG gate as shipped.** The rounded-corner pass now counts towards the exit code; the only allowance is the DWM ring and the four corner squares. In 6 runs it failed 3 times, always the same pixel: client (713, 65) at 100 %, 7 px inside the right edge and well below the corner square, F9F9F9 on screen vs FAFAFA exported. The square-corner pass of the same image is clean: this is DWM's rounded-window composition (P2-11's stray pixel), outside the allowance the review set. Decision (orchestrator): the as-shipped pass is back to informational (logged, not gated); the square-corner passes decide the exit code. | 1 |
| P5-17 | MY-MISTAKE | **Spool robustness (M6).** Four problems, now fixed. A spool image deleted outside the app was retried forever (FileNotFound looked like any other failure); now the item is dropped with its sidecar, marked Lost. An enqueue during startup recovery could be adopted as an orphan; now an enqueue waits for recovery, and ids are registered before their first file is written. An SMB rename that was applied but answered with an error was sent again on retry as `base-1.png`; now `MayHaveLanded` is set when the target write starts. Dead attempts left `.base.<guid>.tmp` files at the target; now those that match our exact pattern and are older than the timeout are deleted on the next delivery to that folder. | 1 |
| P5-18 | MY-MISTAKE | A flaky spool test under load: moving a `FakeTimeProvider` between the worker reading the clock and arming its `Task.Delay` fired the timer late and hung the test. Tests now wait for an internal `Parked` signal (the worker is idle with its timer armed) before moving the clock: 24 of 24 passed in 8 concurrent processes x 3 rounds. Two older tests still use a `Task.Delay(100)` to let a timeout timer arm. | 1 |
| P5-19 | MISSING-DOCS | `File.GetLastWriteTimeUtc` returns 1601-01-01 for a missing file instead of throwing; `IFileSystem.GetLastWriteTimeUtc` checks existence and throws `FileNotFoundException`, like `GetLength`. | 0 |
| P5-20 | — | The stale-lock race in `with-lock.ps1` (two waiters both deleting the stale lock, the second deleting the first one's new lock) is fixed by an atomic rename that only one waiter can win, plus a check that the renamed file is the stale lock that was seen. `tools/test-with-lock.ps1` runs four waiters against a 10-minute-old temp lock: one holder at a time. It passes against the old script too, because the race window (between the staleness check and the delete) is too narrow for job start-up jitter. It is a guard, not a reproduction. | 1 |
| P5-21 | — | Explorer's command line is comma-separated (`/select,<path>`), so a save path containing a comma could not be revealed by the old argument. The reveal now uses `SHOpenFolderAndSelectItems` on an item ID list; a unit test round-trips such a path through the shell (no window). The call itself opens Explorer and was not run by any test. | 0 |

### Totals (phase 5)

- **Compile-error rounds:** about 10, all before any visible run.
- **Stale-knowledge count:** 1 (`CreatedHDC`).
- **Missing-docs count:** 4 (P5-4 avoided, P5-9, P5-10, P5-19).
- **My-mistake count:** 8 (P5-1, -2, -3, -5, -7, -11, -17, -18).
- **Runtime fix rounds:** 4 (P5-9 twice: the wait, then the still desktop; P5-10 the posted message; P5-11 the toast
  check), each found by a self-test run, never by a person looking at the screen.
- **New test project:** `tests/Shotgun.App.Tests` (App and Platform logic without a window).

## Phase 6: HDR tone map speed and post-capture memory (issues #32, #33, 2026-11-10)

First runs with one output in HDR (3440x1440, SDR white 264 nits, peak 450 nits, 10 bpc). The user switched HDR on;
no test touched a display setting. Every visible run went through `tools/with-lock.ps1` with an isolated profile.
Causes were measured before anything was changed: a temporary diagnostic build (slow-path pixel categories, a
histogram of the halves around SDR white, per-band thread timing; then a resident-memory walk of the process and COM
refcounts on release), the unchanged 07a93da build A/B on the same desktop, and runtime switches on the 07a93da
build. All temporary code is gone.

### Build rounds

| # | Tag | Errors | What | Iterations |
| --- | --- | --- | --- | --- |
| P6-1 | MY-MISTAKE | 12 | The temporary diagnostics broke analyzer rules: CA2211 (public static mutable fields), CA1305 (culture-sensitive `StringBuilder.Append`), CA2014 (`stackalloc` in a loop). Suppressed in the temporary code, which is deleted. | 2 |
| P6-2 | MY-MISTAKE (tooling) | — | A Bash heredoc holding a Python edit script failed to parse again (P5-3), and Python text-mode writes turned the LF working copies it touched into CRLF (the index is LF either way; `core.autocrlf` is on). Edits now go through spec files that keep each file's line endings. | 1 |

### Runtime and design (found by measurement)

| # | Tag | What | Iterations |
| --- | --- | --- | --- |
| P6-3 | MISSING-DOCS | **The tone map was slow because of tiered compilation, not content (#32).** With the 07a93da build on the same desktop, DISPLAY4's tone map took 4.9-6.0 ms on the first capture of each process and 28.5-43.8 ms on every later one. The frames themselves were easy: the diagnostic build counted 10 pixels per frame on the per-pixel path, the rest on the table. With `DOTNET_TieredCompilation=0` the same build took 2.9-3.8 ms on every capture. With `DOTNET_TieredPGO=0` the second capture still took 29 ms and the later ones 3 ms. Inlining the table lookup into the row loop alone gave 2.4-2.9 ms on every capture. The loop called `MapPixel` once per pixel, from 15 pool threads at once. While that method was being call-counted, and then (with dynamic PGO) running as instrumented code before its final tier, every pixel updated the same counters from 15 threads. That is the reading consistent with the switches; the runtime documents neither cost. The real captures kept tiering up slowly because the app JITs new code all the time. Fix: the row loop, the per-pixel path and the gamut and curve math are `[MethodImpl(AggressiveOptimization)]`, so they are fully optimized at first call and never call-counted or instrumented. The table lookup is inline. Float to half is bit arithmetic of our own, so there is no per-pixel call into `System.Half` (checked against `Half` for all 2^32 floats). | 6 runs |
| P6-4 | — | **SDR white on the slow path: real, but not here.** At 264 nits SDR white is 3.3 in scRGB. The half nearest to it is 0x429A (3.3008), above the old knee, so it would take the per-pixel path; the half below is 0x4299 (3.2988). Our own pattern window on the HDR output came back as 0x4299 (11,872 white pixels per frame, none at 0x429A), so this GPU rounds down and white was already on the table. A GPU that rounds to nearest would put every white pixel on the per-pixel path. Anything up to 2^-10 above SDR white is now SDR content (identity, clamped at 1, so 255). Highlights above that map bit for bit as before (unit test against the 07a93da mapping). Inside the margin the other channels are no longer rescaled by up to 0.1 %, at most 1 code value. | 1 |
| P6-5 | — | **Parallelism was not the problem.** Per-band timing showed 15 bands on 14-15 pool threads, 2.3-2.9 ms wall time, 22-44 ms summed over bands: the loop is memory-bound and spreads well, even with the GDI threads of the other outputs running. Capping it at 4 threads (as the SDR copy is) saved about 1 MB of thread stacks after a capture and doubled the tone map (5.9 vs 2.6 ms median): not taken. | 4 runs |
| P6-6 | — | **An honest benchmark.** The old 4K benchmark ran after a dozen captures, when the code had long been tiered up, so it never saw P6-3. `--selftest-capture` now first runs a realistic synthetic desktop frame (white page, text, UI, a 480x270 HDR video): 16 runs about 60 ms apart in the still-cold process, single-threaded runs, and 4 concurrent conversions. It does this twice, with SDR white held just below and just above W / 80, and checks the highlight-path pixel count, exact SDR passthrough and every run's time. With the 07a93da row loop put back temporarily, its first three runs took 52-54 ms and the check failed (limit 20 ms). | 1 |
| P6-7 | MISSING-DOCS | **The driver keeps the staging texture's memory after the device is gone (#33).** The resident-memory walk after a capture found one private block of exactly 37.81 MB (3440 x 1440 x 8 bytes, the float16 staging texture) per DXGI capture so far: one after the warm-up, two after the first capture, none in the GDI run. The staging texture, duplication, output, context and device all reached refcount 0. The blocks went away only later, after several more captures and editor sessions. `ClearState` + `Flush` before releasing the device changed nothing. `IDXGIDevice3::Trim` (after `ClearState`) frees them at once and costs 3-11 ms on the pool thread that releases the device after a capture, off the hotkey path. Post-capture private working set went from 140.2-140.3 MB to 121.0-121.9 MB. Idle went from 87.6 MB (the warm-up's block, over the 60 MB budget, which #33 did not mention) to 48-50 MB. About 4 MB above GDI remains, 1 MB of it the pool threads of P6-5. The "driver keeps memory after the device is released" of P4-7 (DXGI on SDR at 135 MB) is the same effect with a BGRA8 staging texture. | 10 runs |

### Totals (phase 6)

- **Compile-error rounds:** 2, both in temporary diagnostic code.
- **Stale-knowledge count:** 0.
- **Missing-docs count:** 2 (P6-3 tiering cost on parallel per-pixel calls, P6-7 driver-held staging memory).
- **My-mistake count:** 2 (P6-1, P6-2).
- **Runtime fix rounds:** 2 (P6-3, P6-7), each found by measurement: an A/B against the unchanged build plus runtime
  switches, and a resident-memory walk.

## Phase 7: annotating on the screen (2026-11-10)

The ShareX-style option (V1.md 1.4.1): the toolbar on the frozen overlay from the hotkey on, annotations anywhere on
the frozen screen, the region as the document's crop. Stack unchanged. One rendering path: the editor window and the
overlays share `EditorSession`, `EditorController`, the tools, the key map (`EditorKeyMap`), the chrome painter
(`EditorChrome`), the IME client and the toolbar. Every visible run went through `tools/with-lock.ps1` with an
isolated profile.

### Build rounds

| # | Tag | Errors | What | Iterations |
| --- | --- | --- | --- | --- |
| P7-1 | MY-MISTAKE (tooling) | — | A Bash heredoc holding a Python edit script failed to parse again (P5-3, P6-2), and the exact-replacement helper did not find text in `OverlayManager.cs`, whose lines mix CRLF and LF: the helper guessed one line ending for the whole file. It now matches each line break as `\r?\n` and writes the edit with the break it found there. Edit scripts are written as files, never heredocs. | 2 |
| P7-2 | MY-MISTAKE | 1 | CA1859 on a harness helper taking `IReadOnlyList<PxPoint>` (the same rule as P2-5). | 1 |

### Runtime and design (found by tests, the self-tests or measurement)

| # | Tag | What | Iterations |
| --- | --- | --- | --- |
| P7-3 | MISSING-DOCS | **Skia's anti-aliasing depends on where a path lies on the device, not only on the clip (P2-8).** The sparse canvas renders a tile on its own: a surface of the tile's size, translated by the tile's origin (integers, exact in float). The new unit test compared that with the same tile of a full-canvas render: lines, ellipses, arrows and step circles differed in 1 to 131 pixels per tile (3,311 in one random scene at 150 %); rectangles, pen strokes, text, highlighters and pixelate did not. Separately, pixelate used `DeviceClipBounds`, which is in device coordinates and so wrong under a translation (now `LocalClipBounds`, outset rounding only lets through blocks the clip then cuts). Fix: there is one rasterisation procedure for every render. `RenderRegion` draws each tile on a surface over exactly that tile's pixels inside the canvas (the canvas' stride, no copy), translated the same way, so full canvases and single tiles are bit-identical by construction. Every golden image passed unchanged, so the editor window's pixels did not move. | 2 |
| P7-4 | MISSING-DOCS | Avalonia 12: moving a window onto a monitor with another DPI changes its pixel size, not its DIP size, so `SizeChanged` is not raised. The toolbar was placed with its size predicted for the new DPI (1551 x 75) but came out 1560 x 74 (layout rounding), and stayed off-centre. `TopLevel.ScalingChanged` and `WindowBase.Resized` are raised; the on-screen editor places the toolbar again on either (posted, after Avalonia's re-layout). Found by `--selftest-onscreen` on a 150 % monitor. | 1 |
| P7-5 | MY-MISTAKE | The hover snap highlight (a preview of what a click would take) was passed to the toolbar placement as "the region", so hovering a window that covered the top of the monitor sent the toolbar to the bottom before any drag. Only the region, or the rectangle being dragged out, counts now. | 1 |
| P7-6 | MY-MISTAKE | The self-test's "move" grabbed the selected rectangle at the middle of its left edge, which is the West resize handle, and resized it. It now grabs the outline a quarter of the way along the top edge, as the editor's own tour does. | 1 |
| P7-7 | — | **Design: the region is the document's crop of the whole frozen frame.** The capture source hands the overlay's frame to the session (no copy); annotation coordinates are frame pixels, so moving or resizing the region never touches an annotation, and region edits are undo steps like any other. The Crop tool is the Region tool (relabelled; the default at every hotkey). While there is no region, the overlay's own drag, snap and keyboard pick one (V1.md 1.3 unchanged). A dense canvas the size of the frame would have cost another frame's worth of memory (tens of MB on a four-monitor desktop, more with a bitmap copy per monitor), so the session keeps a sparse canvas: only the 256-px tiles annotations touch (256 KB each; 7 tiles for the self-test's twelve annotations). Pixels nothing touches are the frozen frame, which the overlay already shows. | — |
| P7-8 | — | **Measured** (`--selftest-onscreen`, real desktop, 4 runs, 5 captures each): hotkey to overlay 62-91 ms; hotkey to toolbar visible 69-99 ms (medians 80-88 ms, about 8-15 ms after the overlay, which it never delays); region confirmed to shown with handles 8-29 ms (medians 15-25 ms; the tools are usable throughout, since the toolbar is up from the hotkey). 0 differing pixels in 342,000 (region 760 x 450 after resize and move) and 180,000 (a region across two monitors) compared, every run. Private working set while editing about 158 MB (the frozen frame and the slices, as while selecting, plus 1.8 MB of tiles), 111 MB 5 s after the capture. Gate (editor window path) before / after: hotkey to overlay 76.4 / 73.3 ms, confirm to editor 30.6 / 33.6 ms, cold start 274 / 280 ms, after one capture 121.8 / 121.7 MB, idle 50.8 / 48.2 MB and 128.6 / 126.6 MB, UI block during output 14.0 / 14.4 ms, exe 60.8 / 61.2 MiB. | 4 runs |
| P7-9 | — | The 150 % monitor reported 144 DPI in the baseline gate and in the first `--selftest-onscreen` run (19:53), and 96 DPI in every run from 19:54 on, including `--selftest-dpi` (exit 3: no monitor above 100 %). No test changes a display setting. The mixed-DPI checks of `--selftest-onscreen` (toolbar at 150 %, a region on the 150 % monitor, a spanning region across 100 % and 150 %) therefore ran only in the first run, which got as far as the toolbar on that monitor (P7-4). | — |

### Totals (phase 7)

- **Compile-error rounds:** 3 (settings call sites after the bool became an enum, two missing usings, CA1859).
- **Stale-knowledge count:** 0.
- **Missing-docs count:** 2 (P7-3 device-position-dependent anti-aliasing, P7-4 no `SizeChanged` on a DPI change).
- **My-mistake count:** 4 (P7-1, -2, -5, -6).
- **Runtime fix rounds:** 4 (P7-3 twice, P7-4, P7-5), each found by a unit test or `--selftest-onscreen`, never by a
  person looking at the screen.

## Phase 8: settings model and service (settings redesign phase 1, 2026-11-11)

`docs/SETTINGS.md` sections 3.1 to 3.4, the schema types of 4.1 and `SettingsHistory` (4.4), with no visible change:
`SettingsService` took the current value, updates, gates and the save loop out of `AppHost`, which keeps one-line
forwarders, so the Settings window and the harness are unchanged. Loading went to ordered migration steps over
`System.Text.Json.Nodes`, unknown members are kept at every level, and an unknown enum word no longer quarantines the
file. Stack unchanged. Every visible run went through `tools/with-lock.ps1` with an isolated profile.

### Build rounds

| # | Tag | Errors | What | Iterations |
| --- | --- | --- | --- | --- |
| P8-1 | MY-MISTAKE (tooling) | — | Two Bash heredocs (a C# file, a Python edit script) failed to parse again ("unexpected EOF while looking for matching `'`"), although P7-1 already said to write edit scripts as files. Both were rewritten as files. | 2 |
| P8-2 | MY-MISTAKE | 3 | CA1000 (static members on the generic `LenientEnumConverter<TEnum>`), then CA1711 on the helper class I moved them to (`LenientEnum` ends in "Enum"); now `UnknownEnumValue.Of<T>()` / `Is<T>()`. CA1001: `SettingsService` owns the `SemaphoreSlim` that serializes gated updates, so it is `IDisposable` and `AppHost.Dispose` disposes it. | 2 |
| P8-3 | MY-MISTAKE | 9 | A multi-line raw string literal inside an `[InlineData]` attribute (CS8997: the closing quotes must be on their own line); a plain string with `\n` now. xUnit2013 on `Assert.Equal(n, steps.Count)` with n = 1; the test now compares the list of `FromVersion`s with `Enumerable.Range`. | 2 |
| P8-4 | — | 0 | **Trim and AOT check.** `[JsonExtensionData]` on a property of a `Dictionary<string, JsonElement>` subclass (`UnknownJsonMembers`, with structural `Equals`) is accepted by the source generator and round-trips; `JsonNode.Parse`, `JsonSerializer.Deserialize(JsonNode, JsonTypeInfo<T>)`, `JsonObject` indexer assignment of `string` and `int` (implicit conversions), `JsonValue.TryGetValue<T>`, `Enum.TryParse<T>`, `Enum.IsDefined<T>` and `Enum.ToObject` produce no IL2xxx or IL3xxx warning, neither in Core (`IsAotCompatible`) nor in the trimmed self-contained publish. The source-generation options' `Converters` list replaces `UseStringEnumConverter`. | — |

### Runtime and design (found by tests, the self-tests or measurement)

| # | Tag | What | Iterations |
| --- | --- | --- | --- |
| P8-5 | MISSING-DOCS | `Utf8JsonReader` throws `JsonReaderException`, an internal subclass of `JsonException` (the docs name only `JsonException`), so `Assert.Throws<JsonException>` (exact type) failed for empty and truncated input. The store catches `JsonException`, which covers it; the test uses `Assert.ThrowsAny`. | 1 |
| P8-6 | — | **Design: value equality with unknown members.** `SettingsService` treats an update whose result equals the current value as no change, and `--selftest-settings` requires the reloaded file to equal the live settings. A plain `Dictionary<string, JsonElement>` for `[JsonExtensionData]` compares by reference and would have made every two loads of the same file unequal. `UnknownJsonMembers` compares names and `JsonElement.DeepEquals` values (hash: names only, order-independent), and `Normalize` turns an empty one into null so that a file without unknown members still equals `new AppSettings()`. Unit tests: two loads are equal, a copy of every section is no change. | — |
| P8-7 | — | **Design: an unknown enum word.** A `JsonConverter` knows neither the property it reads nor that property's default (`StrokeSize`'s is `Medium`, not 0), and cannot return issues. `LenientEnumConverter<TEnum>` therefore reads an unknown word as an undefined sentinel (`int.MinValue`) and reports the word through a thread-static collector that the store opens around deserialization; each section's `Normalize` replaces the sentinel with its own default without a second message. Numbers are still read as values, as `UseStringEnumConverter` did. | — |
| P8-8 | — | **Design: the fast path.** The store reads the top-level `version` with one `Utf8JsonReader` pass (no allocation; it also rejects malformed JSON and a non-object top level) and only builds a `JsonNode` tree for a file older than the current version. A file without `version` counts as version 1; the v1 to v2 step decides by content and leaves a v2-shaped file unchanged. A migrated file is copied to `settings.json.v<old>.bak` and rewritten at load; if the copy fails it is not rewritten. A newer file keeps its own `version` in memory and saving is off for the session. | — |
| P8-9 | — | `--selftest-output` fails ("timed out waiting for the Saved toast") whenever a startup toast is up: the 8 s "Settings were reset" warning does it as well as the new "Settings will not be saved" one (checked with a seeded corrupt file and a seeded version 3 file). Not a regression; a self-test that seeds such a file must wait for the startup toast first. The seeded version 3 run showed the rest of the path working: the file was byte-identical afterwards and the log said why nothing was saved. | 2 runs |
| P8-10 | — | **Measured** (`tools/gate.ps1`, 5 runs, the self-contained publish of this phase; P7-8's numbers in brackets): cold start to tray 256.6 ms [280], hotkey to overlay 76.0 ms [73.3], confirm to editor 39.9 ms [33.6], after one capture 113.3 MB [121.7], idle 48.2 MB private working set and 126.7 MB private bytes [48.2, 126.6], UI block during output 29.3 ms [14.4], exe 61.3 MiB [61.2]; every budget passed. The start-up path gained one `Utf8JsonReader` pass over settings.json and builds no JSON tree for a current file. The default `publish\self-contained` could not be replaced (the file was in use), so this build was published with the same command to `publish\self-contained-next`, and the self-tests and the gate ran on that. | 1 gate run |

### Totals (phase 8)

- **Compile-error rounds:** 4 (P8-2 twice, P8-3 twice).
- **Stale-knowledge count:** 0.
- **Missing-docs count:** 1 (P8-5 `JsonReaderException`).
- **My-mistake count:** 3 (P8-1, P8-2, P8-3).
- **Runtime fix rounds:** 0: every unit test except P8-5 passed on its first run, and every self-test passed first time.

## Phase 9: look (settings redesign phase 2, 2026-11-11)

`docs/SETTINGS.md` section 5 for the editor toolbar, the toasts and the overlay: Shotgun's own palette and one accent
(provisionally orange) as theme resources built in code (`src/Shotgun.App/Theme/`), the Fluent theme re-coloured
through `FluentTheme.Palettes`, a solid toolbar and toast, Dark for a new profile, reduced motion from
`SPI_GETCLIENTAREAANIMATION`, and `--selftest-theme` with the accent sample sheets. The old Settings window only picks
up the new token values. Stack unchanged. Every visible run went through `tools/with-lock.ps1` with an isolated
profile.

### Build rounds

| # | Tag | Errors | What | Iterations |
| --- | --- | --- | --- | --- |
| P9-1 | MY-MISTAKE (tooling) | — | Three shell slips. `--shots-dir screenshots\theme` passed unquoted through the Bash tool lost its backslash (the sheets went to a new `screenshotstheme` folder, deleted); a Python edit script turned `screenshots\theme` in a README line into a tab (fixed with the edit tool); a PowerShell `if` returned a one-element array as a string, which splatting then passed to the app as single characters (every self-test of that batch exited 2 at once, nothing ran). | 3 |
| P9-2 | STALE-KNOWLEDGE | 2 | `Bitmap.Save(string)` is obsolete in Avalonia 12 (CS0618): `Save(path, PngBitmapEncoderOptions.Default)`. | 1 |
| P9-3 | MY-MISTAKE | 5 | CA1859 twice (private helpers returning `Control` instead of `Border`), CA1822 (a dictionary builder that touched no instance state), CS0103 (`StrokeSize` is in `Shotgun.Core.Settings`, not `Shotgun.Core.Editor`). | 1 |

### Runtime and design (found by the self-tests and the sample sheets)

| # | Tag | What | Iterations |
| --- | --- | --- | --- |
| P9-4 | — | **`FluentTheme.Palettes` works as inferred**, checked in the 12.1.6 assembly and by `--selftest-theme`. FluentTheme's resources merge `BaseColorsPalette`, then `SystemAccentColors` (which reads the Windows accent), then `ColorPaletteResourcesCollection`; the last merged dictionary wins, so a `ColorPaletteResources` per variant with `Accent` set serves `SystemAccentColor` and its six shades (computed by the same `CalculateAccentShades` HSL steps), and every Fluent accent brush (`ToggleSwitchFillOn`, `SliderTrackValueFill`, `SliderThumbBackground`, `AccentButtonBackground`, `SystemControlHighlightAccentBrush`) follows it in both variants; the rendered switch, slider and accent button show it. Not covered by the palette: `SystemControlFocusVisualPrimaryBrush` is `SystemBaseHighColor` (white or black), not an accent brush; `AccentButtonForeground` and `ToggleSwitchKnobFillOn` are white (2.9:1 on the dark orange); the light theme's `AccentButtonBackgroundPointerOver` is the lighter `SystemAccentColorLight1` (white text drops below 4.5:1). Those are re-pointed at Shotgun tokens in the app's theme dictionaries (`ShotgunTheme.Aliases`); `AccentHover` is Light1 in dark and Dark1 in light, and the self-test checks it equals Fluent's own shade. | 1 |
| P9-5 | MISSING-DOCS | With no `TransparencyLevelHint`, a Win32 window reports `ActualTransparencyLevel` **Transparent** (a surface with alpha, no backdrop), not None. The self-test checks what matters: no hint, no blur, acrylic or Mica, an opaque background brush. | 1 |
| P9-6 | MISSING-DOCS | `DWMWA_BORDER_COLOR` can be set (`DwmSetWindowAttribute` succeeds) but `DwmGetWindowAttribute` does not report it, so the self-test checks the colour the window set (`FrameBorderColor`, Line2 composed over Overlay: DWM takes an opaque COLORREF). | 1 |
| P9-7 | MISSING-DOCS | **Rendering the sample sheets.** (1) An `Image` whose source is a `RenderTargetBitmap` with a DPI other than 96 draws only its top-left part, magnified (the source rect is taken in DIPs of one and pixels of the other): every render is copied into a 96 DPI `WriteableBitmap` and shown at 1/scale. (2) Text rendered onto a transparent render target loses its anti-aliasing (the light theme's toolbar glyphs came out ragged): the toolbar's root border now has the Overlay fill too. (3) A size-to-content window is capped at the screen size (`MaxAutoSizeHint`), which cut the first sheets off at the bottom: the sheet sits in a `Canvas` inside its own `VisualLayerManager` (`EnableAdornerLayer`), which is what is rendered. | 3 |
| P9-8 | MISSING-DOCS | **The focus ring was cut off.** `AdornerLayer.IsClipEnabled` (attached to the adorner, default true) clips an adorner to its control's bounds. Fluent's ring sits inside the control (margin 0), so it never shows; a ring 2 px outside the control (spec 2.4, margin -4) was clipped away completely, or partly while the sheet window was capped. The app-level focus adorner template (rounded, radius 9, `SystemControlFocusVisual*` resources) sets `AdornerLayer.IsClipEnabled="False"`. A ring next to a scroll viewer's edge can now draw over it, as WinUI's do. | 2 |
| P9-9 | — | **Design: tokens in code.** The palette is data (`Palette`, `AccentCandidates`), and `ShotgunTheme` builds one theme dictionary per variant with a brush per token, so the accent is defined once per theme and every derived state (hover, selected, choice card, ring, AccentHover) is computed from it; XAML cannot compute colours. Old token names map onto the palette (`CardBackground` = Bg3, `SubtleSelected` = 8 % accent, `AccentFill` = Accent, ...). Application styles went from 26 to 4 (focus adorner, glyph, key cap, tooltip hint): the toolbar's and toast's styles are in `Theme/ChromeStyles.axaml`, which only those two windows load. | — |
| P9-10 | — | **Measured** (`tools/gate.ps1`, 5 runs; P8-10's numbers in brackets): cold start to tray 260.4 ms [256.6], hotkey to overlay 75.6 ms [76.0], confirm to editor 32.6 ms [39.9], after one capture 121.6 MB [113.3], idle 50.0 MB private working set and 126.4 MB private bytes [48.2, 126.7], UI block during output 13.1 ms [29.3], exe 61.6 MiB [61.3]; every budget passed. Application styles went from 26 to 4 and the theme dictionaries are built in code at start-up (about 50 brushes per theme). The after-capture figure is back at phase 7's 121.7 MB; it varies by several MB between gate runs. The default `publish\self-contained` was in use again, so this build was published with the same command to `publish\self-contained-next`, and the self-tests and the gate ran on that. `--selftest-dpi`, `--selftest-wysiwyg` and `--selftest-onscreen` passed every check and exited 3: no monitor was above 100 % during this phase (as in P1-27 and P7-9). | 1 gate run |

### Totals (phase 9)

- **Compile-error rounds:** 2 (P9-2 and P9-3 in one round, then one more for the obsolete `Save`).
- **Stale-knowledge count:** 1 (P9-2 `Bitmap.Save(string)` obsolete).
- **Missing-docs count:** 4 (P9-5 Transparent without a hint, P9-6 DWM border colour not readable, P9-7 sample rendering, P9-8 adorner clipping).
- **My-mistake count:** 2 (P9-1, P9-3).
- **Runtime fix rounds:** 5, all in `--selftest-theme` and its sample sheets (P9-5, P9-7 three times, P9-8); the existing self-tests and the gate passed on their first run.
