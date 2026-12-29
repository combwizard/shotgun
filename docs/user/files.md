# Files and logs

Shotgun keeps its settings in one JSON file, writes a log, keeps a spool folder for images on their way to the save folder, and writes one registry value if you turn on **Launch at sign-in**. This page lists them all and says which ones you may edit.

## What Shotgun writes

| Path | What it is |
| --- | --- |
| `%APPDATA%\Shotgun\settings.json` | Your settings. See [Editing settings.json by hand](#editing-settingsjson-by-hand). |
| `%APPDATA%\Shotgun\settings.json.bad-<timestamp>` | A `settings.json` that could not be read, renamed out of the way. See [When settings.json has a problem](#when-settingsjson-has-a-problem). |
| `%APPDATA%\Shotgun\settings.json.v1.bak` | The original of a file from an older version, kept before it was updated. |
| `%LOCALAPPDATA%\Shotgun\state.json` | The Settings window's size and the last screen it showed. Not a setting. |
| `%LOCALAPPDATA%\Shotgun\licences.txt` | The licences of Shotgun and of the software it includes, written each time you choose **Open licences** on **Settings > General**. |
| `%LOCALAPPDATA%\Shotgun\logs\shotgun-<date>.log` | One log file per day. See [The log](#the-log). |
| `%LOCALAPPDATA%\Shotgun\spool\` | Images on their way to the save folder. See [The spool folder](#the-spool-folder). |
| `Pictures\Shotgun\` | Your images, unless you chose another folder in **Settings > Output**. |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `Shotgun` | Only while **Launch at sign-in** is on. See [The registry value](#the-registry-value). |

`%APPDATA%` is your roaming application data folder, `%LOCALAPPDATA%` the local one. Type either into Explorer's address bar to open it. The quickest ways in are **Open logs folder** on **Settings > General**, and **Open spool folder** in the tray menu or on **Settings > Output**.

Shotgun writes every file through a temporary file in the same folder, named like `.settings.json.<32 hex digits>.tmp`, and then renames it over the old one, so a crash can never leave half a file. You may see one of these temporary files for a moment.

With [`--profile-dir`](command-line.md#use-a-separate-profile), all of these move under that folder instead, and the registry is not touched.

## Editing settings.json by hand

Quit Shotgun from the tray first. Shotgun reads `settings.json` only when it starts, and it rewrites the whole file whenever a setting changes, so an edit made while it runs is overwritten. Then edit the file and start Shotgun again.

A file with every setting at its default, except a network save folder:

```json
{
  "version": 2,
  "capture": {
    "hotkey": "Ctrl+PrtScn",
    "annotate": "Window"
  },
  "output": {
    "copyToClipboard": true,
    "saveToFolder": true,
    "saveAlsoCopies": false,
    "copyAlsoSaves": false,
    "saveFolder": "\\\\server\\share\\Screenshots",
    "fileNamePattern": "{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}",
    "nextCounter": 1,
    "folderTimeoutSeconds": 10
  },
  "editor": {
    "defaultColor": "accent",
    "defaultStroke": "Medium"
  },
  "general": {
    "launchAtSignIn": false,
    "theme": "Dark"
  }
}
```

In JSON, every `\` in a path is written twice, as above.

| Member | Values | Setting |
| --- | --- | --- |
| `version` | The file's format, `2` today. Shotgun writes it; leave it alone. | |
| `capture.hotkey` | A shortcut as text: `Ctrl+PrtScn`, `Ctrl+Shift+F12`, `Win+Alt+A`. Modifiers are `Ctrl`, `Alt`, `Shift` and `Win`, and case does not matter. | **Capture shortcut** |
| `capture.annotate` | `Window`, `OnScreen` or `Off` | **Where the tools are** |
| `output.copyToClipboard` | `true` or `false` | **Copy to the clipboard** |
| `output.saveToFolder` | `true` or `false` | **Save to a folder** |
| `output.saveAlsoCopies` | `true` or `false` | **Save also copies** |
| `output.copyAlsoSaves` | `true` or `false` | **Copy also saves** |
| `output.saveFolder` | A full path, or `null` for the default folder | **Folder** |
| `output.fileNamePattern` | A pattern, see [File names](file-names.md) | **File name** |
| `output.nextCounter` | The next `{counter}` value, 1 or more | None: app state |
| `output.folderTimeoutSeconds` | 1 to 120 | **Give up after** |
| `editor.defaultColor` | `accent`, or a colour such as `#E81123` | **Colour** |
| `editor.defaultStroke` | `Small`, `Medium` or `Large` (shown as **Thin**, **Medium**, **Thick**) | **Stroke** |
| `general.launchAtSignIn` | `true` or `false` | **Launch at sign-in** |
| `general.theme` | `Dark`, `Light` or `System` (shown as **Follow Windows**) | **App theme** |

`output.nextCounter` is state that Shotgun writes for itself: every save with `{counter}` in the pattern moves it on. Settings has no row for it, and Undo and reset leave it alone. Set it by hand to restart the numbering.

`general.launchAtSignIn` only remembers the last state Shotgun saw. Settings reads the registry, which is what counts, and brings this value in line.

This is how Shotgun reads a hand-edited file:

- `//` and `/* */` comments and trailing commas are allowed. Comments are not kept when Shotgun rewrites the file.
- A missing member or section gets its default.
- Members Shotgun does not know are kept and written back unchanged, at every level.
- Words such as `Window` or `dark` may be in any case. An unknown word gets the default and the rest of the file is used.
- A value of the right kind that cannot be used gets the default, and the log says so: a shortcut that is not valid, a save folder that is not a full path, a timeout outside 1 to 120 (it is brought within the range), a counter below 1, an empty pattern.
- A file name pattern with an unknown token is used as it is; see [File names](file-names.md#patterns-settings-refuses).
- A value of the wrong kind, such as text where `true` or a number belongs, makes the whole file unreadable. See the next section.

## When settings.json has a problem

| Problem | What Shotgun does | Toast |
| --- | --- | --- |
| Not valid JSON, not an object, or a value of the wrong kind (such as `"copyToClipboard": "yes"`) | Renames it to `settings.json.bad-<timestamp>`, for example `settings.json.bad-20261112-140322`, and starts with the defaults. Your next change writes a new `settings.json`. | **Settings were reset**: "settings.json could not be read and was renamed to settings.json.bad-20261112-140322." and "Shotgun is using the defaults." |
| From a newer version of Shotgun | Reads what it understands, section by section and member by member, and never writes the file. Changes you make apply until you quit. | **Settings will not be saved**: "settings.json is from a newer version of Shotgun." |
| A `version` that is not a whole number | Treated like a newer version. | **Settings will not be saved**: "This Shotgun cannot read the version in settings.json." |
| Locked by another program, or access denied | Tries again for about a second, then uses the defaults and leaves the file alone, because saving would replace your settings with the defaults. | **Settings will not be saved**: "settings.json could not be read: another program has it open, or access is denied." |
| From an older version | Copies the original to `settings.json.v1.bak`, then writes the file in the current form. Your choices carry over, including whether the editor opens (now **Where the tools are**). | None |
| Cannot be written | Changes still apply until you quit. The next change tries again. | **Settings could not be saved**, with **Open Status**. At most once every 10 minutes. |

While saving is off or failing, **Settings > Status** shows it on the **Settings file** card and with a dot on the rail. See [Troubleshooting](troubleshooting.md#settings-were-reset).

A backup is never overwritten. If `settings.json.v1.bak` already exists with different contents, the next one is `settings.json.v1-1.bak`, then `-2`, and so on.

## The log

Shotgun writes a plain text log, one file per day, in `%LOCALAPPDATA%\Shotgun\logs`:

```text
shotgun-2026-11-12.log
```

Files older than 7 days (today counts as the first) are deleted when Shotgun starts and when the date changes. **Open logs folder**, on **Settings > General** and on the **App** card of **Settings > Status**, opens the folder.

Each line starts with the date and time, the process id, a role (`app` for a normal run), the milliseconds since the process started, and a level (`INFO`, `WARN` or `ERROR`):

```text
2026-11-12 14:03:22.517 [  4242 app     ] +    8123.4 ms INFO  spool: queued 2026-11-12_14-03-22~1a2b3c4d.png (184213 bytes) for \\server\share\Screenshots
```

What is logged: the version and build, start-up and its timings, the command line, the monitor layout, the shortcut's registration, timing lines for every capture, toasts, the spool's work (file names and folders), settings problems, and errors with their details.

What is never logged: window titles (unless you start Shotgun with [`--debug-log-titles`](command-line.md#log-window-titles)) and clipboard contents.

The log contains folder paths and file names. Read it before you share it.

## The spool folder

`%LOCALAPPDATA%\Shotgun\spool` holds images that are on their way to the save folder. Normally it is empty: an image passes through it in a fraction of a second. Images stay only while the save folder cannot be reached. See [Clipboard and folder](output.md#when-the-folder-is-slow-or-unreachable).

Each waiting image is two files with the same name:

| File | What it is |
| --- | --- |
| `2026-11-12_14-03-22~1a2b3c4d.png` | The image. The part before `~` is the file name it will get; the part after keeps names unique. |
| `2026-11-12_14-03-22~1a2b3c4d.json` | The sidecar: the target folder, the file name, and how the attempts went. |

The sidecar is plain JSON with these members: `version`, `targetFolder`, `baseName`, `extension`, `createdUtc`, `attempts`, `failures`, `nextAttemptUtc`, `lastError` and `recovered`.

When it is safe to touch them:

- Copying an image out is always safe. It is a normal PNG.
- Deleting an image you no longer want is safe, even while Shotgun runs. Shotgun drops it at its next attempt, deletes its sidecar and does not try again.
- To change where an image goes, quit Shotgun, then edit `targetFolder` in its sidecar. Write the path with doubled backslashes.
- Do not rename the files, and do not edit a sidecar while Shotgun runs.

What Shotgun does with the folder when it starts:

| Found | What happens |
| --- | --- |
| An image with its sidecar | Moved to its target folder at once. |
| An image without a sidecar | Moved to the current save folder. |
| An image whose sidecar cannot be read | Moved to the current save folder. The sidecar is renamed to `.json.bad-<timestamp>` and kept. |
| A sidecar without its image | Deleted: the image was already delivered. |
| A temporary file, starting with `.` and ending in `.tmp` | Deleted: a write that was cut short. |

Shotgun never makes a duplicate. If an earlier attempt may already have put the image in the target folder, it looks for an identical file there before copying again.

## The registry value

**Launch at sign-in** writes one string value:

| Key | Value | Content |
| --- | --- | --- |
| `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run` | `Shotgun` | The full path of `Shotgun.exe` in quotes. |

It is under `HKEY_CURRENT_USER`, so no administrator rights are needed. Turning the switch off deletes the value. Shotgun also reads, but never writes, Task Manager's **Startup apps** switch for that value.

The value holds the path of the copy that turned it on. If you move `Shotgun.exe`, the switch on **Settings > General** says "Registered for another copy of Shotgun; turn on to use this one". Turn it on again from the new location.

## Removing everything

1. Turn off **Launch at sign-in** on **Settings > General**.
2. Check that the spool folder is empty, or copy out the images in it.
3. Quit Shotgun from the tray.
4. Delete `%APPDATA%\Shotgun` and `%LOCALAPPDATA%\Shotgun`.

Your saved images stay in the save folder.
