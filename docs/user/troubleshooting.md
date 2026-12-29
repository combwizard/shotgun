# Troubleshooting

Find what you see below. Messages are quoted as Shotgun shows them. Most come up as a toast at the bottom right of the screen; the **Status** screen in Settings shows the current state of the shortcut, the save folder, the spool and the settings file in one place.

## The shortcut does nothing

### "Shortcut unavailable" or "hotkey unavailable"

At start-up, Shotgun registers the capture shortcut with Windows and checks the result. If another program already holds it, you see:

- A toast titled **Shortcut unavailable**: "Ctrl+PrtScn is already used by another application (for example ShareX), so Shotgun could not register it." and "Use Capture region in the tray menu, or pick another shortcut in Settings." Its **Open Settings** button goes straight to the shortcut.
- The tray icon's tooltip reads "Shotgun (hotkey unavailable)" instead of "Shotgun (Ctrl+PrtScn)".
- A red dot on **Capture** in Settings, and under the shortcut: "Ctrl+PrtScn does not work: another application already uses it. Record another shortcut."

The usual cause is another screenshot tool, such as ShareX, that uses the same keys. To fix it, do one of these:

- Change or turn off the shortcut in the other program, then on **Settings > Capture** click **Record** and press your shortcut again. Recording the shortcut you already have registers it again. Restarting Shotgun does the same.
- Record a different shortcut. See [The shortcut recorder](settings.md#the-shortcut-recorder).

Until then, **Capture region** in the tray menu always works.

If the toast says "could not be registered (Win32 error ...)" instead, Windows refused the keys for another reason. Pick another shortcut.

### Plain PrtScn opens Snipping Tool

Windows 11 gives the **PrtScn** key on its own to Snipping Tool, which is why Shotgun's default is **Ctrl+PrtScn**. If you record plain **PrtScn** and Snipping Tool still opens, Windows has the key. Either keep a shortcut with a modifier, or turn off the Windows setting that gives **PrtScn** to Snipping Tool ("Use the Print screen key to open screen capture", under **Accessibility > Keyboard** in Windows Settings).

### Other reasons

- **A capture is already on screen.** While you are picking a region, the shortcut does nothing.
- **The editor has edits.** With annotations or a crop in the editor, the shortcut does not throw them away. The editor comes forward and asks "Discard your edits?". Press the shortcut again (or **Discard**) to capture, or **Esc** to discard without capturing.
- **Settings is recording a shortcut.** While the shortcut field listens, the shortcut is paused so the field can receive it. It comes back when recording ends.
- **Another copy of Shotgun holds it.** A second Shotgun started with `--profile-dir` runs on its own and may have registered the shortcut first. Quit it from its tray icon.

## Images are not appearing in the folder

First check the toast you got after **Done**, or the **Status** screen.

- **No toast, or "Copied to the clipboard".** **Save to a folder** is off. Turn it on under **Settings > Output**.
- **"Saved" with a path.** The file is there. Click the toast to open Explorer with it selected, or use **Open save folder** in the tray menu. Check that the path is the folder you are looking in.
- **"Saved locally, will retry".** The save folder did not answer in time. The image is safe on this PC and Shotgun keeps trying; see [Clipboard and folder](output.md#when-the-folder-is-slow-or-unreachable). Then:
    1. Open **Settings > Output**. The line under **Folder** says whether the folder can be reached.
    2. Click the button after **Browse** to open the folder in Explorer. If Explorer cannot open it either, the problem is the share, the network or your access to it. Fix that first.
    3. Click **Retry now** on the **Waiting on this PC** row, or on the **Spool** card of **Settings > Status**.
    4. If the share is just slow, raise **Give up after** (up to 120 seconds).
- **"Could not save".** The image could not even be written to the spool folder on this PC, `%LOCALAPPDATA%\Shotgun\spool`. The reason follows; a full disk or missing permissions on that folder are likely. Nothing is retried, so capture again after fixing it.

## Images are waiting

The tray tooltip says something like "2 images waiting to be saved", the tray menu has **Open spool folder**, and **Output** has an amber dot in Settings.

This is normal while the save folder is unreachable. Nothing is lost:

- Waiting images are moved as soon as the folder answers: at the next scheduled try (30 seconds, 2 minutes, then every 10 minutes), when another image gets through to that folder, when you click **Retry now**, and every time Shotgun starts.
- A **Saved a waiting image** toast appears when one arrives.
- You can quit Shotgun. The images stay in the spool and are tried again at the next start.

To see why they wait, read the **Waiting on this PC** row on **Settings > Output**: it gives the folder, the next try and the last error. To give up on an image, delete it from the spool folder; see [Files and logs](files.md#the-spool-folder) for what is safe.

## Settings were reset

A toast titled **Settings were reset** says "settings.json could not be read and was renamed to settings.json.bad-*timestamp*." and "Shotgun is using the defaults."

`settings.json` was not valid JSON, or held a value of the wrong kind, often after a hand edit. Shotgun kept the file, unchanged, under the new name in `%APPDATA%\Shotgun` and started with the defaults. To get your settings back:

1. Quit Shotgun from the tray.
2. Open the `.bad-` file in a text editor and fix the mistake. Usual suspects are a missing comma or quote, a single `\` in a path (it must be `\\`), or quotes around `true`, `false` or a number.
3. Save it as `settings.json` in the same folder, replacing the new one, and start Shotgun.

The rules for hand edits are in [Editing settings.json by hand](files.md#editing-settingsjson-by-hand).

## Settings will not be saved

A toast titled **Settings will not be saved** means Shotgun is running, but leaves `settings.json` untouched for this session. Changes you make in Settings apply until you quit, then they are gone. **Settings > Status** shows **Not saved this session** on the **Settings file** card, with an amber dot.

| Second line | Cause | Fix |
| --- | --- | --- |
| "settings.json is from a newer version of Shotgun." | A newer Shotgun wrote the file. This one reads what it understands and does not overwrite the rest. | Use the newer Shotgun, or quit, rename `settings.json` and start again with the defaults. |
| "This Shotgun cannot read the version in settings.json." | The `version` member is not a whole number. | Quit, set `"version": 2` and start again. |
| "settings.json could not be read: another program has it open, or access is denied." | A sync tool, an editor or a virus scanner held the file for more than a second, or your account cannot read it. Shotgun is running on the defaults. | Quit, close the other program or fix the file's permissions, and start again. |

## Settings could not be saved

A toast titled **Settings could not be saved** gives the error, and "Changes still apply until you quit. The Status screen shows when saving works again." **Open Status** opens the Status screen, whose **Settings file** card reads **Not saved** with the error, and the rail shows a red dot.

The folder `%APPDATA%\Shotgun` or the file cannot be written: the disk is full, the file is read-only, or permissions are wrong. Every later change tries again, and the card goes back to **Saved** once a write works. The toast comes at most once every 10 minutes.

## Settings does not come to the front

When you start Shotgun a second time or choose **Settings** in the tray menu, Settings asks Windows for the front. Windows does not always allow a background program to take it. Then the Shotgun button on the taskbar flashes. Click it to see Settings.

## Colours look wrong on an HDR monitor

On a monitor with HDR on, Shotgun captures through DXGI Desktop Duplication and maps the image to normal (SDR) colours, so ordinary content comes out exactly as it looks. See [How it works](how-it-works.md#hdr-monitors).

This is a known gap: Windows hands Shotgun a picture of a monitor only when something on it changes. When nothing on the HDR monitor changed during the capture, Shotgun waits 100 ms and then falls back to Windows' own SDR conversion, which can look washed out or clip bright colours. In practice it is rare. If a capture looks wrong, take it again.

`--capture-backend gdi` does not help here: GDI always gets Windows' SDR conversion of an HDR monitor.

## High-contrast themes are not supported

The editor, its toolbar, the capture overlay, the toasts and Settings use Shotgun's own colours and do not switch to Windows' high-contrast palette. Every icon-only button has a name for screen readers, and colours can be picked from the keyboard. Under **Settings > General > Theme** you can choose **Light** or **Dark**.

## Windows protected your PC

Windows may show a blue "Windows protected your PC" window the first time you start a downloaded `Shotgun.exe`. SmartScreen warns about programs it has not seen often. Click **More info**, check that the app is `Shotgun.exe`, and click **Run anyway**. See [Install](install.md).

## An error toast

Toasts titled **Capture failed**, **Something went wrong**, **Could not copy** or **Could not save** end with "Details are in the log (Settings, Open logs folder)." Shotgun keeps running and the next capture starts fresh. If it happens again, send the log with a bug report.

## Reporting a bug

Report problems at [github.com/combwizard/shotgun/issues](https://github.com/combwizard/shotgun/issues). It helps to include:

- The version and the build. Both are on **Settings > General** under **About**.
- Your Windows version and, if the problem is about capturing, how many monitors you use with which scaling.
- What you did and what you saw, step by step, and what you expected. Quote any toast.
- The log from the day it happened. Click **Open logs folder** on **Settings > General**; the files are named like `shotgun-2026-11-12.log`. See [The log](files.md#the-log).
- `settings.json`, if a setting may matter. It is in `%APPDATA%\Shotgun`.

Read what you attach first. The log and `settings.json` contain folder paths and file names, and the log lists your monitors' positions and sizes. Anything you attach to an issue is public. Be most careful with screenshots: a capture of your desktop can show other windows, browser tabs, names and files. Crop it to what matters, or describe it instead.
