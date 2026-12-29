# Shotgun: rules for agents

Shotgun is a minimal Windows screenshot tool (C# / .NET 10 + Avalonia 12). The spec is
`docs/V1.md`.

These rules are absolute. They exist because of real incidents in this repo.

## Testing on the live desktop
The user is usually at this machine while you work. Every GUI test runs on their real desktop.

1. **No synthetic global input, ever.** No `SendKeys`, `SendInput`, `keybd_event`, `mouse_event`,
   `SetCursorPos`, `WScript.Shell`, AutoHotkey, or UI Automation against windows you do not own.
   An agent's simulated Alt+F4 once closed the user's editor and killed the session.
2. **Test in-process only.** Every interaction must be reachable through a command-line flag where
   the app calls its own handlers (`--selftest*`, `--measure`, `--open-settings`, ...). Missing a
   flag? Add one.
3. **Messages only to your own windows.** Any posted window message needs an HWND that is non-null
   and owned (`GetWindowThreadProcessId`) by a PID you started. Check both or abort.
4. **Kill by PID only**, and only PIDs you started (exception below). Never by name. Never touch the user's
   editors, IDEs, language servers (including a `dotnet.exe` hosting one), browsers, terminals or
   Explorer. `dotnet build-server shutdown` is fine.
   **One exception: the user's own running Shotgun.** While working on Shotgun you may close and
   restart it when the work needs it (a locked exe, a new build to try), without asking. Find its
   PID and check that the process path is a `Shotgun.exe`; still never kill by name. Start it again
   afterwards, normally and with the user's real profile, and say that you did. Rules 6 and 7 are
   for test runs and do not apply to that start.
5. **No system-wide setting changes**: no theme registry, no DPI, no Run key, no default apps.
   Use in-app overrides (`--force-theme`, isolated profiles, fakes).
6. **Every visible run** has a hard `--exit-after N` and a process timeout, and takes the
   **desktop lock** first.
7. **Isolated profile for every automated run**: `--profile-dir <temp dir>` so settings, spool,
   logs and saved images never touch the user's real `%APPDATA%`, `%LOCALAPPDATA%` or Pictures.
   Delete the temp dir afterwards. (An earlier run left 144 test PNGs in the user's Pictures.)

## Desktop lock
Only one process may show windows or measure timing at a time.
- Lock file: `.desktop.lock` at the repo root (gitignored).
- Acquire atomically (fail if it exists), retry every 5 to 10 s, treat a lock older than 6 minutes
  as stale. Release in a `finally`. Use `tools/with-lock.ps1`.
- Builds, edits and unit tests do not need the lock.

## Git
- **Never commit logs** of any kind, anywhere. `*.log` is gitignored.
- **Never commit screenshots of the real desktop.** They leak browser tabs, window titles, other
  projects and hosts. Test evidence images must come from synthetic content, or stay local
  (`screenshots/` is gitignored).
- **Never log window titles** unless `--debug-log-titles` is passed.
- Agents do not commit, branch, push or rewrite history. The orchestrator commits at phase
  boundaries after verifying.

## Keep the user docs in step with the code
`docs/user/` holds the user documentation (Markdown, MkDocs Material) and `site/` the landing page. A push
to `main` that touches them publishes both (`.github/workflows/pages.yml`): the landing page at the root
and the docs under `/docs/`, so they describe `main`, not the last release. `docs/*.md` (V1, SETTINGS,
BACKLOG, FRICTION, ARCHITECTURE, TESTING, MEASUREMENTS) are for developers and are not published. The README is
a short front page: developer detail goes into those files, user detail into `docs/user/`.

- **A change a user can see or do updates its docs page in the same commit**: settings, defaults, keys,
  tools, toasts and other messages, tray menu items, file names and locations, flags, requirements. A new
  feature is documented where a user would look for it; a removed one leaves every page that mentions it.
- **Check the landing page (`site/index.html`) and `README.md`** when the change touches install,
  requirements, first steps or the feature list.
- **Pictures** in `docs/user/images/` are made only by `tools\docs-shots.ps1` (`--docs-shots`): the app
  renders its own windows over a generated desktop, in a light and a dark version. Never put a grab of the
  real desktop there. When a change alters something a picture shows, regenerate and look the pictures over.
  Pages show both versions, one after the other, with `#only-light` and `#only-dark` on the file names.
- **Build the docs** after editing them: `python -m mkdocs build --strict`
  (`python -m pip install -r requirements-docs.txt` first). It fails on a broken link or anchor. Link
  between pages with relative `.md` links. `site\preview.ps1` serves the landing page and docs together.
- **Keep `site_dir` in `mkdocs.yml`.** MkDocs' default output folder is `site/`, which it empties first,
  and `site/` is the landing page's source. Never pass `-d site`.

| Code | Page in `docs/user/` |
| --- | --- |
| `Overlay/`, `Capture/`, window snap, typed size, pick-time zoom | `capture.md`, `shortcuts.md` |
| `Editor/`, `Shotgun.Tools/`, the annotation model and renderer | `editor.md`, `shortcuts.md` |
| `Editor/OnScreenEditor.cs` and the on-screen toolbar | `on-screen.md` |
| `Output/`, the spool, clipboard, toasts, tray menu | `output.md`, `troubleshooting.md` |
| File name pattern and sanitizing | `file-names.md` |
| Settings pages, descriptors, the main window, the Status screen | `settings.md` |
| `AppSettings`, the settings store and migrations, logs, the Run key | `files.md`, `install.md` |
| `AppOptions.cs` (flags a user may pass) | `command-line.md` |
| Capture backends, HDR, the pipeline, single instance | `how-it-works.md` |
| `tools/`, the solution layout, `.github/workflows/` | `building.md` |
| A new way for something to fail, or a log line worth reading | `troubleshooting.md` |

Write like the existing pages: plain, short, concrete sentences, British spelling as in the UI (colour),
UI labels and keys in **bold**, no em dashes, no marketing words. Headings name what the section holds
("The editor", "Settings"), on the landing page too: no slogans ("One shortcut, one workflow", "An editor with
eleven tools", "A slow share never holds you up"). Run the humanizer over text other people
read (these pages, the landing page copy, the README) before handing it over; it changes wording only, never
a fact, a quoted UI string or a heading other pages link to. The docs theme (`docs-theme/`,
`docs/user/stylesheets/extra.css`) copies the landing page's tokens from `site/styles.css`; a change to
one look may need the same change in the other. Both follow the system's light or dark mode.

## Engineering
- Pin exact package versions in `Directory.Packages.props`. Warnings are errors.
- Your memory of Avalonia 11 APIs is often stale for 12. Check XML docs or reflection first and
  log every surprise in `docs/FRICTION.md` (tag STALE-KNOWLEDGE, MISSING-DOCS or MY-MISTAKE).
- `Avalonia.BuildServices` sends build-time telemetry: keep it excluded (`ExcludeAssets="all"`).
- Never touch a network path from the UI thread.
- Keep the pipeline seams in `docs/V1.md` section 2.2. Core never references a concrete feature.
