# Clipboard and folder

When you press **Done** in the editor, finish on the screen, or pick a region with **Annotate** set to **Off**, Shotgun delivers the image. This page explains what happens then: the clipboard, the save folder, the toast that reports the result, and what Shotgun does when the folder is slow or unreachable.

Both destinations are set on the **Output** screen of [Settings](settings.md#output). File names have [their own page](file-names.md).

## The order of events

1. The image is encoded as a PNG file once. The clipboard and the folder get exactly the same bytes.
2. If **Copy to the clipboard** is on, the image goes to the clipboard. This finishes before anything is written to disk.
3. If **Save to a folder** is on, the image is written to a folder on this PC (the spool) and then moved to your save folder in the background.
4. A toast at the bottom right of the screen says what happened.

If both **Copy to the clipboard** and **Save to a folder** are off, nothing is kept and no toast appears. The Output screen warns about this: "With both the clipboard and the folder off, a capture is not kept anywhere."

## The clipboard

The image pastes as a picture into any app that takes images. Shotgun puts two copies on the clipboard:

| Copy | Used by |
| --- | --- |
| PNG | Apps that read PNG get the exact bytes of the saved file. |
| Bitmap | Every other app. It is flattened on white, so an app that does not understand transparency never shows black. |

Screen captures have no transparent pixels, so both copies show the same picture. Shotgun writes no other clipboard formats. Windows adds the older bitmap formats by itself.

Handing a large image to Windows takes time (a 4K image is about 58 MB of bitmap data). Shotgun does this on a thread of its own, so the rest of the app never waits for it.

## The save folder

Unless you set another folder, images go to `Pictures\Shotgun`: a folder named `Shotgun` inside your Windows **Pictures** folder. It is created at the first save. Any full path works, including a network share such as `\\server\share\Screenshots`. Set it under **Settings > Output > Folder**.

Saving never writes straight into the save folder. Shotgun:

1. Writes the PNG into the spool folder on this PC, `%LOCALAPPDATA%\Shotgun\spool`. This takes a fraction of a second, even for a share that does not answer.
2. Moves it to the save folder on a background worker. The file is first copied under a temporary name, such as `.2026-11-12_14-03-22.0f3c...tmp`, and then renamed, so nobody watching the folder ever sees half a file.
3. Deletes the spool copy once the file is in place.

A name that is already taken gets `-1`, `-2` and so on: `2026-11-12_14-03-22-1.png`. Shotgun never overwrites a file. See [File names](file-names.md#collisions).

## The toast

![The Saved toast at the bottom right of the screen, with a thumbnail of the capture, the word Saved and the full path of the file](images/toast-saved-light.png#only-light)
![The Saved toast at the bottom right of the screen, with a thumbnail of the capture, the word Saved and the full path of the file](images/toast-saved-dark.png#only-dark)

The toast is a small window at the bottom right of the primary monitor's work area. It shows a thumbnail of the image, a status line and the file's path.

- It never takes the keyboard focus, so whatever you were typing in keeps it.
- A result toast hides after 4 seconds. Hovering over it keeps it open, and shows a **Dismiss** button at its top right.
- A click on a toast that names a file opens Explorer with that file selected, and hides the toast.
- A button on a toast does its job and hides the toast.
- One toast shows at a time. A new result replaces a result on screen at once; any other toast waits until the one on screen has gone.
- With animations turned off in Windows, the toast appears in place instead of sliding in.

### What each toast means

| Title | Second line | Meaning |
| --- | --- | --- |
| **Saved** | The file's full path | The file is in the save folder. A third line says "Also copied to the clipboard" when the image went to the clipboard too. |
| **Copied to the clipboard** | Paste it anywhere | The image went only to the clipboard, and the copy worked. |
| **Saving...** | The save folder | The move is taking longer than 0.4 seconds. The toast stays and turns into **Saved** or **Saved locally, will retry** when the move ends. |
| **Saved locally, will retry** | Could not reach *folder* | The image is safe in the spool and Shotgun keeps trying. The third line gives the reason, for example "The folder did not respond within 10 s". See [below](#when-the-folder-is-slow-or-unreachable). |
| **Saved a waiting image** | The file's full path | An image that was waiting in the spool reached the save folder. |
| **Saved 3 waiting images** | The last file's path | Several waiting images arrived at about the same time. A third line such as "2 still waiting" says how many are left. |
| **Could not copy to the clipboard** | The reason | Another program may be holding the clipboard. When the image was also saved, this appears as the third line of the folder's toast instead: "Could not copy to the clipboard: ..." |
| **Could not save** | The reason | The image could not be written to the spool on this PC, or a waiting image was deleted from the spool before it was moved. Nothing will be retried. |

![The Saved locally, will retry toast, with a thumbnail, the folder that could not be reached, the reason, and an Open spool folder button](images/toast-retry-light.png#only-light)
![The Saved locally, will retry toast, with a thumbnail, the folder that could not be reached, the reason, and an Open spool folder button](images/toast-retry-dark.png#only-dark)

**Saved locally, will retry** has an **Open spool folder** button. It opens the spool folder in Explorer with the waiting image selected. A click elsewhere on that toast does the same.

### Copy and Save inside the editor window

In the editor window, **Ctrl+C** copies and **Ctrl+S** saves without closing the editor. They show a short note inside the editor instead of a toast: "Copied to clipboard", "Saved" followed by the file name, "Saved locally, will retry", "Copy failed" or "Save failed".

Turn on **Copy also saves** or **Save also copies** in [Settings](settings.md#output) to make that key do both. The note then has a sentence for each, such as "Copied to clipboard. Saved" followed by the file name. If the move to the folder takes longer than 0.4 seconds, it says "Copied to clipboard. Saving..." first, and you can already paste the image.

When you work [on the screen](on-screen.md), **Ctrl+C** and **Ctrl+S** close the overlay and the normal toast follows.

## When the folder is slow or unreachable

A network share can be asleep, offline or slow. None of that holds you up: the image is safe on this PC before the move to the share starts, and nothing in the app waits for the share.

### The timeout

One move may take at most 10 seconds. After that the image stays in the spool and you get **Saved locally, will retry**. Change the limit with **Settings > Output > Give up after**, from 1 to 120 seconds. A new value applies to the next attempt of every waiting image, including **Retry now**.

A move that went past the limit is not stopped. It keeps running in the background and may still finish; if it does, you get **Saved a waiting image**. While it hangs, Shotgun starts no other move to that folder.

### When Shotgun tries again

A waiting image is tried again:

- 30 seconds after the first failure, then after 2 minutes, then after 10 minutes, then every 10 minutes.
- At once when another image reaches the same folder, because the folder is evidently back.
- At once every time Shotgun starts.
- At once when you click **Retry now**.

Quitting Shotgun is safe. Waiting images stay in the spool and are tried again at the next start.

### Seeing what is waiting

| Where | What it shows |
| --- | --- |
| Tray icon tooltip | A second line such as "2 images waiting to be saved". |
| Tray menu | **Open spool folder**, shown only while images are waiting. |
| **Settings > Output**, **Waiting on this PC** | How many images wait and for which folder, when the next try is, and the last error. For example: "1 image is waiting to be moved to `\\server\share\Screenshots`. Next try at 14:03:22. Last error: The folder did not respond within 10 s." The row has **Open spool folder** and **Retry now**. With nothing waiting it says "Nothing waiting". |
| **Settings > Status**, **Spool** card | The same text, the same two buttons, and a count such as "2 waiting". |
| The rail in Settings | An amber dot on **Output** while images are waiting. |

**Retry now** reads "Retrying..." while it works. The spool folder's files are described in [Files and logs](files.md#the-spool-folder).

## The tray menu

Point at the tray icon to see the capture shortcut, how many images are waiting and when this copy of Shotgun was built, such as "Build 2026-11-12 14:03".

Right-click the tray icon for the menu. A left click does nothing.

| Item | What it does |
| --- | --- |
| **Capture region** | Starts a capture, like the shortcut. |
| **Open save folder** | Opens the current save folder in Explorer. |
| **Open spool folder** | Opens the spool folder. Shown only while images are waiting; its tooltip says "Images that are waiting to be moved to the save folder". |
| **Settings** | Opens [Settings](settings.md). |
| **Quit** | Quits Shotgun. A settings change made just before is still written, waiting at most 2 seconds. |

Shutting down, restarting or signing out of Windows quits Shotgun in the same way. An open capture or editor closes without asking, and annotations you have not copied or saved are lost. If you then cancel the shutdown because another program is holding it up, Shotgun has already quit. Start it again.
