# How it works

This page explains what happens between pressing the shortcut and the file appearing in the folder, and why Shotgun is built the way it is. You do not need any of it to use Shotgun.

The numbers quoted here were measured on the developer's machine, a desktop with several monitors at mixed scaling. They will differ on yours.

## The pipeline

Every capture goes through the same four steps, always in this order:

1. **Capture.** The screen is frozen and you pick a region.
2. **Editor**, if annotating is on. You mark up the region in the editor window or on the frozen screen.
3. **Encode once.** The final image is turned into a PNG file exactly once.
4. **Destinations, in order.** The clipboard first, then the folder. A toast reports the result.

Every destination receives the same PNG bytes, so the file in the folder is byte for byte what went on the clipboard. The steps are fixed: features are added inside a step (a new tool in the editor, a new destination), never as a new chain of steps.

## Freezing the screen first

![The capture overlay over the frozen screen, dimmed outside the region being selected](images/overlay.png)

When you press the shortcut, Shotgun copies the whole desktop, every monitor, before it shows anything. Only then do the overlays appear, one per monitor, each showing its part of that frozen picture, dimmed. What you select from is therefore exactly what was on screen at the moment you pressed the keys. Menus, tooltips and videos stay as they were, and the mouse pointer is not in the picture.

The monitors are copied in parallel, one thread each, and a very large monitor is split in two. The overlay windows are made once at start-up and kept hidden off-screen, so a capture never waits for a window to be created. When you change the monitor layout, resolution or scaling, Shotgun reads the layout again and rebuilds the overlays in the background.

On the developer's machine the time from the shortcut to the overlay on screen is about 83 ms, against a budget of 100 ms.

## Physical pixels and mixed DPI

Windows scales most programs on a monitor set to 150 %, so their idea of a pixel is not the screen's. Shotgun works in physical pixels throughout: the size shown while you select, the region, the editor and the saved file all count real screen pixels. A region may span two monitors with different scaling and still line up exactly.

The editor shows the region at 100 %: one image pixel per screen pixel. If the region is larger than 80 % of the monitor's work area, the editor zooms the view out to fit. The image itself is never scaled.

Annotation sizes follow one scale per capture, the scale of the monitor the region is on. On a region spanning a 100 % and a 150 % monitor, a line has the same pixel width on both, because it is one image.

## Window snap

While you hover, the overlay highlights the window under the pointer, and a click takes exactly that window. Shotgun asks Windows for every window's visible frame, without the invisible border that Windows draws around windows for their shadow. It skips windows that are hidden, cloaked, of zero size, click-through, or Shotgun's own. A maximised window is clamped to the work area. Over the desktop, the snap takes the whole monitor.

## The editor and the saved file

![The editor window with a capture and its toolbar below it](images/editor-light.png#only-light)
![The editor window with a capture and its toolbar below it](images/editor-dark.png#only-dark)

Every finished annotation in the editor is drawn by the same renderer that later produces the saved file, and the editor displays that renderer's output. Only the shape you are dragging, or the text you are typing, is drawn by the window itself until you let go. The same holds when you annotate on the frozen screen.

Shotgun's self-tests read the editor back from the screen and compare it with the exported PNG, pixel for pixel, on a 100 % and a 150 % monitor. Apart from the thin border Windows draws around the window, they must find no differing pixel. On the frozen screen there is no such border, and the test compares every pixel.

The renderer redraws only the 256-pixel tiles an edit touches, so drawing stays smooth on a 4K capture. Pixelate takes its blocks from the original screen pixels, never from other annotations, and the saved file holds only the blocks.

## The clipboard thread

Putting a large image on the clipboard is slow: Windows copies the whole block of memory, about 58 MB for a 4K image, on the thread that hands it over. Shotgun does that on a thread of its own with its own hidden window, so the rest of the app never waits. On the developer's machine the part the app's main thread pays is under 1 ms for a 4K image.

Encoding a 4K image as PNG takes about 160 ms, also off the main thread.

## Spool and move

Shotgun never writes straight into the save folder, which is often a network share. It writes the PNG to a spool folder on this PC first, under a temporary name that is then renamed, so the file is complete before it has its real name. A small sidecar file next to it records where the image is going.

A background worker then moves the image: it copies it into the save folder under a temporary name and renames it there, so anyone watching the share never sees half a file. A name that is taken gets `-1`, `-2` and so on, so nothing is overwritten.

If the move takes too long or fails, the image stays in the spool and is tried again later, and again at the next start. If an attempt may have reached the share even though it reported an error, the next one first looks for an identical file there, so a retry never makes a duplicate.

Nothing on the main thread ever touches a network path, not even to check that a folder exists. Settings checks the folder in the background with a time limit, and the folder picker never starts in a share. A dead share can make an image wait, but it cannot freeze the app.

## GDI, DXGI and HDR

Shotgun can read the screen in two ways:

| Way | What it is |
| --- | --- |
| GDI | The classic Windows way of copying screen pixels. It sees only normal (SDR) colours. |
| DXGI Desktop Duplication | Reads the image the graphics card shows, including HDR colours. |

The default, `auto`, picks per monitor: GDI for SDR monitors, because it measured as fast and uses less memory, and DXGI for HDR monitors, because GDI cannot see HDR. If DXGI fails for a monitor, that monitor is read with GDI for that capture. DXGI keeps nothing between captures, so it costs no memory while Shotgun sits in the tray. You can force one way with [`--capture-backend`](command-line.md#choose-the-capture-backend).

Both ways give the same pixels. On the developer's machine the self-test compared them on every monitor and found 0 differing pixels in more than 3 million.

### HDR monitors

An HDR monitor shows colours brighter than a normal image file can hold. Shotgun maps them to normal colours (tone mapping):

- Ordinary content, everything up to the monitor's SDR white level, is passed through unchanged (within one step of the 0 to 255 range), so a white page stays pure white.
- Brighter highlights, such as an HDR video, keep their hue and are brought down into the top of the range.

This takes about 2 to 3 ms per capture on the developer's machine.

One gap remains: Windows delivers a DXGI picture only when something on that monitor changes. On a monitor where nothing moved, Shotgun waits 100 ms and then uses GDI, which gets Windows' own SDR conversion. See [Troubleshooting](troubleshooting.md#colours-look-wrong-on-an-hdr-monitor).

## Single instance

Only one Shotgun runs at a time. At start-up it claims a named lock that Windows keeps for the running copy. A second copy that finds the lock taken does not start: it signals the running copy to open Settings and exits. No data passes between them, only that signal. Because you just started the second copy, Windows lets it hand its right to come to the front to the running one, so Settings can appear on top.

A copy started with [`--profile-dir`](command-line.md#use-a-separate-profile) uses a lock of its own, so a test run never signals your normal Shotgun.

## What Shotgun leaves out

Shotgun does one workflow: press a key, pick a region, mark it up, get it on the clipboard and into a folder. These are deliberately not part of it: uploaders, text recognition (OCR), scrolling capture, video and GIF recording, pinning images to the screen, a history browser, a colour picker tool, image effects, several shortcuts or workflows, an installer, automatic updates, and translations of the interface.

Keeping them out keeps the core fast. Start-up to the tray takes about a quarter of a second on the developer's machine, and Shotgun uses about 50 MB of memory while it waits in the tray.
