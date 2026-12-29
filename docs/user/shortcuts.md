# Keyboard shortcuts

This page lists every key Shotgun knows, grouped by where it works. The pages on [capturing](capture.md), [the editor](editor.md) and [annotating on the screen](on-screen.md) explain each one in context.

## Anywhere

| Key | What it does |
| --- | --- |
| **Ctrl+PrtScn** | Starts a capture, from any program. This is the default capture shortcut; change it on the **Capture** screen of [Settings](settings.md). |

## Picking a region

On the frozen screen while you pick a region, and with the **Region** tool when [annotating on the screen](on-screen.md) before a region exists.

| Key or mouse | What it does |
| --- | --- |
| Drag | Selects a region. |
| Click | Takes the typed-size rectangle, or the window under the pointer, or the monitor over the desktop. |
| Digits, then `x` (or `X`, `×`, `*`), then digits | Types an exact size, for example `256x942`. |
| **Backspace** | Removes the last character of the typed size. |
| Wheel | Zooms the view in or out: 1×, 2×, 4×, 8×. |
| **Shift**+wheel | Jumps to 8× or back to 1×. |
| **Left**, **Right**, **Up**, **Down** | Moves the pointer by 1 pixel. |
| **Shift**+arrow | Moves the pointer by 10 pixels. |
| **Enter** | Takes the drag in progress, else the typed-size rectangle, else the window under the pointer. |
| **Esc** | Cancels a drag or clears a typed size. With nothing to clear, cancels the capture (on the screen: closes, or asks first if you have drawn something). |
| Right-click | Cancels the capture (on the screen: the same as **Esc**). |
| **Alt+F4** | The same as **Esc** on the frozen screen. |

## The editor and on-screen tools

These work in the editor window and when annotating on the screen, unless the table says otherwise.

**Tools**

| Key | Tool |
| --- | --- |
| **V** | Select |
| **R** | Rectangle |
| **E** | Ellipse |
| **L** | Line |
| **A** | Arrow |
| **P** | Pen |
| **H** | Highlighter |
| **T** | Text |
| **N** | Step counter |
| **X** | Pixelate |
| **C** | Crop (**Region** on the screen) |

**Colour and stroke size**

| Key | What it does |
| --- | --- |
| **Shift+1** to **Shift+8** | Picks a colour: accent, red, orange, yellow, green, purple, black, white. |
| **]** | Next colour. |
| **[** | Previous colour. |
| **1**, **2**, **3** | Thin, medium or thick stroke. |

A pick restyles the selected annotation, the text being typed or the shape being drawn. While you pick a region on the screen, digits and **X** go to the typed size instead.

**Editing**

| Key or mouse | What it does |
| --- | --- |
| **Ctrl+Z** | Undo. |
| **Ctrl+Y**, **Ctrl+Shift+Z** | Redo. |
| **Delete**, **Backspace** | Removes the selected annotation. |
| Arrow keys | Move the selected annotation by 1 pixel. |
| **Shift**+arrow | Move it by 10 pixels. |
| **Shift** while drawing | Square, circle, or 45-degree steps for lines and arrows. |
| **Shift** while moving | Moves along one axis only. |
| Double-click a text (**Select**) | Edits it. |
| **Esc** while dragging | Drops the shape or the move in progress. |

**Finishing**

| Key | Editor window | On the screen |
| --- | --- | --- |
| **Enter** | **Done**: every output that is on, then closes. | The same, then the frozen screen closes. |
| **Ctrl+C** | Copies to the clipboard, stays open. | Copies, then closes. |
| **Ctrl+S** | Saves to the folder, stays open. | Saves, then closes. |
| **Esc** | Closes. With annotations or a crop, asks "Discard your edits?" first. | Closes. With annotations, asks first. |
| **Alt+F4** | The same as **Esc**. | The same as **Esc**. |

**Ctrl+C** also saves when **Copy also saves** is on, and **Ctrl+S** also copies when **Save also copies** is on. Both are in [Settings](settings.md#output), off by default.

**While "Discard your edits?" shows**

| Key | What it does |
| --- | --- |
| **Esc** | Discards the edits and closes. |
| The capture shortcut | Discards the edits and starts a new capture (only when the question came from a new capture). |
| Any other key | Hides the question and does what it normally does. **Shift**, **Ctrl** and **Alt** alone do not count. |

**Zoom and pan (editor window only)**

| Key or mouse | What it does |
| --- | --- |
| **Ctrl+0** | Fit the image into the window. |
| **Ctrl+1** | 100 %. |
| **Ctrl+Plus**, **Ctrl+Minus** | Zoom in or out one step. |
| **Ctrl**+wheel | Zoom around the pointer. |
| Wheel | Scroll up and down. |
| **Shift**+wheel | Scroll left and right. |
| Middle-button drag | Pan. |

## Text being typed

While a text box is open (after a click with **Text**), keys edit the text. Letters, digits and symbols are typed, not taken as tool or colour keys.

| Key | What it does |
| --- | --- |
| **Enter** | Finishes the text. |
| **Shift+Enter** | New line. |
| **Esc** | Finishes the text, keeping it. |
| **Backspace**, **Delete** | Deletes the character before or after the caret. |
| **Ctrl+Backspace**, **Ctrl+Delete** | Deletes the word before or after the caret. |
| **Left**, **Right** | Moves the caret by a character. |
| **Ctrl+Left**, **Ctrl+Right** | Moves the caret by a word. |
| **Up**, **Down** | Moves the caret a line up or down. |
| **Home**, **End** | Moves the caret to the start or end of the line. |
| **Ctrl+Z** | Throws away the text being typed. |
| **Ctrl+Y** | Does nothing while typing. |
| **Ctrl+C**, **Ctrl+S** | Finish the text, then copy or save as usual. |

## The Settings window

| Key | What it does |
| --- | --- |
| **Alt+1** | Capture |
| **Alt+2** | Output |
| **Alt+3** | Editor |
| **Alt+4** | General |
| **Alt+5** | Status |
| **Ctrl+Z** | Undoes the last change made in the window. Inside a text box, the box handles it itself. |
| **Ctrl+Y**, **Ctrl+Shift+Z** | Redoes it. Inside a text box, the box handles it itself. |
| **Tab**, **Shift+Tab** | Moves between controls. The rail, "On this page" and each group of choice cards are one stop each. |
| Arrow keys, **Home**, **End** | Move within the rail, "On this page" or a group of choice cards. |
| **Enter** or **Space** on the shortcut field | Starts recording a new capture shortcut. |
| **Esc** | Cancels a recording or an edit in progress. It does not close the window. |

Use the digit row for **Alt+1** to **Alt+5**; the number pad is left to Windows. While the shortcut field records, every key goes to it, including **Alt** with a digit and **Ctrl+Z**.
