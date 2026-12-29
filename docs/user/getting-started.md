# Getting started

This page takes you through your first capture with the default settings, then two settings you may want to change: the save folder, and where the drawing tools are. It assumes Shotgun is running, with its icon in the tray. If not, see [Install and uninstall](install.md).

## Your first capture

1. Press **Ctrl+PrtScn**. All your screens freeze and dim, and the pointer becomes a crosshair. Next to it a magnifier shows the pixels under the pointer, and a label shows the size of what you are about to pick.
2. Pick what to capture. Either drag a rectangle, or move the pointer over a window until its outline lights up and click. Over the desktop, a click takes the whole monitor.
3. The editor opens with your region at its real size, with a toolbar below it. The **Rectangle** tool is ready: drag over the image to draw a box. Press **A** for an arrow, **T** for text (click, then type) or **X** to pixelate something private. Every tool is on the toolbar, and its tooltip shows its key.
4. Press **Enter**, or click **Done** (the check mark) on the toolbar.

To give up at any point, press **Esc**. On the frozen screen a right-click does the same. In the editor, **Esc** asks "Discard your edits?" first if you have drawn something; press **Esc** again to discard.

![The frozen, dimmed screen with a region being dragged, the size label and the magnifier next to the pointer](images/overlay.png)

[Capture a region](capture.md) has every way of picking a region, including typing an exact size and zooming in. [The editor](editor.md) covers all eleven tools.

## Where the image went

**Done** sends the image to two places:

- **The clipboard.** Paste it with **Ctrl+V** into a chat, a document or an email. It is there as PNG and as a bitmap, so it pastes into almost anything.
- **A folder.** It is saved as a PNG in `Pictures\Shotgun` in your user profile, named after the date and time, for example `2026-11-12_14-03-27.png`.

A notification appears at the bottom right of your main screen: a thumbnail, **Saved**, the full path of the file and "Also copied to the clipboard". Click it to open Explorer with the file selected. It hides after 4 seconds, but stays while the pointer is over it.

![The Saved notification with a thumbnail of the capture, the file path and the note that it was also copied to the clipboard](images/toast-saved-light.png#only-light)
![The Saved notification with a thumbnail of the capture, the file path and the note that it was also copied to the clipboard](images/toast-saved-dark.png#only-dark)

Shotgun writes the file on this PC first and then moves it to the folder in the background, so a slow network share never makes you wait. If the folder cannot be reached, the notification says "Saved locally, will retry" and Shotgun keeps trying. [Clipboard and folder](output.md) explains this.

To open the folder later, right-click the tray icon and choose **Open save folder**.

## Choose a save folder

1. Right-click the tray icon and choose **Settings**.
2. Open **Output** in the rail on the left (or press **Alt+2**).
3. Under **Folder**, type a path into **Folder**, or click **Browse** and pick one. A network share works too, for example `\\server\share\Screenshots`.

![The Output screen of Settings: Copy to the clipboard, Save to a folder, the folder, the file name pattern and Give up after](images/settings-output-light.png#only-light)
![The Output screen of Settings: Copy to the clipboard, Save to a folder, the folder, the file name pattern and Give up after](images/settings-output-dark.png#only-dark)

The line under the field tells you whether Shotgun can reach the folder. There is no Save button: every change applies at once, and **Undo** in the top bar (**Ctrl+Z**) takes it back while the window is open.

On the same screen you can turn off **Copy to the clipboard** or **Save to a folder**, make **Ctrl+S** also copy or **Ctrl+C** also save in the editor, and change the **File name** pattern. See [File names](file-names.md) for the pattern and [Settings](settings.md) for every row.

## Choose where the tools are

By default the tools are in a separate editor window. Open **Capture** in Settings (**Alt+1**) and pick one of the three cards under **Where the tools are**:

| Choice | What happens after you pick a region |
| --- | --- |
| **In the editor window** | The region opens in the [editor](editor.md). This is the default. |
| **On the screen** | The toolbar appears on the frozen screen itself, and you draw right there. You can even draw first and pick the region afterwards. See [Annotate on the screen](on-screen.md). |
| **Off** | No tools. The region is copied and saved right away. |

The same screen has the **Capture shortcut**. Click **Record**, press the keys you want, and the new shortcut works at once.

## Next steps

- [Keyboard shortcuts](shortcuts.md) lists every key on one page.
- [Launch at sign-in](install.md#launch-at-sign-in) starts Shotgun with Windows.
- If the shortcut does nothing, see [Troubleshooting](troubleshooting.md).
