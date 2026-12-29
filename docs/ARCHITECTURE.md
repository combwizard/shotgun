# Architecture

The solution layout, how to add a tool and the known gaps. The spec is [V1.md](V1.md).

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

## Editor toolbar width

The one-row toolbar is about 1120 DIP wide. On a narrower work area (a 1366x768 laptop at 125 %, for example) the
palette and stroke sizes move to a second row.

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
