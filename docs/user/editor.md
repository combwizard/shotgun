# The editor

After you pick a region, the editor opens with it, ready to mark up. It has eleven tools, eight colours and three stroke sizes, unlimited undo, zoom and crop. **Enter** finishes and sends the image to the clipboard and the folder. This page describes the editor window, the default. To draw on the frozen screen instead, see [Annotate on the screen](on-screen.md); the tools and keys are the same.

![The editor window with an annotated capture and the toolbar below it](images/editor-light.png#only-light)
![The editor window with an annotated capture and the toolbar below it](images/editor-dark.png#only-dark)

## Where it opens

The editor opens on the monitor that holds the centre of your region, centred in that monitor's work area (the screen without the taskbar). It is a borderless window with rounded corners, and it shows the image at its real size: one pixel of the image on one pixel of the screen.

If the image is wider or taller than 80 % of the work area, the view is scaled down to fit and the toolbar shows the zoom, for example `53%`. The image itself keeps every pixel. See [Zoom and pan](#zoom-and-pan).

What you see in the editor is exactly what is saved. The annotations on screen are drawn by the same code that draws the exported image.

## The toolbar

The toolbar floats below the editor, centred. If there is no room below, it goes above; if there is no room above either, it sits over the bottom of the image. It never takes the keyboard focus, so clicking it leaves typing and shortcuts in the editor.

![The editor toolbar: the grip, the eleven tools, eight colours, three stroke sizes, undo, redo, the zoom percentage, Copy, Save, Done and Close](images/toolbar-light.png#only-light)
![The editor toolbar: the grip, the eleven tools, eight colours, three stroke sizes, undo, redo, the zoom percentage, Copy, Save, Done and Close](images/toolbar-dark.png#only-dark)

From left to right:

| Group | Controls |
| --- | --- |
| Grip | The dotted handle at the left end. Drag it to move the editor; the toolbar follows. |
| Tools | **Select**, **Rectangle**, **Ellipse**, **Line**, **Arrow**, **Pen**, **Highlighter**, **Text**, **Step counter**, **Pixelate**, **Crop**. The active tool is highlighted. |
| Colours | Eight swatches. A ring marks the current one. |
| Stroke sizes | **Thin**, **Medium**, **Thick**. |
| Undo, Redo | Dimmed when there is nothing to undo or redo. |
| Zoom | The zoom percentage. Click it to switch between fit and 100 %. |
| Outputs | **Copy** (to the clipboard), **Save** (to the folder), **Done** (the check mark), **Close** (the cross). |

Every button has a tooltip with its name, its key and a short hint. The **Done** tooltip says what **Done** will do with your current output settings, for example "Copy and save, then close".

On a narrow screen, where the toolbar does not fit on one row (a 1366x768 laptop at 125 % scaling, for example), the colours and stroke sizes move to a second row. Every control is still there.

## Tools

Pick a tool on the toolbar or press its key. The first capture after Shotgun starts opens with **Rectangle**; after that the editor starts with the tool you used last.

| Tool | Key | Use |
| --- | --- | --- |
| **Select** | **V** | Click an annotation to select it, drag to move it, drag a handle to resize it. See [Select, move, resize and delete](#select-move-resize-and-delete). |
| **Rectangle** | **R** | Drag a box. Hold **Shift** for a square. |
| **Ellipse** | **E** | Drag an ellipse. Hold **Shift** for a circle. |
| **Line** | **L** | Drag a straight line. Hold **Shift** for 45-degree steps. |
| **Arrow** | **A** | Drag from the tail to the head. Hold **Shift** for 45-degree steps. |
| **Pen** | **P** | Draw freehand. The stroke is smoothed. |
| **Highlighter** | **H** | Drag a marker rectangle over text. Dark text under it stays dark and readable. |
| **Text** | **T** | Click where the text goes, then type. See [Text](#text). |
| **Step counter** | **N** | Click to place a numbered circle: 1, then 2, then 3. Deleting one renumbers the rest. |
| **Pixelate** | **X** | Drag over something private to turn it into coarse blocks. See [Pixelate](#pixelate). |
| **Crop** | **C** | Drag the edges of the final image. See [Crop](#crop). |

With **Rectangle**, **Ellipse**, **Line**, **Arrow**, **Highlighter** and **Pixelate**, a click without a drag creates nothing. **Text** and **Step counter** are placed with a click.

## Colours and stroke sizes

The eight colours, in toolbar order:

| Swatch | Key |
| --- | --- |
| Accent colour (the colour of the capture frame) | **Shift+1** |
| Red | **Shift+2** |
| Orange | **Shift+3** |
| Yellow | **Shift+4** |
| Green | **Shift+5** |
| Purple | **Shift+6** |
| Black | **Shift+7** |
| White | **Shift+8** |

**]** steps to the next colour and **[** to the previous one.

The highlighter cannot use white or black as they are: white would not show, and black would hide the text. The white swatch therefore draws a classic yellow marker, and black a light grey one.

The stroke sizes are **Thin** (**1**), **Medium** (**2**) and **Thick** (**3**). One size sets several things:

| | Thin | Medium | Thick |
| --- | --- | --- | --- |
| Line width (box, ellipse, line, arrow, pen) | 2 px | 4 px | 8 px |
| Text size | 16 px | 24 px | 36 px |
| Step counter circle, across | 22 px | 30 px | 40 px |
| Pixelate block | 10 px | 16 px | 24 px |

These are the sizes on a monitor at 100 % scaling. On a monitor at 150 % they are one and a half times as large, so annotations look the same size as the rest of the screen. The scaling used is that of the monitor the capture came from; on a region across monitors, one scaling applies to the whole image.

A colour or size you pick applies to:

- new annotations,
- the selected annotation,
- the text you are typing,
- a shape you are drawing right now (pick with the keyboard while you drag).

It changes only what that kind of annotation shows: a stroke size does nothing to a highlighter, and a colour does nothing to a pixelate area, and neither adds an undo step. Restyling an annotation is one undo step. A pick made while you drag belongs to the same step as the drag.

A new box, ellipse, line, arrow, pen stroke, highlighter or pixelate area stays selected after you draw it, so a colour you pick right away restyles it.

When the active tool does not use colour or size and nothing is selected, the colours or sizes on the toolbar are dimmed. They still work.

Shotgun remembers the last colour and size you picked for the next capture. They are the **Colour** and **Stroke** defaults on the **Editor** screen of [Settings](settings.md), so picking in the editor changes those rows too.

## Select, move, resize and delete

With **Select** (**V**):

- Click an annotation to select it. Where annotations overlap, the topmost wins. Boxes and ellipses are picked by their outline, so what lies inside them stays clickable; once one is selected, you can grab it anywhere inside.
- Drag a selected annotation to move it. Hold **Shift** to move along one axis only.
- Drag a handle to resize. The handle keeps its distance from the pointer, so grabbing it slightly off centre does not make the shape jump. A click on a handle without moving changes nothing.
- **Delete** or **Backspace** removes the selected annotation.
- **Arrow keys** move it by 1 pixel, with **Shift** by 10.
- Double-click a text to edit it, even when a box or a highlighter lies over it.
- Click empty space to select nothing.

The handles of a selected annotation also work while a drawing tool is active, so you can resize a shape right after drawing it without switching to **Select**.

## Text

With **Text** (**T**), click where the text should go and type. The click marks the middle of the first line.

| Key | While typing |
| --- | --- |
| **Enter** | Finishes the text. |
| **Shift+Enter** | Starts a new line. |
| **Esc** | Finishes the text (it keeps what you typed). |
| **Backspace**, **Delete** | Deletes a character; with **Ctrl**, a word. |
| **Left**, **Right** | Moves the caret; with **Ctrl**, by a word. |
| **Up**, **Down** | Moves the caret a line up or down. |
| **Home**, **End** | Moves the caret to the start or end of the line. |
| **Ctrl+Z** | Throws away the text you are typing. |

A click inside the text moves the caret there. A click anywhere else finishes the text and goes on with the active tool.

Any character works: accents, other scripts through an input method (IME), emoji. Text uses Segoe UI Variable; characters it does not have come from other Windows fonts.

To change a text later, click it with **Text** or double-click it with **Select**. This works even when a box, an arrow or a highlighter lies over it.

While you type, letter and digit keys type text instead of switching tools or sizes. **Ctrl+C** and **Ctrl+S** still work: the text is finished first, then copied or saved with the rest.

## Pixelate

**Pixelate** (**X**) replaces an area with coarse blocks. Each block is the average of the original pixels under it. It is meant for passwords, names and anything else you must not share:

- It is destructive in the saved image. The PNG holds only the blocks; the original pixels are not in the file and cannot be recovered from it.
- It reads only the captured pixels, never other annotations. An arrow drawn over a password does not leak into the blocks.
- The stroke size sets the block size, never less than 10 pixels. Blocks at the edges are never thinner than the others: leftover pixels are spread over the blocks.
- Colour has no effect on it.

In the editor you can still move, resize, delete or undo a pixelate area like any annotation, until you finish.

## Crop

**Crop** (**C**) sets the bounds of the final image. Everything outside them is shaded in the editor and left out of the saved image, annotations included.

- Drag to set the crop. Hold **Shift** for a square. A drag that comes back to where it started crops nothing.
- Drag inside the crop to move it.
- Drag a handle to resize it.
- Double-click inside the crop to remove it and get the whole image back.

The crop is applied when you finish. Until then it is an edit like any other: undo takes it back, and **Esc** asks before it throws it away.

## Undo and redo

**Ctrl+Z** undoes, **Ctrl+Y** or **Ctrl+Shift+Z** redoes, and the toolbar has a button for each. There is no limit while the editor is open. Drawing, moving, resizing, deleting, restyling, editing text and cropping are each one step.

While you are typing a text, **Ctrl+Z** throws away that text and **Ctrl+Y** does nothing.

## Zoom and pan

The editor opens at fit, which is 100 % whenever the image fits. Zoom changes only the view, never the image.

| Key or mouse | What it does |
| --- | --- |
| **Ctrl+0** | Fit the image into the window (never above 100 %). |
| **Ctrl+1** | 100 %: one image pixel on one screen pixel. |
| **Ctrl+Plus**, **Ctrl+Minus** | Zoom in or out one step. |
| **Ctrl**+wheel | Zoom in or out one step around the pointer. |
| Zoom percentage on the toolbar | Switch between fit and 100 %. |
| Wheel | Scroll up and down. |
| **Shift**+wheel | Scroll left and right. |
| Middle-button drag | Pan in any direction. |

Zoom goes from 10 % to 1600 %. At 100 % and above, pixels are shown as hard squares.

## Finish

| Key | Button | What it does |
| --- | --- | --- |
| **Enter** | **Done** | Sends the image to every output that is on, then closes the editor. See [What Done does](#what-done-does). |
| **Ctrl+C** | **Copy** | Copies the image to the clipboard, and saves it too if **Copy also saves** is on. The editor stays open. |
| **Ctrl+S** | **Save** | Saves the image to the folder, and copies it too if **Save also copies** is on. The editor stays open. |
| **Esc** | **Close** | Closes the editor without copying or saving. With annotations or a crop it asks first. |

**Copy** and **Save** work even when **Copy to the clipboard** or **Save to a folder** is turned off in Settings. They show a short note at the bottom of the editor instead of a notification: "Copied to clipboard", "Saved" followed by the file name, or "Saved locally, will retry" when the folder cannot be reached.

To make either key do both, turn on **Save also copies** or **Copy also saves** on the **Output** screen of [Settings](settings.md#output). Both are off by default. The button's tooltip then says so, and the note reports both results: "Copied to clipboard. Saved" followed by the file name. With **Copy also saves** on, every **Ctrl+C** writes a new file.

Text you are typing is finished first, and a shape you are dragging is dropped. The image is exported as you see it.

**Esc** while you are dragging a shape only drops that shape, and **Esc** while you are typing finishes the text; neither closes the editor. **Alt+F4** on the editor does the same as **Esc**.

### Discard your edits?

If you press **Esc** (or **Close**) after drawing something or cropping, the editor does not close. A bar at the top of the image asks "Discard your edits?", with "Esc again to discard" and two buttons, **Keep editing** and **Discard**.

| You press | What happens |
| --- | --- |
| **Esc** again, or **Discard** | The editor closes and the edits are gone. Nothing is copied or saved. |
| **Keep editing**, or any other key | The bar goes away and you keep editing. The key also does what it normally does. |

**Shift**, **Ctrl** and **Alt** on their own do not answer the question.

The same bar appears when you start a new capture while the editor has edits. See [When the editor is still open](capture.md#when-the-editor-is-still-open).

## What Done does

**Done** follows the two switches on the **Output** screen of [Settings](settings.md). Its tooltip says which case applies:

| Copy to the clipboard | Save to a folder | **Done** tooltip | Notification |
| --- | --- | --- | --- |
| On | On | "Copy and save, then close" | **Saved**, with the path and "Also copied to the clipboard" |
| On | Off | "Copy to the clipboard, then close" | **Copied to the clipboard**, "Paste it anywhere" |
| Off | On | "Save to the folder, then close" | **Saved**, with the path |
| Off | Off | "Close (copying and saving are off in Settings)" | None |

The image is encoded to PNG once, and the clipboard and the file get the same bytes. The clipboard comes first, then the file is written on this PC and moved to the folder in the background. If that takes long, the notification first says **Saving...**; if the folder cannot be reached, it says **Saved locally, will retry**. [Clipboard and folder](output.md) explains each notification.
