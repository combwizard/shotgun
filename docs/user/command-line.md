# Command line

`Shotgun.exe` takes a few flags. You do not need any of them for normal use; they are for shortcuts, scripts and trying things out. This page covers the flags meant for people. The rest are for automated tests.

## How to pass flags

Add the flags after the program, in any order:

```powershell
.\Shotgun.exe --open-settings output#output.saveFolder
```

Shotgun is a Windows app, not a console program, so it prints nothing. Flags are case-sensitive and start with two dashes. A flag that takes a value needs it as the next word.

## When Shotgun is already running

Only one Shotgun runs at a time. If it is already running, a second start asks the running copy to open Settings and exits, whatever flags you gave it. To pass flags, quit Shotgun from the tray first.

The exception is [`--profile-dir`](#use-a-separate-profile), which runs a separate copy.

## Open Settings at start

```text
--open-settings [screen[#key]]
```

Opens Settings once Shotgun has started. Without a value it opens the screen you used last. With a value it opens that screen, scrolls to the row or section, outlines its card and puts the focus on its control.

| Screen | Keys |
| --- | --- |
| `capture` | `shortcut`, `annotate`, `capture.hotkey`, `capture.annotate` |
| `output` | `clipboard`, `folder`, `output.copyToClipboard`, `output.saveToFolder`, `output.saveFolder`, `output.fileNamePattern`, `output.folderTimeoutSeconds`, `spool` |
| `editor` | `defaults`, `editor.defaultColor`, `editor.defaultStroke` |
| `general` | `theme`, `startup`, `about`, `general.theme`, `general.launchAtSignIn`, `about.version`, `about.licences` |
| `status` | None |

Keys without a dot are sections, except `spool`, which is the row for waiting images. Keys with a dot are settings, with the same names as in [`settings.json`](files.md#editing-settingsjson-by-hand), except `about.version` and `about.licences`, which are the version and licence rows. Screens and keys are written in lower case as shown. Examples:

```text
--open-settings general
--open-settings capture#capture.hotkey
--open-settings editor#defaults
--open-settings output#spool
```

An unknown screen or key opens the first screen (**Capture**) and writes a warning to the log.

`--on-monitor` picks the monitor Settings opens on: `DISPLAY1`, `DISPLAY2` and so on, or a number, where `0` is the primary monitor and the others follow from left to right. Without it, Settings opens on the monitor under the mouse pointer.

## Start a capture

```text
--capture
```

Starts a capture as soon as Shotgun has started and warmed up, as if you had pressed the shortcut. It works together with `--open-settings`.

## Use a separate profile

```text
--profile-dir DIR
```

Runs Shotgun with everything under `DIR` instead of your real folders. Use it to try settings without touching your own.

| What | Where |
| --- | --- |
| Settings | `DIR\roaming\Shotgun\settings.json` |
| Logs | `DIR\local\Shotgun\logs` |
| Spool | `DIR\local\Shotgun\spool` |
| Window state | `DIR\local\Shotgun\state.json` |
| Default save folder | `DIR\pictures\Shotgun` |
| **Launch at sign-in** | `DIR\local\Shotgun\startup-run-value.txt`, never the registry |

A copy with `--profile-dir` does not count as the running Shotgun: it runs next to your normal one, and a second start with the same `DIR` opens its Settings. It still registers the capture shortcut, so if your normal Shotgun holds it, the profile copy shows "Shortcut unavailable". Quit it from its own tray icon. Delete `DIR` when you are done.

## Force the theme

```text
--force-theme light|dark
```

Starts in the light or dark theme, whatever **App theme** says. It does not change `settings.json` or any Windows setting. Choosing a theme in Settings still applies at once.

## Choose the capture backend

```text
--capture-backend gdi|dxgi|auto
```

How the screen is read. See [How it works](how-it-works.md#gdi-dxgi-and-hdr).

| Value | What it does |
| --- | --- |
| `auto` | The default. DXGI for HDR monitors, GDI for the others. |
| `gdi` | GDI for every monitor. An HDR monitor then comes out as Windows' own SDR conversion. |
| `dxgi` | DXGI for every monitor that supports it. A monitor where DXGI fails falls back to GDI for that capture. |

The **App** card on **Settings > Status** shows the backend asked for and the one the last capture used.

## Log window titles

```text
--debug-log-titles
```

Allows window titles in the [log](files.md#the-log). They are never logged otherwise. Titles can contain private text, such as document names and browser tabs, so use this only to investigate a problem, and read the log before you share it.

## Quit after a time

```text
--exit-after N
```

Quits Shotgun after `N` seconds, as **Quit** in the tray menu would. `N` is 0 to 86400 and may have decimals, written with a dot (`2.5`).

## Exit codes

| Code | Meaning |
| --- | --- |
| `0` | Shotgun quit normally, or it handed over to the copy that was already running. |
| `1` | Shotgun stopped on an error it could not recover from. The log says why. |
| `2` | The command line was wrong: an unknown flag, a missing or unaccepted value, a number out of range, or a test flag without `--profile-dir`. Shotgun does not start and writes nothing, not even a log. |

## Flags for automated tests

The other flags (`--selftest` and its variants, `--measure`, `--synthetic-frame`, `--fake-target`, `--bench-editor` and a few more) are for Shotgun's in-process self-tests and measurements. The self-tests and measurements refuse to start without `--profile-dir`, never take your real shortcut and never write the registry. These flags are described in [TESTING.md on GitHub](https://github.com/combwizard/shotgun/blob/main/docs/TESTING.md#command-line-flags).
