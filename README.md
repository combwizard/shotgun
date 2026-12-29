# Shotgun

Shotgun is a small screenshot tool for Windows 10 and 11. Press **Ctrl+PrtScn**, drag a region or click a window, mark it up and press **Enter**. The image goes to the clipboard and into a folder, which can be a network share. It has no uploading, video recording or scrolling capture.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/user/images/editor-dark.png">
  <img alt="The Shotgun editor with a capture of two windows, marked up with a red box, an arrow, a text label, a highlight, numbered steps and a pixelated licence key, and the toolbar below" src="docs/user/images/editor-light.png">
</picture>

## Features

- Freezes every monitor, then takes a dragged region, a window or a size you type.
- Draws boxes, ellipses, lines, arrows, freehand lines, text and numbered steps.
- Highlights, pixelates and crops, with unlimited undo.
- Opens the tools in an editor window or on the frozen screen, or skips them.
- Saves to your PC first and moves the file in the background, so a slow network share does not make you wait.
- Names files from a pattern with the date, time, a counter and the monitor number.

## Install

1. Download `Shotgun.exe` from the [latest release](https://github.com/combwizard/shotgun/releases/latest).
2. Put it in a folder you will keep and run it. There is no installer and no .NET runtime to set up.

No window opens: Shotgun sits in the tray. Press **Ctrl+PrtScn** to capture.

It needs Windows 10 or 11 on a 64-bit (x64) PC. The exe is not code-signed, so SmartScreen may warn about it the first time it runs. Click **More info**, then **Run anyway**.

## Documentation

The [user documentation](https://combwizard.github.io/shotgun/docs/) has the rest:

- [Getting started](https://combwizard.github.io/shotgun/docs/getting-started/)
- [Capture a region](https://combwizard.github.io/shotgun/docs/capture/)
- [The editor](https://combwizard.github.io/shotgun/docs/editor/)
- [Settings](https://combwizard.github.io/shotgun/docs/settings/)
- [Keyboard shortcuts](https://combwizard.github.io/shotgun/docs/shortcuts/)
- [Troubleshooting](https://combwizard.github.io/shotgun/docs/troubleshooting/)

## Build

Shotgun is written in C# with .NET 10 and Avalonia 12. Building it needs Windows 10 or 11 (x64), the .NET 10 SDK and PowerShell 7:

```powershell
pwsh -NoProfile -File tools\build.ps1
```

This runs the unit tests and publishes `publish\self-contained\Shotgun.exe`.

- [Build from source](docs/user/building.md): outputs, tests and working on the docs
- [Architecture](docs/ARCHITECTURE.md): code layout, adding a tool and known gaps
- [Testing](docs/TESTING.md): the self-tests and their flags
- [Measurements](docs/MEASUREMENTS.md): timings, memory and budgets
- [Specification](docs/V1.md): what v1 does and how it is put together

## Licence

Shotgun is released under the [MIT License](LICENSE). The software inside `Shotgun.exe` has its own licences: see **Open licences** under **Settings > General**, or `THIRD-PARTY-NOTICES.txt` in the [latest release](https://github.com/combwizard/shotgun/releases/latest).
