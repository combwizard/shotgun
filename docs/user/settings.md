# Settings

Settings is Shotgun's only main window. It has five screens: **Capture**, **Output**, **Editor**, **General** and **Status**. This page goes through the window and then every screen, row by row. For the file the settings are kept in, see [Files and logs](files.md).

## Open Settings

Any of these opens the window:

- Right-click the tray icon and choose **Settings**.
- Start `Shotgun.exe` again while it is running. The new copy asks the running one to open Settings, then exits.
- Click **Open Settings** on the "Shortcut unavailable" toast. It opens the **Capture** screen at the shortcut. **Open Status** on the "Settings could not be saved" toast opens the **Status** screen.
- Start Shotgun with `--open-settings`. See [Command line](command-line.md#open-settings-at-start).

Settings opens on the monitor under the mouse pointer, at the size it had when you last closed it, on the screen you last used. Asked for again while it is open, it comes to the front, restored if it was minimised.

Windows sometimes keeps another window in front. Then the Shotgun button on the taskbar flashes until you click it. See [Troubleshooting](troubleshooting.md#settings-does-not-come-to-the-front).

Closing the window does not quit Shotgun. It keeps running in the tray.

## The window

![The Settings window on the Capture screen: the rail on the left, the On this page list, and the Shortcut and Annotate cards](images/settings-capture-light.png#only-light)
![The Settings window on the Capture screen: the rail on the left, the On this page list, and the Shortcut and Annotate cards](images/settings-capture-dark.png#only-dark)

| Part | What it holds |
| --- | --- |
| Top bar | The app icon, "Shotgun" and the version, **Undo** and **Redo**, and the minimise, maximise and close buttons. Drag it to move the window. |
| Rail | One button per screen down the left side: **Capture**, **Output**, **Editor**, **General**, and **Status** at the bottom. The tooltip names the screen and its shortcut, such as **Alt+2**. |
| **On this page** | On the four settings screens, a list of the page's sections. A click scrolls to the section and briefly outlines its card. The entry for the section in view is highlighted. The list narrows in a smaller window and is hidden below a width of 900 pixels. |
| Page | The title, a short introduction and one card per section. Each row has its name and description on the left and its control on the right. |

The window is 1100 x 760 by default and can be made as small as 760 x 520.

## How changes apply

There is no Save button. Every change applies at once and is written to `settings.json` straight away.

- **Undo** and **Redo** in the top bar (**Ctrl+Z**, and **Ctrl+Y** or **Ctrl+Shift+Z**) take back changes made in this window while it is open. Closing the window clears the list. After an undo, Settings shows the row it changed and puts the focus on it.
- Undo steps are grouped: one slider drag, or typing while you stay in one box, is one step. Quick changes to the same setting count as one step, up to 5 seconds of them.
- Undo does not overwrite a change made elsewhere. The editor remembers the last colour and stroke you pick, for example; if it changed the colour since, Undo skips that entry.
- A row whose value differs from its default has a reset button at its end. Its tooltip says what the default is, such as "Reset to default (10 s)".
- The file name counter and the window's size are not settings and are never undone.

A change that Windows can refuse is tried before it is saved: a new shortcut is registered first, and **Launch at sign-in** writes the registry first. If Windows refuses, the setting stays as it was and the reason shows under the row.

## Keyboard

| Keys | What they do |
| --- | --- |
| **Alt+1** to **Alt+5** | Open **Capture**, **Output**, **Editor**, **General** and **Status**. Use the number row, not the number pad. |
| **Ctrl+Z** | Undo. Inside a text box, the box's own undo. |
| **Ctrl+Y**, **Ctrl+Shift+Z** | Redo. Inside a text box, the box's own redo. |
| **Tab**, **Shift+Tab** | Move between controls. The rail, **On this page** and each group of choice cards are one Tab stop each. |
| Arrow keys, **Home**, **End** | Move within the rail, **On this page**, a group of choice cards or the colour swatches. |
| **Esc** | Cancels a shortcut recording, or an entry you are typing in the folder or file name box. It does not close the window. |

While the shortcut field records, it takes every key, **Alt+1** and **Ctrl+Z** included.

The keyboard focus shows as an outline in the accent colour.

## Attention dots

A dot on a rail button, and on the matching **On this page** entry, points to a problem there. Amber means it needs attention; red means it is not working. The tooltip and the row itself say what is wrong.

| Screen | Dot | When |
| --- | --- | --- |
| **Capture** | Red | The capture shortcut could not be registered. |
| **Output** | Amber | The save folder cannot be reached while **Save to a folder** or **Copy also saves** is on, or images are waiting in the spool. |
| **General** | Amber | **Launch at sign-in** is registered for another copy of Shotgun, or turned off in Task Manager. |
| **Status** | Red | `settings.json` could not be written. |
| **Status** | Amber | Settings are not saved this session, because `settings.json` is from a newer version or could not be read. |

The save folder and the sign-in entry are checked when the window opens, so their dots show before you visit their screens.

## Capture

How a capture starts and where you mark it up.

### Shortcut

| Setting | Default | What it does |
| --- | --- | --- |
| **Capture shortcut** | **Ctrl+PrtScn** | Starts a capture from anywhere in Windows. It needs **Ctrl**, **Alt**, **Shift** or **Win**, except **PrtScn** and **F1** to **F24**, which work alone. |

When the shortcut is not registered, a line under the row says why, for example "Ctrl+PrtScn does not work: another application already uses it. Record another shortcut." See [Troubleshooting](troubleshooting.md#the-shortcut-does-nothing).

### The shortcut recorder

The field shows the shortcut as key caps, followed by **Record** and **Clear**.

1. Click the field or **Record**, or press **Enter** or **Space** on the field. The field says "Press a key combination" and **Record** reads "Listening...". While it listens, the current shortcut is paused, so pressing it reaches the field.
2. Press the new shortcut. The modifiers you hold appear as you press them. The shortcut is taken when you press the main key; **PrtScn** is taken when you let go of it, because Windows reports only that.
3. Shotgun registers the new shortcut with Windows before it saves it. If another program already uses it, the line under the row says so, for example "Ctrl+Shift+F12 is already used by another application. Pick another shortcut; Ctrl+PrtScn still works." The old shortcut stays.

Keys you can use with a modifier: letters, digits, **F1** to **F24**, the number pad's digits and operators, **Space**, **Enter**, **Tab**, **Backspace**, **Esc**, **Pause**, **Insert**, **Delete**, **Home**, **End**, **PageUp**, **PageDown**, the arrow keys, **PrtScn**, and the punctuation keys `;` `=` `,` `-` `.` `/` `` ` `` `[` `\` `]` `'`.

A key that cannot be used shows its reason under the row, and the recorder keeps listening:

- "Add Ctrl, Alt, Shift or Win: only PrtScn and F1 to F24 work on their own. Try another combination, or press Esc to cancel."
- "That key cannot be used for a shortcut. Try another combination, or press Esc to cancel."

Recording ends without a change when you press **Esc** on its own, click **Record** again, click elsewhere, switch screens or switch to another window. **Esc** with a modifier is a shortcut like any other.

Recording the shortcut you already have tries to register it again. Use this after the program that held it has let it go.

**Clear** goes back to **Ctrl+PrtScn**. It is disabled while the shortcut is already **Ctrl+PrtScn**.

### Annotate

| Setting | Default | What it does |
| --- | --- | --- |
| **Where the tools are** | **In the editor window** | Where you draw boxes, arrows and text after you pick a region. |

| Choice | Card text | See |
| --- | --- | --- |
| **In the editor window** | Pick a region, then annotate it in a window | [The editor](editor.md) |
| **On the screen** | Annotate on the frozen screen, then pick what to keep | [Annotate on the screen](on-screen.md) |
| **Off** | The region is copied and saved right away | [Clipboard and folder](output.md) |

## Output

![The Settings window on the Output screen, with the Clipboard card and the Folder card holding the folder, the file name pattern, Give up after and Waiting on this PC](images/settings-output-light.png#only-light)
![The Settings window on the Output screen, with the Clipboard card and the Folder card holding the folder, the file name pattern, Give up after and Waiting on this PC](images/settings-output-dark.png#only-dark)

Where a capture goes when you are done with it. [Clipboard and folder](output.md) explains what happens in detail.

### Clipboard

| Setting | Default | What it does |
| --- | --- | --- |
| **Copy to the clipboard** | On | Every capture goes to the clipboard as PNG and as a bitmap, so it pastes into any app. |
| **Save also copies** | Off | **Ctrl+S** and the **Save** button in the editor also put the image on the clipboard. |

### Folder

The card's caption is "Saved on this PC first, then moved". While **Save to a folder** and **Copy also saves** are both off, **Folder**, **File name** and **Give up after** are dimmed and take no input.

| Setting | Default | What it does |
| --- | --- | --- |
| **Save to a folder** | On | Every capture is also saved as a PNG file, written on this PC first and moved in the background. |
| **Copy also saves** | Off | **Ctrl+C** and the **Copy** button in the editor also save the image to the folder, as a new file each time. |
| **Folder** | Empty: `Pictures\Shotgun` | Where the files go. Leave it empty for the default folder. A network share works too. |
| **File name** | `{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}` | How each file is named. See [File names](file-names.md). |
| **Give up after** | 10 s | How long a move to the folder may take, from 1 to 120 seconds. After that the image is kept on this PC and moved when the folder answers again. |
| **Waiting on this PC** | | Images that could not be moved yet, with **Open spool folder** and **Retry now**. |

If both **Copy to the clipboard** and **Save to a folder** are off, the page warns: "With both the clipboard and the folder off, a capture is not kept anywhere."

**Save also copies** and **Copy also saves** apply to the editor window and to working [on the screen](on-screen.md). They do not change **Done**, and they work whether or not **Copy to the clipboard** and **Save to a folder** are on.

**Folder.** Type a path and press **Enter**, or leave the box. Quotes around a pasted path and a trailing `\` are removed. **Browse** opens the Windows folder picker. It starts in the current folder only when that is on a local drive, otherwise in Pictures, so it never waits for a share. The button after **Browse** opens the folder in Explorer. **Esc** puts back the folder in use.

A path that is not a full path is refused with "Enter a full path, like D:\Screenshots or \\\\server\share\Screenshots. The folder in use stays as it is."

Under the box, a line says what Shotgun found. The check runs in the background and waits at most 5 seconds. For the default folder, the line starts with "Default folder."

| Line | Meaning |
| --- | --- |
| "Checking the folder..." | The check is running. |
| "Images are saved here." | The folder exists. |
| "Network folder, reachable. Images are saved on this PC first and then moved there." | A share that answered. |
| "The folder does not exist yet; it is created at the first save." | Its drive or share is there; the folder will be made. |
| "Cannot be reached right now. Images wait on this PC and are moved when it is back." | The drive or share did not answer. The **Output** rail button gets an amber dot. |

**File name.** A text box with a chip for every token, a live **Preview** of the name, and a note when the name had to be made safe. [File names](file-names.md) has the details.

**Give up after.** A slider and a number box with the unit `s`. The box takes a value when you press **Enter** or leave it. A value out of range is brought within it and "Kept within 1 to 120" shows for 2 seconds; text that is not a number puts back the current value.

**Waiting on this PC.** With nothing waiting, the row says "Nothing waiting". Otherwise a line under the row says how many images wait and for which folder, when the next try is and the last error, and the row has two buttons:

| Button | What it does |
| --- | --- |
| **Open spool folder** | Opens the folder on this PC where images wait. |
| **Retry now** | Tries to move every waiting image now. It reads "Retrying..." meanwhile. |

## Editor

![The Settings window on the Editor screen, with the colour swatches and the Thin, Medium and Thick stroke choices](images/settings-editor-light.png#only-light)
![The Settings window on the Editor screen, with the colour swatches and the Thin, Medium and Thick stroke choices](images/settings-editor-dark.png#only-dark)

What a new annotation starts with. The editor also remembers the last colour and stroke you pick, so these change as you work.

### Defaults

| Setting | Default | What it does |
| --- | --- | --- |
| **Colour** | Accent colour | For new annotations: one of the eight palette swatches (Accent colour, Red, Orange, Yellow, Green, Purple, Black, White). The accent colour is the one the capture frame uses. |
| **Stroke** | **Medium** | Line width, text size, step size and pixelate block of new annotations: **Thin**, **Medium** or **Thick**. |

## General

![The Settings window on the General screen, with the theme choices, Launch at sign-in and the About card](images/settings-general-light.png#only-light)
![The Settings window on the General screen, with the theme choices, Launch at sign-in and the About card](images/settings-general-dark.png#only-dark)

How Shotgun looks and when it starts.

### Theme

| Setting | Default | What it does |
| --- | --- | --- |
| **App theme** | **Dark** | The main window, the editor toolbar and notifications. The capture frame always keeps its own colours. |

| Choice | Card text |
| --- | --- |
| **Dark** | Dark surfaces, the default |
| **Light** | Light surfaces |
| **Follow Windows** | Light or dark, as Windows is set. It switches when Windows does. |

A new install starts in **Dark**. A theme you chose is kept.

### Start-up

| Setting | Default | What it does |
| --- | --- | --- |
| **Launch at sign-in** | Off | Start Shotgun in the tray when you sign in to Windows. |

The switch writes the `Shotgun` value under your user's `Run` registry key (see [Files and logs](files.md#the-registry-value)), so it needs no administrator rights. The switch shows what the registry says, read each time the row is shown, not what `settings.json` remembers. It warns when Windows will not start this copy:

- "Turned off in Task Manager (Startup apps), so Windows will not start it": turn it back on under **Startup apps** in Task Manager.
- "Registered for another copy of Shotgun; turn on to use this one": the value points to a `Shotgun.exe` elsewhere. Turn the switch on to point it here.

### About

| Row | What it shows |
| --- | --- |
| **Shotgun** and the version | When this copy was built, such as "Build 2026-11-12 14:03", the versions of Avalonia and .NET, and **Open logs folder**, which opens the folder with the [log files](files.md#the-log). |
| **Licences** | **Open licences** opens a text file with the MIT License, which Shotgun is under, and the licences of the software inside `Shotgun.exe`, such as .NET, Avalonia and Skia. |

## Status

![The Settings window on the Status screen, with the Capture shortcut, Save folder, Spool, App and Settings file cards](images/settings-status-light.png#only-light)
![The Settings window on the Status screen, with the Capture shortcut, Save folder, Spool, App and Settings file cards](images/settings-status-dark.png#only-dark)

What Shotgun is doing right now. The cards update while the screen is open.

| Card | Value | Detail |
| --- | --- | --- |
| **Capture shortcut** | The shortcut, such as `Ctrl+PrtScn` | "Registered: captures a region from anywhere", or "Not registered:" and why, such as "Not registered: Ctrl+PrtScn is already used by another application". |
| **Save folder** | **Checking...**, **Reachable**, **Will be created**, **Unreachable** or **Not usable** | The folder's path ("Default folder:" before it when it is the default). **Unreachable** adds "Images wait in the spool until it is back." Button: **Open save folder**. |
| **Spool** | How many images wait, such as **2 waiting** | "Everything is saved." when none wait. Otherwise the folder, the next try and the last error, with **Open spool folder** and **Retry now**. |
| **App** | **Shotgun** and the version | The capture backend asked for and the one the last capture used, when this copy was built, then the versions of Avalonia and .NET. Button: **Open logs folder**. |
| **Settings file** | **Saved**, **Not saved** or **Not saved this session** | **Saved** shows the path of `settings.json`. **Not saved** gives the error of the last write; changes still apply until you quit, and the next change tries again. **Not saved this session** gives the reason (the file is from a newer version, or could not be read); Shotgun leaves the file as it is. |

The two settings-file problems are explained in [Troubleshooting](troubleshooting.md#settings-will-not-be-saved).
