# Backlog

Feature ideas past v1 (`docs/V1.md`). Each entry records the idea and the design notes known so
far. Nothing here is committed scope until it gets a spec.

## Editor: choose font and size for text

Today text size follows the stroke-size buttons (`StyleMetrics.FontSize`: 16/24/36 px), and the
font is fixed (`TextEngine.PrimaryFamily`, Segoe UI Variable Display Semibold).

- `AnnotationStyle` gains font family and font size, used only by text. This matches V1.md 1.4:
  a selected annotation is restyled only in the style fields its kind shows, so the font controls
  appear only for the Text tool or a selected text annotation.
- Font: a short curated list (Segoe UI Variable, Cascadia Mono, Consolas, Ink Free), not every
  installed font. `TextEngine` already does per-character fallback, so the list can grow later.
- Size: a numeric box with steps, remembered across sessions like the color. The stroke buttons
  then control stroke width only.
- WYSIWYG: in-progress text is drawn by Avalonia and committed text by Skia. Both must use the same
  family and size, or the text jumps on commit. The WYSIWYG self-test covers committed text only.

## Editor: halo and drop shadow on shapes and text

Called "halo" here so it is not confused with a shape's outline (its stroke, see "Shape outline
and fill" below).

- Halo: a contrasting outline behind the stroke or glyphs (a wider stroke underneath for shapes,
  stroked glyph outlines for text). The halo color is picked automatically (white or black, by the
  annotation color's luminance) rather than adding a second color picker.
- Drop shadow: Skia drop-shadow filter, offset and blur scaled by `UnitScale` like stroke widths.
- UI: two toggles, Halo and Shadow, stored per annotation; the last choice is remembered.
- Applies to rectangle, ellipse, line, arrow, pen, text and step counter. Not highlighter (the
  multiply blend gets muddy) and not pixelate.
- Things to plan for:
  - Selection bounds and dirty rects must grow to include the shadow, or redraws leave trails.
  - The in-progress gesture needs the effect too, or it pops in on release.
  - Blur cost at 4K with many annotations: gate it with the editor bench against
    `docs/budgets.json` before shipping.

## Editor: adjustable pixelation level

Today the block size follows the stroke buttons (`StyleMetrics.PixelateBlock`: 10/16/24 px times
the DPI scale, never below 10 px).

- Give pixelate its own strength control (slider or steps) shown only for the Pixelate tool or a
  selected pixelate annotation, stored per annotation and remembered across sessions.
- The 10 px floor from V1.md 1.4 stays. The control only goes coarser, never finer.
- Restyling a selected pixelate area re-renders it from the original pixels, as now.

## Editor: blur tool

Used a lot in ShareX. A rectangle that blurs what is under it.

- Own tool with its own shortcut (B is free), next to Pixelate, with an adjustable strength shared
  in style with the pixelation control.
- Same rules as pixelate: reads only original source pixels (never other annotations), and the
  exported image is destructive.
- Blur is weaker redaction than pixelate: light blur on text can be read or reversed. Set a minimum
  radius scaled to DPI, and consider downsampling before blurring so it cannot be deconvolved. The
  tooltip should point to Pixelate for anything sensitive.
- Edge handling: clamp at the image edge so the blurred area gets no dark fringe.
- Cache the blurred result per annotation (source pixels never change), so moving other
  annotations does not re-blur. Check large radii at 4K with the editor bench.

## Editor: freehand mode for shapes, redaction and lines

Draw the path by hand instead of dragging a box.

- Freehand shape: a closed, smoothed path (same smoothing as Pen) that is styled like rectangle and
  ellipse, so it gets outline, fill, halo and shadow too. The path always closes back to its start.
- Freehand blur and pixelate: a lasso area for redaction, for regions that are not rectangular.
  - Pixelate keeps its block rules: blocks are laid out over the path's bounding box, each block's
    mean comes from the whole block's original pixels, and the result is clipped to the path.
  - The redaction clip must not be antialiased (or must be grown by a pixel), so no partly blended
    original pixels survive along the edge. Add this to the selftest's irreversibility check.
- Freehand line: Pen already does this. Add an optional arrowhead at the end of a pen stroke for
  freehand arrows.
- UI choice to make: a Freehand toggle that changes what the shape and redaction tools draw
  (fewer tools, one more state to show), or separate tools (clearer, more toolbar buttons). A
  modifier key while dragging is a third option, but it is easy to miss.
- Optional: a click-to-place polygon mode (straight segments) alongside smoothed freehand.
- Hit testing: an unfilled freehand shape is hit on its outline like the other outline shapes; a
  filled one, and a redaction area, anywhere inside.

## Editor: shape outline and fill

Rectangle, ellipse (and freehand shapes) today have one color and draw only an outline.

- Outline and fill become separate: each can be on or off, with its own color. Fill gets an
  opacity (for example 25/50/100%) so a tinted box can sit over content.
- At least one of the two must stay on.
- Style bar for a shape: outline color plus stroke size, fill color plus opacity. Default stays
  outline only, so the current look does not change.
- Hit testing: a filled shape is hit anywhere inside, as V1.md 1.4 already allows for a selected
  outline shape.
- `AnnotationStyle` gains the fill fields. Kinds that do not use them ignore them, the same rule as
  the text fields.

## On-screen editor: drag the toolbar

Today the toolbar on the frozen overlay (V1.md 1.4.1) is placed for you: top centre of the cursor's
monitor, then the bottom of that work area when the dragging cursor or the region reaches it. The
grip that moves the editor window is hidden (`EditorToolbar.SetOnScreen`), and `OnScreenToolbarPlacement`
only knows two spots (`ToolbarSpot.Top` / `Bottom`).

- Show the grip in on-screen mode too. Dragging it parks the toolbar at that position, clamped to
  the work area of the monitor it is on (same DPI rules as now: size follows that monitor, never
  takes focus, still owned by that overlay).
- While parked, the auto top/bottom dodge and the "follow the cursor to another monitor" move must
  not yank it back: the user put it there because the default spots were in the way. A new capture
  starts unparked at the top, as today.
- Double-click the grip (or an equivalent) to unpin and return to auto placement.
- Things to plan for:
  - `ToolbarPlacement` needs a free position, not only a spot. Placement stays a pure function so
    `--selftest-onscreen` and `OnScreenToolbarPlacementTests` can cover parked vs auto.
  - Dragging the grip is not a region or annotation drag: it must not confirm a snap, start a
    shape, or count as "button held" for the stay-on-this-monitor rule.
  - A parked toolbar that ends up over the region is the user's choice; do not auto-move it off.
    If they unpin, the existing hysteresis rules apply again.
  - Crossing a DPI boundary while dragging: place from the frame in physical pixels after
    Avalonia's scale change (`ScalingChanged` / `Resized`, same as P7-4), not from the DIP size
    predicted beforehand.

Open question: remember the parked offset across captures (a setting), or keep each hotkey
top-centre until the user drags again. Top-centre every time is simpler and matches ShareX's
default; remembering helps people who always park it on a second monitor.

## Settings window redesign

The current window is a single Windows 11 card list (V1.md 1.6). Inspiration: a desktop "studio"
style settings app with these patterns. Some are overkill for Shotgun today, but the layout should
leave room for them as features grow.

Take now:

- Left navigation rail with icon and label per section (Capture, Output, Editor, General, later
  more), and an "On this page" list of anchors for longer pages.
- Page header: title, a short subtitle, and one or two sentences of intro.
- Cards with a small uppercase heading and a one-line caption.
- Rows: bold name, a plain-language description of what the setting does under it, the control on
  the right (switch, slider with a numeric box and unit, Record/Clear for a hotkey).
- Choice cards for small enumerations such as theme (Dark, Light, Follow Windows), each with a
  one-line description.
- Dark theme with a single strong accent, consistent hover, focus and selected states.
- Full keyboard use: Alt+number for sections, every list one Tab stop.

Later, if settings grow:

- Simple / Full switch that hides advanced settings without changing their values, with a note
  when a hidden setting differs from its default.
- Undo / redo across settings.
- An attention dot on a nav item when something there needs action (for example a share that
  cannot be reached, or the hotkey is taken).

Open question: keep live-apply (current behaviour, usual for a tray tool) or move to an explicit
Save / Revert with an unsaved-changes prompt on close. Live-apply plus undo is the lighter option.

## Installer and built-in updater

V1.md section 4 has both out of scope (v1 ships as a self-contained single-file exe). Both are
needed after v1.

Installer:

- Per-user, no admin rights: install to `%LOCALAPPDATA%\Programs\Shotgun`, uninstall entry under
  HKCU. Start menu shortcut, optional launch at sign-in (the same Run key value the setting writes,
  pointing at the installed path).
- Candidates: Inno Setup 6 (`PrivilegesRequired=lowest`, proven in another project of ours, built
  with `ISCC.exe` from the build script) or Velopack (.NET-native, installer and updater in one,
  delta updates, GitHub Releases as the feed). Pick one before building either part.
- Uninstall removes the program and Run key value and asks before deleting settings, spool and
  logs.
- Keep a portable zip as well. A portable copy never updates itself.
- Unsigned exe means a SmartScreen warning. Code signing (for example Azure Trusted Signing) is a
  separate decision.
- Test install, upgrade and uninstall in a VM, never on the host: they write the Run key and the
  uninstall entry (CLAUDE.md rule 5).

Updater:

- Check the latest GitHub release on start and then daily, off the UI thread. Sends nothing about
  the user. A setting turns it off, and no request is made while it is off.
- Show the new version in Settings and on the tray menu, with release notes, **Download and
  install**, **Later** and **Don't remind me again** (skips that version only).
- Each release publishes a downloadable checksum file as a release asset, for example
  `Shotgun-<version>-SHA256.txt`, with one line per asset (installer and portable zip) in the
  `sha256sum` format (`<hex hash>  <file name>`), so users can verify by hand with `Get-FileHash`
  or `certutil` too. The release workflow generates it from the built files.
- Nothing is downloaded until the user asks. Download to `%LOCALAPPDATA%\Shotgun\updates`, fetch
  that release's `SHA256.txt`, check the installer's hash against its line, and delete a file that
  does not match (or when the release has no checksum file).
- Install: the tray app exits (releasing the hotkey and finishing or keeping the spool), Setup runs
  silently, and Shotgun starts again. Never interrupt an open editor with unsaved annotations: ask
  first or wait.
- After an update, show "What's new" once, generated from `CHANGELOG.md`.
