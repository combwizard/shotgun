# Annotate on the screen

When the tools are set to **On the screen**, there is no editor window. The toolbar appears on the frozen screen as soon as you press the capture shortcut, and you draw straight on the frozen picture. You choose what to keep with the **Region** tool, before or after you draw. The tools, keys, colours and sizes are those of [the editor](editor.md); this page covers what is different.

![Annotating on the frozen screen: a region with annotations inside it, the dimmed screen around it, and the toolbar at the top of the monitor](images/onscreen-light.png#only-light)
![Annotating on the frozen screen: a region with annotations inside it, the dimmed screen around it, and the toolbar at the top of the monitor](images/onscreen-dark.png#only-dark)

## Turn it on

1. Right-click the tray icon and choose **Settings**.
2. Open **Capture** (**Alt+1**).
3. Under **Where the tools are**, choose **On the screen**.

![The Capture screen of Settings: the capture shortcut and the three choices for where the tools are](images/settings-capture-light.png#only-light)
![The Capture screen of Settings: the capture shortcut and the three choices for where the tools are](images/settings-capture-dark.png#only-dark)

The next capture uses it. To go back, choose **In the editor window**.

## The toolbar

When you press the shortcut, the screens freeze exactly as in [Capture a region](capture.md), and a moment later the toolbar appears, centred at the top of the monitor the pointer is on. It is the editor's toolbar, with these differences:

- There is no grip and no zoom percentage: there is no window to move or zoom.
- **Crop** is called **Region** here, with the same key, **C**.
- **Copy** and **Save** close the frozen screen when they are done. Their tooltips say "Copy and close" and "Save and close" ("Copy, save and close" and "Save, copy and close" when they [do both](#finish)): the frozen screen cannot stay over your desktop.
- **Copy**, **Save** and **Done** are dimmed until there is a region. Their keys still work; see [Finish](#finish).
- **Close** is **Esc**, and a right-click does the same.

The toolbar never takes the keyboard focus. Typing, keys and the input method stay with the frozen screen.

### Where it sits

- It follows the pointer. Move the pointer to another monitor and the toolbar moves there, at the top of that monitor's work area, at that monitor's scaling. On a narrow monitor it uses two rows, as under the editor window.
- It stays put while you drag. While a mouse button is held, for a region or an annotation, the toolbar stays on its monitor.
- It gets out of the way. When the pointer comes close to the toolbar during a drag, or the region covers it, the toolbar moves to the bottom of the work area, if that spot is free. It goes back up only when the pointer or the region reaches it down there. It never moves back on its own, so it does not flicker.
- Hovering over the toolbar without a button held never moves it, and neither does the window highlight while you pick a region.

## The Region tool

Every capture starts with the **Region** tool, whatever tool you used last.

Before there is a region, it works exactly like [picking a region](capture.md) on the plain frozen screen:

- Drag a rectangle, or hover over a window and click it. Over the desktop, a click takes the monitor.
- Type a size such as `256x942`, zoom with the wheel, move the pointer with the arrow keys.
- The crosshair, magnifier and size label are shown, and the screen is dimmed outside the highlight.

While you pick, digits and **X** go to the typed size. So the stroke keys **1**, **2**, **3** and the **Pixelate** key **X** do nothing until a region exists; click those on the toolbar until then. The other tool keys work.

Once there is a region, the tool adjusts it, like **Crop** in the editor:

| Action | What it does |
| --- | --- |
| Drag a handle | Resizes the region. |
| Drag inside | Moves the region. |
| Drag outside | Draws a new region in place of the old one. |
| Double-click inside | Removes the region. You are back to picking, with window snap. |

The region's size is shown on its edge, for example `720 × 420`. Picking, moving and resizing the region are edits like any other: **Ctrl+Z** undoes them.

Zoom ends the moment a region exists. From then on the frozen screen stays at 1:1, so what you see is what is saved, pixel for pixel.

With any other tool active, the region is shown without its handles and size, and the crosshair and magnifier are hidden. Press **C** to adjust the region again.

## Draw before you pick a region

You do not have to pick a region first. Choose any tool (click it on the toolbar or press its key) and draw anywhere on the frozen screen. Then pick the region around what you drew with **Region**.

While you draw with no region yet, the frozen screen is shown undimmed, so you can see what you are drawing. With the **Region** tool active it is dimmed, as when picking.

## What is dimmed

Once there is a region, everything outside it is dimmed, annotations included. What is not dimmed is exactly what is saved.

An annotation that ends up partly or wholly outside the region is kept: it is still shown (dimmed) and stays in the undo history. The saved image cuts it off at the edge of the region. Move or resize the region to bring it back in.

## Finish

| Key | Button | What it does |
| --- | --- | --- |
| **Enter** | **Done** | Sends the image to every output that is on, as **Done** in the editor does, then closes the frozen screen. |
| **Ctrl+C** | **Copy** | Copies the image to the clipboard, and saves it too if **Copy also saves** is on, then closes. |
| **Ctrl+S** | **Save** | Saves the image to the folder, and copies it too if **Save also copies** is on, then closes. |

A notification follows, as after **Done** in the editor: see [What Done does](editor.md#what-done-does). Text you are typing is finished first. **Copy also saves** and **Save also copies** are on the **Output** screen of [Settings](settings.md#output), and are off by default.

Without a region the buttons are dimmed, but the keys work: they take what a click would take at that moment, the window under the pointer, or the monitor over the desktop. If you are dragging out a region, they take that drag.

## Esc and right-click

A right-click does what **Esc** does. Each press does the first of these that applies:

1. A drag in progress (a region or an annotation) is cancelled.
2. A typed size is cleared.
3. Text you are typing is finished.
4. With no annotations, the frozen screen closes without asking, even if there is a region.
5. With annotations, the toolbar asks "Discard your edits?", with "Esc again to discard" and two buttons, **Keep editing** and **Discard**.

While the question shows, **Esc** (or a right-click, or **Discard**) discards everything and closes. **Keep editing**, a click on the frozen screen or any other key hides the question, and the key does what it normally does. **Shift**, **Ctrl** and **Alt** on their own do not answer it.

**Alt+F4** on the frozen screen does the same as **Esc**.

## A new capture while annotating

If you press the capture shortcut (or choose **Capture region** in the tray menu) while the frozen screen is up:

- With no annotations, the frozen screen closes and a new capture starts with a fresh picture.
- With annotations, the capture does not start. The toolbar asks "Discard your edits?", with "Shortcut again for a new capture, Esc discards". The shortcut again, or **Discard**, discards your annotations and starts the new capture. **Esc** discards them and closes without a new capture. Any other key keeps editing.

This is the same rule as for the [editor window](capture.md#when-the-editor-is-still-open).

## Regions across monitors

A region can span monitors: drag across the edge between them, or move or resize the region across it. Each monitor shows its part, and the toolbar follows the pointer. The saved image is one picture of the real pixels of both.

Annotation sizes follow one display scaling for the whole capture, as in the editor window. It is fixed when you draw the first annotation: the scaling of the monitor that holds the centre of the region, or, if there is no region yet, of the monitor you draw on. On a region across a 100 % and a 150 % monitor, a stroke therefore has the same width in pixels on both.

## Limits

- The magnifier shows the frozen screen without your annotations.
- While **Region** is active, its handles and size label sit on the region's edge. Switch to another tool to see the edge unobstructed.
- The toolbar only uses the top and the bottom of a monitor. A region that covers both, such as a whole monitor, stays partly under it. The toolbar is not part of the saved image.
- There is no zoom, fit or pan once a region exists. To zoom into a large image, use the [editor window](editor.md#zoom-and-pan) instead.
- The first capture of this kind after Shotgun starts shows its toolbar a few milliseconds later than the next ones.
- Windows high-contrast themes are not followed: the toolbar, frozen screen and notifications keep Shotgun's own colours.
