# Build from source

This page is for building Shotgun from a checkout of the repository, running its tests, and working on these docs.

## Requirements

- Windows 10 or 11, x64.
- The [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). `global.json` asks for 10.0.401 and accepts later feature bands.
- PowerShell 7 (`pwsh`).
- For the docs: Python with `pip`.

## Build

One command restores the packages, builds Release, runs every unit test and publishes both flavours. Run it from the root of the checkout:

```powershell
pwsh -NoProfile -File tools\build.ps1
```

Warnings are errors: the build fails on any compiler, analyzer or NuGet warning. Package versions are pinned exactly in `Directory.Packages.props`.

| Output | What it is |
| --- | --- |
| `publish\self-contained\Shotgun.exe` | One file, trimmed and precompiled, with the .NET runtime inside (about 64 MiB). This is what users run. |
| `publish\framework-dependent\` | `Shotgun.exe` and its libraries (about 27 MiB). Needs the .NET 10 Desktop Runtime. |

Both folders also get `LICENSE` and `THIRD-PARTY-NOTICES.txt`, which holds the licences of the packages in the build. The exe contains both texts too. If you add a package, the publish fails until you list its licence in `src\Shotgun.App\Notices.targets`.

Quit a running Shotgun from the tray before you try a new build: while one is running, starting another only opens Settings in the running copy. The build also cannot replace `publish\self-contained\Shotgun.exe` while that copy runs.

Every build is stamped with the time it was made. The script prints it at the end ("Build 2026-11-12 14:03"), and the app shows the same text in the tray tooltip, under **Settings > General > About**, on the **App** card of **Settings > Status** and in the first line of the log.

## Unit tests

The build runs them. To run them alone:

```powershell
dotnet test --solution Shotgun.slnx -c Release
```

They use xUnit v3 on Microsoft.Testing.Platform and need no desktop: the spool runs against an in-memory file system and a fake clock, and rendering is checked against golden images made from synthetic content. After an intended change to rendering, regenerate the golden images by running the tests with the environment variable `SHOTGUN_UPDATE_GOLDEN=1`, and look at the new PNGs before you commit them.

## GUI tests

Every test that shows a window runs inside the app, through command-line flags that call the app's own handlers. No test sends keystrokes or mouse input to the desktop. A visible run takes the desktop lock first (`tools\with-lock.ps1`, so only one runs at a time), uses an isolated profile in a temporary folder, and has a hard timeout. The flags and the commands are in [TESTING.md](https://github.com/combwizard/shotgun/blob/main/docs/TESTING.md#running-the-self-tests).

`tools\gate.ps1` runs the measurement harness under the lock and compares the medians with the budgets in `docs\budgets.json`: time from the shortcut to the overlay, time to open the editor and Settings, start-up time, memory, file size and how long the UI thread may be blocked. A budget that is exceeded, or whose measurement is missing, fails the gate. Measured figures are in [MEASUREMENTS.md](https://github.com/combwizard/shotgun/blob/main/docs/MEASUREMENTS.md).

The rules for coding agents working in this repository are in `CLAUDE.md` at the root. Its rules for testing on a live desktop apply to people too.

## Solution layout

| Folder | What it holds |
| --- | --- |
| `src\Shotgun.Core` | The model and the logic, with no Windows or UI references: the pipeline, settings, file name patterns, the spool, the editor model, geometry. |
| `src\Shotgun.Rendering` | The one renderer for screen and export, text shaping and the PNG encoder (SkiaSharp and HarfBuzz). |
| `src\Shotgun.Tools` | The editor's tools. |
| `src\Shotgun.Platform.Windows` | Everything Win32: monitors and DPI, GDI and DXGI capture, HDR detection, window snap, the hotkey, the clipboard, single instance, the Run key, the log. |
| `src\Shotgun.App` | `Shotgun.exe`: the tray, overlay, editor, Settings, toasts, the composition root and the test harness. |
| `tests\` | One test project per source project except Platform.Windows, whose logic is tested in `Shotgun.App.Tests`. |
| `tools\` | `build.ps1`, `with-lock.ps1`, `test-with-lock.ps1`, `gate.ps1`, `docs-shots.ps1`. |
| `licenses\` | Licence texts that the packages do not contain. |
| `docs\` | Developer notes (the specs `V1.md` and `SETTINGS.md`, `ARCHITECTURE.md`, `TESTING.md`, `MEASUREMENTS.md`, `BACKLOG.md`, `FRICTION.md`), `budgets.json`, and these pages in `docs\user\`. |

Core depends on nothing; Rendering, Tools and Platform.Windows depend on Core only; App puts them together. The specification is `docs\V1.md`, and the Settings window's is `docs\SETTINGS.md`. To add a tool or a kind of annotation, follow [Adding a tool](https://github.com/combwizard/shotgun/blob/main/docs/ARCHITECTURE.md#adding-a-tool--annotation-kind).

## Working on these docs

The pages are Markdown in `docs\user\`, built with MkDocs Material. Install the tools once:

```powershell
python -m pip install -r requirements-docs.txt
```

Check the pages before you commit a change. The strict build fails on a broken link or anchor:

```powershell
python -m mkdocs build --strict
```

To see the landing page and the docs together, as they will be published, run:

```powershell
pwsh -NoProfile -File site\preview.ps1
```

and open `http://127.0.0.1:8000/`.

The pictures in `docs\user\images\` are regenerated with `tools\docs-shots.ps1`. Each window picture exists in a `-light` and a `-dark` version; a page includes both, and the site shows the one that matches the reader's theme.
