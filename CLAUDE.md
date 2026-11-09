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
4. **Kill by PID only**, and only PIDs you started. Never by name. Never touch the user's
   editors, IDEs, language servers (including a `dotnet.exe` hosting one), browsers, terminals or
   Explorer. `dotnet build-server shutdown` is fine.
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
- **The repo is public, history included.** No personal or machine details in anything committed
  (files, comments, test data, commit messages): no names, emails, usernames or user-profile paths,
  no machine name, no hardware or real monitor layout, no names of the user's other projects, apps
  or hosts. Measurement output must not record the machine name or absolute paths. Use synthetic
  fixtures. Run `python -I ~/.claude/pii-guard/scan.py audit` (local tool) before every push.
- Agents do not commit, branch, push or rewrite history. The orchestrator commits at phase
  boundaries after verifying.

## Engineering
- Pin exact package versions in `Directory.Packages.props`. Warnings are errors.
- Your memory of Avalonia 11 APIs is often stale for 12. Check XML docs or reflection first and
  log every surprise in `docs/FRICTION.md` (tag STALE-KNOWLEDGE, MISSING-DOCS or MY-MISTAKE).
- `Avalonia.BuildServices` sends build-time telemetry: keep it excluded (`ExcludeAssets="all"`).
- Never touch a network path from the UI thread.
- Keep the pipeline seams in `docs/V1.md` section 2.2. Core never references a concrete feature.
