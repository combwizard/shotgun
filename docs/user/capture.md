# Capture a region

A capture freezes every screen, lets you pick a region of the frozen picture, and then hands that region to the editor (or straight to the clipboard and folder). This page covers picking the region. What happens next is in [The editor](editor.md), [Annotate on the screen](on-screen.md) and [Clipboard and folder](output.md).

## Start a capture

Any of these starts a capture:

- Press the capture shortcut, **Ctrl+PrtScn** unless you changed it. It works from any program.
- Right-click the tray icon and choose **Capture region**. Use this when the shortcut is taken by another program.
- Start Shotgun with `Shotgun.exe --capture`. Shotgun starts and captures as soon as it is ready. This only works when Shotgun is not running yet: a second launch opens Settings in the running copy instead. See [Command line](command-line.md).

A left click on the tray icon does nothing, so you cannot start a capture by accident.

The default was chosen so that it does not take a shortcut away from anything else. **Ctrl+Shift+S** would take Save As away from every program, and Windows 11 gives **PrtScn** to Snipping Tool. To change it, open **Capture** in [Settings](settings.md) and use **Record** next to **Capture shortcut**. It needs **Ctrl**, **Alt**, **Shift** or **Win**, except **PrtScn** and **F1** to **F24**, which work on their own.

While you are picking a region, the shortcut does nothing. If the [editor is still open](#when-the-editor-is-still-open), or you are [annotating on the screen](on-screen.md#a-new-capture-while-annotating), the shortcut may ask before it starts a new capture.

## What freezes

The moment you press the shortcut, Shotgun takes a picture of every monitor, then covers each monitor with that picture, dimmed. From then on you are picking from a still image:

- Videos, animations and the clock stop where they were.
- The mouse pointer is not in the picture.

When the capture ends, the frozen picture goes away and you are back on your desktop.

## The overlay

![The frozen, dimmed screen: a region being dragged with its border, the size label and the magnifier next to the crosshair](images/overlay.png)

On the monitor the pointer is on you see:

| Element | What it shows |
| --- | --- |
| Crosshair | A thin line across the whole monitor in each direction, through the pointer. |
| Highlight | The region you would get now: the window under the pointer, your drag, or a [typed size](#type-a-size). It is shown undimmed with a thin border in Shotgun's accent colour. Everything else stays dimmed. |
| Magnifier | The 15 by 15 pixels around the pointer, enlarged with a pixel grid, the centre pixel outlined. It sits below and to the right of the pointer and flips to the other side near the edges of the monitor. |
| Size label | Under the magnifier. The first line is the size of the highlight in pixels, for example `800 × 500` (a dash when there is none), or the size you are typing. The second line is the pointer's position in pixels and the colour of the pixel under it, for example `1520, 384   #1E1E1E`. |

All sizes and positions are physical screen pixels, whatever your display scaling. A region that says `800 × 500` gives an image of exactly 800 by 500 pixels.

## Drag a region

Press the left mouse button, drag, and release. The region is taken when you release. A drag can cross from one monitor to another.

A press that moves less than a few pixels counts as a click, which takes the [snapped window](#snap-to-a-window). A drag that ends up less than 2 pixels wide or high gives no region, and you can try again.

## Snap to a window

Move the pointer without pressing a button, and the window under it is highlighted. Click to take it.

- Shotgun snaps to whole top-level windows: the topmost window under the pointer wins.
- It uses the window's visible frame, without the invisible border Windows puts around it for resizing.
- A maximised window snaps to the monitor's work area, so the taskbar is not included.
- Hidden, minimised and click-through windows are skipped, and so are Shotgun's own windows.
- Over the desktop, or where there is no window, it snaps to the whole monitor under the pointer.

![The frozen screen with the pointer over a window, which is shown undimmed with its outline highlighted](images/overlay-snap.png)

The highlight glides from one window to the next as you move. It snaps to the windows that were on screen when you pressed the shortcut.

## Type a size

To capture an exact size, type it: the width, a separator and the height, for example `256x942`. You do not need to click anywhere first.

- The separator can be `x`, `X`, `×` or `*` (the `*` on the number pad works too). It must come after at least one digit, and only one separator counts.
- While you type, the size label shows what you have so far: `256`, then `256 × _`, then `256 × 942`.
- As soon as both sides are at least 2 pixels, a rectangle of that size follows the pointer. Its top-left corner is at the pointer, and it stays inside the screen: near the right or bottom edge it stops at the edge instead of hanging off it. A size larger than your desktop is cut down to fit.
- While the rectangle is shown, window snap is off.
- Click, or press **Enter**, to take the rectangle where it is.
- **Backspace** removes the last character.
- **Esc** clears what you typed and brings window snap back. A second **Esc** cancels the capture.

Until both sides are complete (`256x` alone, or a side below 2), what you typed is not a region: **Enter** still takes the snapped window.

Typing is ignored while you hold the mouse button down for a drag.

## Zoom in for exact pixels

When you need to start or end a drag on an exact pixel, zoom the frozen picture with the mouse wheel:

- Wheel up zooms in one step, wheel down zooms out one step. The steps are 1, 2, 4 and 8 screen pixels per captured pixel.
- **Shift**+wheel jumps straight to 8× (up) or back to 1× (down).
- The pixel under the pointer stays under the pointer, so you zoom around the spot you are looking at.
- Only the monitor under the pointer is zoomed. Pixels are shown as hard squares, with a grid at 4× and 8×.

While the view is zoomed, the magnifier is hidden (the view itself is the magnifier), and the size label moves next to the pointer and adds the zoom factor to its second line, for example `1520, 384   #1E1E1E   4×`.

Everything still works in captured pixels: a drag, a typed size, window snap and the arrow keys. A drag stays on the zoomed monitor and cannot cross to another one.

Zoom ends by itself: the moment a region is taken, the view is back at 1×. Zoom out to 1× first if you want to drag across monitors.

## Move the pointer with the keyboard

The arrow keys move the mouse pointer by 1 pixel, and with **Shift** by 10 pixels. Use them to line up the crosshair exactly, then press **Enter** or click. When the view is zoomed they move by one captured pixel.

## Confirm or cancel

| Key or button | What it does |
| --- | --- |
| Release after a drag | Takes the dragged region. |
| Click | Takes the typed-size rectangle if there is one, otherwise the snapped window (or the monitor over the desktop). |
| **Enter** | Takes the drag in progress, else the typed-size rectangle, else the snapped window. |
| **Esc** | Cancels a drag in progress, or clears a typed size. With nothing to clear, cancels the capture. |
| Right-click | Cancels the capture. |

Cancelling discards the frozen picture. Nothing is copied or saved.

## After you pick a region

What happens next depends on **Where the tools are**, on the **Capture** screen of [Settings](settings.md):

| Setting | What happens |
| --- | --- |
| **In the editor window** (the default) | The region opens in [the editor](editor.md). |
| **On the screen** | The toolbar is already on the frozen screen. Picking the region is the first step of [annotating on the screen](on-screen.md), and everything on this page works there too while you pick it. |
| **Off** | The region is copied and saved at once, and a notification says where it went. See [Clipboard and folder](output.md). |

## Multiple monitors, scaling and HDR

Every monitor is frozen at once, each showing its own part of the picture. The crosshair, magnifier and label are drawn on the monitor the pointer is on. A region can span monitors: drag across the edge between them. The editor then opens on the monitor that holds the centre of the region.

Shotgun works in physical pixels on every monitor, so a monitor at 150 % gives you all of its pixels, and the selection border is one pixel wide on each monitor. A region across a 100 % and a 150 % monitor is one image of their real pixels. Annotation sizes follow the scaling of the monitor the region is on (see [The editor](editor.md#colours-and-stroke-sizes)).

A monitor with HDR turned on is captured in HDR and converted to an ordinary image. Normal (SDR) content such as windows, text and photos keeps its colours exactly. Parts brighter than SDR white, such as HDR video highlights, are compressed into the brightest colours and keep their hue. In rare cases, when nothing at all moves on an HDR monitor at the moment of the capture, Shotgun waits a tenth of a second and then falls back to Windows' own conversion, which clips those highlights. [How it works](how-it-works.md) explains why.

## When the editor is still open

If you start a capture while the [editor](editor.md) still shows an earlier one:

- With nothing drawn and no crop, the editor closes and the new capture starts.
- With annotations or a crop, the capture does not start. The editor comes to the front and asks, at the top of the image, "Discard your edits?", with "Shortcut again for a new capture, Esc discards".

While that question shows:

| You press | What happens |
| --- | --- |
| The capture shortcut again, or **Discard** | The edits are discarded and the new capture starts. |
| **Esc** | The edits are discarded and the editor closes, without a new capture. |
| **Keep editing**, or any other key | The question goes away and you keep editing. |

[Annotating on the screen](on-screen.md#a-new-capture-while-annotating) follows the same rule.
