# Shotgun main window and settings: specification

This is the Settings of `docs/V1.md` 1.6; it replaced the first Settings window. It specifies a main window with a
navigation rail whose screens are settings pages and other screens, a way to declare each setting once, a sturdier
settings file, and Shotgun's own look for the whole app. `/CLAUDE.md` overrides anything here. V1.md 2.2 (pipeline seams) and
section 3 (quality gates) still apply.

It is written for growth in four directions: more destinations (uploaders, several folders), several hotkeys or
capture modes, screens that are not settings (history, status, updates), and many more editor options. None of
those are built here. Section 8 says what each will need, so that the first build does not block them.

## 1. Principles

1. **A setting is declared once.** Its name, description, default, range, validation and where it is stored are
   in one descriptor (section 4). The row, reset to default, undo, deep link, self-test and coverage test all
   come from that descriptor. No second table repeats any of it.
2. **Nothing is built before the window opens.** The composition root registers factories only. Start-up time
   and idle memory must not change (section 7).
3. **Changes apply at once.** There is no Save button. Undo and redo cover the changes made in the window while
   it is open.
4. **Every writer goes through the same door.** The window, undo, reset, deep links and the harness change
   settings through `SettingsService`, so gates (section 3.3) cannot be skipped.
5. **No reflection in shipped code.** The app is published trimmed with the trim analyzer on and warnings as
   errors. Descriptors use explicit lambdas. Controls are built in code, as in the rest of the app. Unit tests
   are not trimmed and may reflect.
6. **Core stays UI-free and names no concrete feature.** Schema types, the service, the history and the
   migrations are in `Shotgun.Core`. Screens, controls and page definitions are in `Shotgun.App`. Pages are
   registered in `AppHost.Compose`.

## 2. The window

### 2.1 Layout

```
+--------------------------------------------------------------------------+
| (icon) Shotgun  v0.1.0                          undo redo    _  []  X    |  top bar, 48
+------+----------------+--------------------------------------------------+
| rail | ON THIS PAGE   |  Title  subtitle                                 |  page header (does not scroll)
|  72  | Section A      |  One or two sentences of intro.                  |
|      | Section B      | +----------------------------------------------+ |
|      |      196       | | SECTION A  caption                           | |  card
|      |                | | Name                              [control]  | |  row
|      |                | | Description of what it does.                 | |
|      |                | +----------------------------------------------+ |
+------+----------------+--------------------------------------------------+
```

- **Top bar**, 48 px: app icon, the word "Shotgun", the version in small secondary text, a spacer, Undo and Redo
  (30 px icon buttons, tooltips "Undo (Ctrl+Z)" and "Redo (Ctrl+Y)"), then the caption buttons (46 px wide, full
  height; Close hovers to the error fill with white text). The top bar is the drag area.
- **Rail**, 72 px: one button per screen, a 22 px glyph over an uppercase label. The selected screen has accent
  text, an 8% accent fill and a 2 px accent bar on the left. Order: Capture, Output, Editor, General, and Status
  at the bottom of the rail. Tooltip: the title and its shortcut, plus the reason when it shows an attention dot.
  When more screens are registered than fit (about seven at the minimum height), Status stays pinned at the bottom
  and the others scroll by whole items above it (the wheel over the rail; arrow keys, Alt+digit and deep links bring
  the selected item into view), with a small chevron above or below where items are out of view.
- **"On this page"**, 196 px, on settings pages only: one entry per section. Below a window width of 1180 px it
  narrows to 132 px; below 900 px it is hidden.
- **Content**: max width 940 px, page padding 28 px (20 px at the sides below 1180 px), 64 px at the bottom.
  The page header (title 20/600, subtitle beside it, intro paragraph up to 620 px wide) sits above the scroll
  area and does not scroll, so anchors need no offset and a focused row is never hidden under it.
- Default size 1100 x 760, minimum 760 x 520. Opened centred on a work area by `SettingsPlacement.Fit`.
- The window is created hidden (DWM-cloaked) and shown after its first frame is drawn; if no frame arrives within
  1 s it is shown anyway and the log says so.

### 2.2 Title bar

The top bar is drawn by the app: `ExtendClientAreaToDecorationsHint` with
`WindowDecorationProperties.ElementRole` on the drag area and the caption buttons, so resize borders, snap,
maximise and Win+Shift+Arrow stay Windows' own (the window keeps its caption, thick-frame and min / max
styles).

In this mode Avalonia 12 draws its own title bar and caption buttons in a layer above the content; Windows
draws none. They are removed with a decorations template that returns empty content (`NoDrawnDecorations` in
`Shell/MainWindow.cs`), and the top bar's own buttons carry the minimise, maximise and close roles. The
self-test checks it in-process by sending `WM_NCHITTEST` to our own window: the drag area answers caption,
Undo and Redo answer client, the three buttons answer their own codes, and the resize borders sit outside the
client area. Maximised, the client area is exactly the work area. The snap-layouts flyout on hovering the
maximise button can only be checked by hand.

### 2.3 Screens

```csharp
internal interface IScreen : IDisposable
{
    string Id { get; }            // "capture", "status"; stable, used in deep links and state.json
    string Title { get; }
    string Glyph { get; }         // Segoe Fluent Icons code point
    Control CreateView(ScreenContext context);   // called once, on the first visit
    void OnActivated();           // the screen became visible
    void OnDeactivated();         // another screen is shown; a heavy screen drops what it can
    Attention Attention { get; }  // None, Warning (amber), Error (red), with a one-line reason
    event Action? AttentionChanged;
}
internal sealed record ScreenRegistration(string Id, int Order, bool AtBottom, Func<IScreen> Create);
internal sealed record ScreenContext(SettingsService Settings, SettingsHistory History, AppServices Services,
    PendingFlag HistoryStepPending);          // set while an undo or redo waits for a gate (4.4)
```

- `ScreenRegistry` holds `ScreenRegistration`s, added in `AppHost.Compose` from one table (`Shell/AppScreens.cs`:
  the settings pages with their order, then Status). The coverage tests and the self-test read the same table and
  the registry, so a new page is covered without editing them. It rejects duplicate ids and counts factory calls
  (section 7).
- A view is built on the first visit and kept while the window is open. Each screen keeps its scroll position.
  Closing the window disposes every screen; a screen stops its work in `Dispose` (a check that answers later is
  dropped by a ticket or a disposed flag).
- A settings page is an `IScreen` implemented once (`SettingsPageScreen`) over a `SettingsPage` descriptor.
- The **Status** screen is a hand-built screen: cards for the capture shortcut (registered, or why not), the
  save folder (reachable, will be created, unreachable), the spool (pending count, last error, **Retry now**,
  **Open spool folder**), the app (version, build time, the capture backend asked for and the one that read the last frame,
  **Open logs folder**) and the settings file (saved; not saved, with the last write's error; not saved this
  session, with why). Two columns: the shortcut and the save folder, then the spool across both (the longest text and
  the actions), then the app and the settings file; the cards of a row share its height. The spool's two buttons are
  shown only while images wait (buttons that can do nothing are not shown), and its text comes from the same
  describer as the Output page's spool row (`SpoolSummary`). It refreshes from the existing events
  (`HotkeyStatusChanged`, `SpoolChanged`, the settings file's save state) and only while it is the visible screen.

### 2.4 Navigation and keyboard

- Alt+1 to Alt+9 open the screens in rail order, read from the physical digit keys. Handled in a window-level
  tunnel handler; the hotkey recorder has priority while it records.
- The rail, "On this page" and every choice-card group are `ListBox`es: one Tab stop each, arrow keys move,
  Home and End jump. (In Avalonia 12 `ListBox` has `KeyboardNavigation.TabNavigation` `Once` by default.)
- Ctrl+Z undoes and Ctrl+Y or Ctrl+Shift+Z redoes, wherever the focus is, except inside a text box, which keeps
  its own undo.
- Esc cancels a recording or an edit in progress. It does not close the window.
- Focus is shown by a 2 px accent outline, 2 px away from the control, only for keyboard focus.
- **The keyboard focus stays where the person put it.** Avalonia 12 drops the focus of a control that becomes
  disabled and does not give it back, and Tab then starts again at the top of the window (FRICTION P13-15). So a row
  that stops taking input for a moment (4.4, 6) remembers the focused element and focuses it again, with its ring as it
  was, when it takes input again, unless the focus has moved meanwhile; a commit that completes at once never stops the
  row taking input. A control that hides or disables itself while it has the focus hands it on first: Reset to the
  row's control, Clear to the shortcut field, Retry now (busy) to Open spool folder, the spool's buttons (nothing left
  waiting) to the next control.
- **"On this page"**: the highlighted entry is the last section whose top is at or above the scroll offset plus
  90 px; at the end of the page the last entry wins. Clicking an entry scrolls its card to 20 px below the top,
  flashes the card (accent border and ring fading over 0.9 s) and pins the highlight until the user scrolls by
  wheel, key or the scroll bar: only a change of the scroll offset that such input caused lets the pin go. A key that
  goes to a control and scrolls nothing (Space on a switch, arrows in a list), or any input on a page too short to
  scroll, keeps the pinned or clicked entry.
- **Deep links**: `--open-settings [screen[#key]]` (for example `--open-settings capture#capture.hotkey`) and
  toast actions open the screen, scroll to the row, flash its card and focus its control. An unknown screen or
  key opens the first screen and logs a warning. "Shortcut unavailable" opens `capture#capture.hotkey` and
  "Settings could not be saved" opens `status`; they are the only toasts whose action opens Settings ("Saved locally,
  will retry" opens the spool folder in Explorer).
- **Opening**: the tray's Settings, a second launch, a toast action and `--open-settings` all call one method
  (`AppHost.ShowSettings`). The window is built then; asked for again while it is open, it comes forward (restored
  if minimised, to normal or maximised as it was) and follows the link, if any. A left click on the tray icon does
  nothing.
- **Coming forward, politely.** Windows' foreground lock keeps a background process's window behind. A second launch,
  which the person just started and so may take the foreground, first grants that right to the running instance
  (`AllowSetForegroundWindow` with the process id the instance publishes in a small named section), then signals it.
  The running instance asks for the foreground for its own window (`SetForegroundWindow`), also for a window it has just
  created for that launch (once its first frame is on screen); if Windows refuses, the taskbar button flashes until the
  person switches to it (`FlashWindowEx`). Never `AttachThreadInput`, never synthetic input, and an automated run never
  asks for the foreground at all.
- The last screen and the window size are remembered in `state.json` (section 3.5).

### 2.5 Attention

A dot on a rail button, and on the matching "On this page" entry, says something there needs action: amber for
"needs attention", red for "broken". The dot is 8 px with a 2 px ring in the rail colour. State is never shown
by colour alone: the tooltip and the row itself say what is wrong, and the rail item's and the entry's automation
help text carries the reason ("Needs attention: ...", "Not working: ...").

First build: the capture shortcut could not be registered (Capture, red); the save folder is unreachable while Save to
a folder or Copy also saves is on, or images are waiting in the spool after a failed move (Output, amber); launch at sign-in is
registered for another copy or turned off in Task Manager (General, amber); settings.json could not be written
(Status, red) or is not saved this session because it is from a newer version or could not be read (Status, amber).
The Status screen shows the same states.

Attention is pushed into a small hub by the services that own the state, so a later feature can show it on the
tray while the window is closed. The hub costs nothing until something pushes.

- **A section's dot never shows without the rail's.** The rail's dot is the hub's state for the screen, and, once the
  page's rows are built, the worst of their status providers. A row that is off (`EnabledWhen` false) raises no
  attention.
- **What lives outside the window is checked when it opens**, once, off the UI thread and bounded (never before the
  window opens, never on the UI thread): the save folder's reachability and the launch-at-sign-in registration, so
  the rail shows their dots before their pages are visited. While the window is open the existing mechanisms keep them
  current: the folder row and the Status screen check after a change, a reactor checks again when Save to a folder, Copy also
  saves or the folder changes (and clears the folder's attention while both are off), and every read of the registration by
  the row's source updates the hub. Nothing checks while the window is closed; the next opening corrects a stale dot.

## 3. Settings model and service

### 3.1 The file

`%APPDATA%\Shotgun\settings.json`, System.Text.Json source generation, no polymorphic deserialization, atomic
write, as in V1.md 1.6. The model stays one typed `AppSettings` record with a section record per feature.
Changes to how it is loaded:

- **Migrations** are ordered steps, one per version, over `System.Text.Json.Nodes` before typed deserialization
  (`Settings/Migration/`). The v1 to v2 step moves out of `Normalize`; it stays content-based, because v1 files
  without a `version` member exist; such a file counts as version 1. The migrated file is written at load.
  Before that, the original is copied to `settings.json.v<old>.bak`. A backup is never overwritten: one with the
  same bytes is used as it is (a file whose rewrite keeps failing is migrated at every start), any other gets the
  next free name (`settings.json.v1-1.bak`, `-2`...). If the copy fails, the file is left as it is. A rewrite that
  fails is a save failure (3.2). A current-version file takes a fast path that does not build a node tree.
- **A file from a newer version**, or one whose top-level `version` is there but not a 32-bit whole number
  (`99999999999`, `"3"`, `2.5`, `null`), is never migrated, never quarantined and never saved: the app keeps running
  on what it understood, saving is turned off for the session, and a toast says so. It is read section by section
  through the generated metadata, and within a section that fails, member by member, so a member whose type changed
  in that version (`"folderTimeoutSeconds": 2.5`, `"saveFolder": { "id": "nas" }`) costs only that member, which keeps
  its default and is logged. A file that is not JSON at all is corrupt whatever version it says (the rename keeps
  every byte of it).
- **A file that cannot be read** (another program has it open without sharing, access is denied) is tried again for
  about a second (waits of 50, 100, 150, 250 and 450 ms; a normal start reads once and never waits). If it stays
  unreadable, the defaults are used for the session, the file is left alone, saving is turned off (a save would
  replace the user's settings with the defaults), and the newer-version toast says so.
- **Unknown members survive** a load and save, at every level (`[JsonExtensionData]`). The type that holds
  them compares by content, because the settings records must keep value equality: the service treats an
  update that changes nothing as no change.
- **An unknown enum word** becomes the default with a logged issue. It no longer quarantines the whole file.
- **`Normalize` is per section**: each section record repairs its own values and reports its issues. It also applies
  the rows' rules that need only the text, so a hand-edited value meets the same rule as a typed one: a save folder
  that is not a full path (`"relative\\shots"` would resolve against the working directory) becomes the default
  folder (`Shotgun.Core.Output.SaveFolderPath`, which the folder row uses too). The file name pattern is not repaired:
  it is made safe whenever it is used (an unknown token is written as text, a name with nothing left falls back to the
  default), so a pattern the row would refuse is only logged; replacing it would throw the user's text away for no
  safety.
- A corrupt file is still renamed to `settings.json.bad-<timestamp>` with a toast.

### 3.2 SettingsService

`Shotgun.Core.Settings.SettingsService` takes over from `AppHost`: the current value, updates, the coalescing
single-writer save loop, flush on quit.

```csharp
public enum ChangeOrigin { Load, Ui, Undo, Editor, Pipeline, Sync, Harness }
public sealed record SettingsChange(AppSettings Before, AppSettings After, string What, ChangeOrigin Origin);
public sealed record CommitResult(bool Applied, string? Error = null);

public sealed class SettingsService
{
    public AppSettings Current { get; }
    public event Action<SettingsChange>? Changed;      // raised on the caller's thread, after the change
    public CommitResult Update(Func<AppSettings, AppSettings> change, string what, ChangeOrigin origin);
    public ValueTask<CommitResult> UpdateAsync(Func<AppSettings, AppSettings> change, string what,
        ChangeOrigin origin);                          // ordered; runs the gates first
    public void AddGate(ISettingGate gate);
    public string? SavingDisabledReason { get; }       // a newer or unreadable file: nothing is saved this session
    public string? LastSaveError { get; }              // the last write failed; a later good write clears it
    public event Action? SaveStatusChanged;            // raised on the thread that wrote
    public Task Saved { get; }
    public bool Flush(TimeSpan max);                   // blocks
    public Task<bool> FlushAsync(TimeSpan max);        // the UI thread's, on quit
}
```

- **Reactors** subscribe to `Changed` and compare `Before` and `After`: the theme, the spool's folder timeout.
  They replace the special cases inside today's `UpdateSettings`. Each subscriber of every event of the service, the
  history and the value sources is called on its own (`SafeInvoke`): one that throws is logged and can stop neither
  the others nor make a committed change look refused.
- **Origins.** `Sync` is the stored copy of an outside value brought in line with it (the launch-at-sign-in flag
  synced to the Run key): not a user change, nothing outside is written for it, and a reactor that skips `Load`
  still sees it.
- **Save failures are shown.** A failed write (also a migrated file that cannot be written back at start-up) is kept
  in `LastSaveError` until a later write works. The Status screen shows it while it lasts: a red dot through the
  attention hub (`status#settings`; amber while saving is off for the session) and its Settings file card. A toast
  ("Settings could not be saved", with Open Status) says so when saving starts to fail, at most once every ten
  minutes, never for every failed save.
- **Quit** waits, at most 2 s in all, until no `UpdateAsync` is pending (a gate still answering, whose answer comes
  back on the UI thread, so the UI thread waits with `FlushAsync` and does not block) and the last write has
  finished. `Flush` and `FlushAsync` return false on a timeout or when the last write failed. `Dispose` stops saving
  and disposes nothing a late gate answer still uses: a change committed after Quit stopped waiting applies in memory
  only.
- `AppHost` keeps one-line forwarders (`Settings`, `UpdateSettings`, `SettingsSaved`) so the harness call sites
  stay as they are.

### 3.3 Gates

Some changes can fail outside the app: registering a hotkey, writing the Run key. A gate vetoes such a change
before it is committed.

```csharp
public interface ISettingGate
{
    bool Applies(AppSettings before, AppSettings after);
    ValueTask<CommitResult> TryApplyAsync(AppSettings before, AppSettings after);
}
```

- `UpdateAsync` runs every gate that applies. If one refuses, `Current` and the file are untouched and the
  error goes back to the caller, which shows it in the row and puts the control back. Gates that had already
  applied for the same change are undone, by calling them with before and after swapped.
- `Update` does not run gates. A change that a gate applies to throws there, so a gate cannot be skipped by
  using the synchronous call.
- Every `UpdateAsync` is ordered, gated or not: one made while another is still waiting for its gate runs after it,
  and decides on the settings that one left which gates apply (a request to set the shortcut back is not "already
  done" because the pending change has not landed yet). With nothing pending and no gate that applies it completes at
  once. After the gates, the change function is applied again to the then-current settings, so a change made
  meanwhile with `Update` (a counter, the editor's style) is kept. This is correct because only gated updates change
  what gates look at.
- While a gated update is pending the service says so (`IsGatePending`, with an event), so Undo and Redo can be
  disabled. The event is raised before any gate runs, also for one that answers at once, so a row does not use it: a
  row takes no input from the moment its own commit has not completed synchronously (a gate waiting, the launch row's
  read of the Run key on a worker), gate or not, and its commits run one after another.
- Gates are implemented in `Shotgun.App` (`HotkeyGate`: register first, keep the old chord on failure;
  `StartupGate`) and added in `Compose`.
- An automated run never takes a real shortcut: it registers only the self-tests' probe chords
  (Ctrl+Alt+Shift+F13 to F24) and accepts any other chord without registering it. The row then says "Not
  registered: test runs never take the global shortcut."

### 3.4 Settings and state

A member of `AppSettings` that the app writes for itself and that has no row is state, not a setting. Today
that is `Output.NextCounter`. State members are listed in one explicit table (`SettingsSchema.StateKeys`):
reset-all leaves them alone, the history never sees them, and the coverage test accepts them without a
descriptor. A member is in that table or has a descriptor, never both.

A member that has a row and is also written elsewhere is a setting: the editor's colour and stroke (the editor
remembers the last ones picked) and launch at sign-in (the stored flag is a cache; its row reads the Run key).
Such a setting is undoable like any other, and the history's stale check (4.4) covers the other writer.

### 3.5 Window state

`%LOCALAPPDATA%\Shotgun\state.json` (under `--profile-dir`: `DIR\local\Shotgun\state.json`) holds the last
screen and the window size. Same store rules as settings (source generation, atomic write, defaults when
missing or corrupt, no toast). It is not part of undo.

## 4. Declaring settings

### 4.1 Types (`Shotgun.Core/Settings/Schema/`)

```csharp
public readonly record struct SettingKey(string Path);          // "output.saveFolder"; stable, used in deep links
public sealed record Lens<T>(Func<AppSettings, T> Get, Func<AppSettings, T, AppSettings> Set);
public enum EditorHint { Toggle, Choice, Number, Text, Custom }
public enum Severity { Info, Warning, Error }
public sealed record Validation(Severity Severity, string Message);
public sealed record Choice<T>(T Value, string Label, string? Description);
public sealed record NumberRange(decimal Min, decimal Max, decimal Step, string? Unit);

public abstract record SettingDescriptor(SettingKey Key, string Name, string Description, EditorHint Hint)
{
    public Func<AppSettings, bool>? EnabledWhen { get; init; }  // e.g. folder rows while Save to folder is off
    public bool RestartRequired { get; init; }
    public bool Advanced { get; init; }                         // reserved: Simple / Full
    public IReadOnlyList<string> Keywords { get; init; } = [];  // reserved: search
}
public sealed record SettingDescriptor<T>(SettingKey Key, string Name, string Description, EditorHint Hint,
    Lens<T> Lens, T Default) : SettingDescriptor(Key, Name, Description, Hint)
{
    public Func<T, Validation?>? Validate { get; init; }
    public IReadOnlyList<Choice<T>>? Choices { get; init; }
    public NumberRange? Range { get; init; }
    public Func<T, string>? Format { get; init; }               // the value in words, e.g. "the default folder"
    public IReadOnlyList<T>? Samples { get; init; }             // values of its own domain that Choices and Range do
}                                                               // not describe (a pattern, the palette's colours)

public interface IValueSource<T>
{
    T Current { get; }
    event Action? Changed;
    ValueTask<CommitResult> CommitAsync(T value, ChangeOrigin origin);
}
```

- A row reads and writes through an `IValueSource<T>`. The default source wraps the descriptor's lens over
  `SettingsService`. A setting whose real value lives elsewhere supplies its own: launch at sign-in reads the
  Run key (or the profile fake), and a later uploader token will read a secret store. The descriptor is the
  same either way.
- **Validation keeps the last valid value.** An invalid entry stays visible in the control with its message
  under the row; the setting is not changed until the entry is valid.
- A section may have a validator across its rows (two shortcuts on the same key).

### 4.2 Pages (`Shotgun.App`)

```csharp
internal sealed record SettingsPage(string Id, string Title, string Subtitle, string Intro, string Glyph,
    IReadOnlyList<SettingsSection> Sections);
internal sealed record SettingsSection(string Id, string Heading, string? Caption,
    IReadOnlyList<PageRow> Rows, Func<AppSettings, IReadOnlyList<Validation>>? Validate = null);
internal abstract record PageRow;                         // a SettingRow or an InfoRow
internal sealed record SettingRow(SettingDescriptor Descriptor,
    Func<RowContext, IRowEditor>? CustomEditor = null,    // for EditorHint.Custom
    Func<RowContext, IStatusProvider>? Status = null) : PageRow;
internal sealed record InfoRow(...) : PageRow;            // text and buttons that are not a setting
```

- An editor is an `IRowEditor`, not a bare control: undo and deep links need to know what takes the focus, and
  the self-test drives the editor through it.
- `SettingRow.WithSource<T>` gives a row its own value source (launch at sign-in reads the Run key).
- `SettingRow.Layout` chooses cards or segments for a choice; the default is cards when any choice has a
  description.
- An `InfoRow` shows things that are not settings on a settings page: the version and **Open logs folder**,
  the spool status with **Retry now**.
- An editor that holds something beyond its control (a recording, a pause of the global hotkey, a running
  check) also implements `IRowEditorLifetime`: it is told when its screen is hidden and is disposed with the
  row.
- A row's status provider feeds the dot on its section's "On this page" entry (the Shortcut entry's dot is the
  hotkey row's status) and, once the page is built, the rail's (2.5). The rail's dot also comes from the attention
  hub, whose keys are `screen`, `screen#section` and `screen#row` (`output#spool` is the spool row inside the Folder
  section, `general#general.launchAtSignIn` the launch row).
- An info row's control that is `IDisposable` is disposed with the row. A deep link to an info row focuses the control
  when it takes the focus, else its enabled accent button (its main action: Retry now), else its first enabled
  button, else nothing (the spool row with nothing waiting shows no buttons).

- One page file per feature, next to the feature: `Capture/CaptureSettingsPage.cs`,
  `Output/OutputSettingsPage.cs`, `Editor/EditorSettingsPage.cs`, `Shell/GeneralSettingsPage.cs`. Each has a
  static `Build` that returns the page; `Shell/AppScreens.cs` lists each page once with its order, and `Compose`
  registers that table as factories (one helper for every page).
- The generic renderer (`Settings/Rendering/`) builds the header, the cards, the rows and the "On this page"
  list from a page. Editors for the four generic hints are in `Settings/Editors/`: `ToggleEditor`,
  `ChoiceCards` and `Segments`, `SliderWithBox`, `TextEditor`.
- Bespoke controls are reusable controls used as custom editors (`Settings/Controls/`): `HotkeyField` with
  `KeyCaps`, `FolderField`, `PatternField`, `PaletteField`. They are not schema kinds.

### 4.3 Pages of the first build

| Page | Section | Rows |
|---|---|---|
| Capture | Shortcut | Capture shortcut (`HotkeyField`) |
| | Annotate | Where the tools are (choice cards: In the editor window, On the screen, Off) |
| Output | Clipboard | Copy to the clipboard (toggle); Save also copies (toggle, off) |
| | Folder | Save to a folder (toggle); Copy also saves (toggle, off); Folder (`FolderField`); File name (`PatternField`); Give up after (number, 1 to 120 s); a spool status row with **Retry now** |
| Editor | Defaults | Colour (`PaletteField`); Stroke (segments) |
| General | Theme | App theme (choice cards: Dark, Light, Follow Windows) |
| | Start-up | Launch at sign-in (toggle, Run key source) |
| | About | Version, build time, **Open logs folder**; Licences, **Open licences** |

"Give up after" is `Output.FolderTimeoutSeconds`, which has no control today.

Folder, File name and Give up after are enabled, and the folder's reachability is attention, while Save to a folder or
Copy also saves is on (`OutputSettings.FolderInUse`).

### 4.4 Undo and redo

`Shotgun.Core.Settings.SettingsHistory`, created with the window and dropped when it closes.

- An entry is one setting: key, label, value before, value after, and its value source. Undo commits the
  before value through the same source, and so through the same gates.
- Before applying, the source's current value must still equal the entry's after value. If something else
  changed it (the editor remembering its style, the pipeline taking a counter), the entry is dropped.
- If a gate refuses (the old shortcut is now taken), the history does not move and the row shows the error.
- One history operation at a time; Undo and Redo are disabled while a gate is pending. An undo or redo that does not
  complete at once (it waits for a gate, or the launch row's read of the Run key) also stops every row taking input
  until it lands (`ScreenContext.HistoryStepPending`); one that completes at once disables nothing, so the focus stays
  where it is.
- Only changes made in the window are recorded. State members (3.4) have no row and so never enter the
  history; window state (3.5) is not recorded either.
- A stale entry is skipped and the next one is applied in the same Undo. Redo commits with the origin `Undo`.
- The history is right whatever happens while an undo or redo waits for its gate (the window disables its rows
  meanwhile, but the history does not rely on that). A change recorded meanwhile is a new change: it never extends
  an entry, and it clears the redo list. When the step lands, its entry leaves the list it came from, found by
  identity: an applied redo goes back on the undo list below the changes recorded meanwhile, an applied undo does not
  go on the redo list (the newer change cleared it). A Clear meanwhile drops it.
- Coalescing: one entry per slider drag (thumb drag start to end); one entry for typing while focus stays in a
  box; otherwise the same key within 1 s of the entry's last change, for at most 5 s from its first. The window
  slides with each change, so without the cap a run of quick clicks or arrow presses would be one entry however long
  it went on, and Undo would jump back past everything tried along the way; with it, Undo steps back about every 5 s
  of such a run.
- After an undo or redo the screen with that row is shown and the row's control gets the focus.

## 5. Look

Shotgun has its own palette and one accent colour, used by this window, the editor toolbar, toasts and the
overlay. Dark is the default for a new profile; Light and Follow Windows are choices. A saved theme is not
changed. No Mica, no acrylic: the toolbar and toasts become solid (`Overlay` fill, `Line2` border), so their
windows no longer need a transparency level.

### 5.1 Colours

Tokens live in `src/Shotgun.App/Theme/` as theme resources. Of the token names from before this palette, the three
the editor window still uses (`CardStroke`, `BannerBackground`, `EditorBackdrop`) map onto it; the others went
with the first Settings window.

| Token | Use | Dark | Light |
|---|---|---|---|
| `Bg0` | wells: log box, key field | `#141416` | `#e6e8ec` |
| `Bg1` | window, top bar, rail; inputs in dark | `#1a1b1e` | `#f3f4f6` |
| `Bg2` | page, choice cards; inputs in light (Bg1 on a Bg3 card is about 1.07:1 there) | `#222327` | `#ffffff` |
| `Bg3` | cards, buttons | `#2c2d32` | `#e9ebef` |
| `Line` | card borders, dividers | white 7% | `#1b1c20` 10% |
| `Line2` | hover borders, key caps | white 14% | `#1b1c20` 20% |
| `TextPrimary` | | `#f0f0f0` | `#1b1c20` |
| `TextSoft` | body a step down | `#d6d7db` | `#33353c` |
| `TextSecondary` | descriptions, captions | `#9a9ca3` | `#555962` |
| `TextFaint` | marks, and a disabled button's text; never other text | `#7a7c83` | `#666a73` |
| `Ink` | base of hover washes | `#ffffff` | `#1b1c20` |
| `Accent` | see below | to be chosen | to be chosen |
| `TextOnAccent` | | `#141416` | `#ffffff` |
| `Info` | links, information | `#4dc8e9` | `#066785` |
| `Success` | | `#a8df23` | `#3f6b0a` |
| `Warning` / `WarningText` | attention | `#f0c040` / `#f6d98c` | `#7a5200` / `#6b4700` |
| `Error` / `ErrorText` / `ErrorFill` | marks / text / fill under white text | `#e05555` / `#f08585` / `#bd3a3a` | `#c0392b` / `#b42318` / `#b42318` |
| `SwitchTrackOff` / `SwitchKnobOff` | | `#3a3b41` / `#b9bac0` | `#868a93` / `#ffffff` |
| `Overlay` | toolbar, toast, popups | `#141316` | `#ffffff` |

- **Accent.** One colour per theme. Every accent state derives from it: 3% `Ink` wash for hover on rail and
  list items; 6% accent fill and 40% accent border for a hovered choice card; 8% fill for a selected rail or
  list item; 10% fill and 60% border for a selected choice card; 18% as the 3 px focus ring of inputs. The
  fills are translucent and sit on an opaque base (`Bg2` for choice cards). `AccentHover`, for the accent
  button, is the lighter Fluent shade in dark and the darker one in light, so the text on it stays readable.
  Pressed is a 1 px shift down, not a colour.
- Editor toolbar states: hover 6% accent fill; selected tool 10% accent fill with an accent glyph; pressed a
  1 px shift; disabled 45% opacity. (The 3% `Ink` wash is too faint on the toolbar's dark fill.)
- The accent is chosen from samples: a theme self-test renders a sample sheet (a settings card, the toolbar
  and a selection frame, dark and light) for each candidate. Candidates: orange `#f86b33` / `#a8360f`, plus
  two or three others.
- The Fluent theme stays the base and is re-coloured through `FluentTheme.Palettes` (one
  `ColorPaletteResources` per variant, with `Accent` set), so switches, sliders and accent buttons use the
  Shotgun accent and not the Windows one (`src/Shotgun.App/Theme/`). The palette does not cover three things,
  which are overridden: Fluent's focus brush is white or black, not the accent; its text on an accent button
  and its switch knob are white, which fails contrast on the dark accent (both use `TextOnAccent`); and its
  light-theme accent hover is the lighter shade (see `AccentHover`).
- The keyboard focus ring is an adorner drawn outside the control with the adorner layer's clipping off;
  with clipping on, the ring is cut away. A ring may therefore overlap the edge of a scroll area.
- The toolbar and toast border is `Line2` composed over `Overlay` and set through DWM, which takes an opaque
  colour and follows the rounded corners. Their windows have no backdrop (no blur, acrylic or Mica).
- `AppHost.Accent` becomes one fixed colour, the dark theme's accent, whatever the app theme: the overlay
  frame is drawn over arbitrary screen content, and the `"accent"` annotation colour ends up in exported
  images, so neither may change with the theme. Window chrome uses the per-theme `Accent` token.
- Text is at least 4.5:1 against its background, including `TextOnAccent` on `Accent`, on the surfaces it is really
  drawn on: the selected rail item (8 % accent over `Bg1`), the selected "On this page" entry (8 % over `Bg2`), the
  selected segment (10 % over the segments frame's `Bg1`), the selected choice card (10 % over `Bg2`), the selected
  toolbar tool (10 % over `Overlay`). `TextFaint` is for marks, and for the text of a disabled button on a card
  (`Bg3`), which must reach 3:1 (WCAG asks nothing of inactive controls, but it must stay readable). `--selftest-theme`
  checks every accent candidate and reports which fail; the accent in use must pass.
- Windows high contrast is not handled, as before (`docs/ARCHITECTURE.md`, Known gaps).

### 5.2 Type

Segoe UI Variable (fallback Segoe UI), 13 px, line height 1.45. Numbers and key caps in Cascadia Mono
(fallback Consolas). Icons from Segoe Fluent Icons.

| Use | Size / weight | Notes |
|---|---|---|
| Page title | 20 / 600 | |
| Page subtitle | 13 / 400 | secondary, beside the title on its baseline, 12 px gap |
| Page intro | 13 / 400 | secondary, up to 620 px wide |
| Card heading | 11 / 700 | uppercase, letter spacing 0.14 em |
| Card caption | 12 / 400 | secondary; beside the heading when short, on its own line when it would wrap |
| Row name | 13 / 500 | |
| Row description | 12 / 400 | secondary, line height 1.4 |
| Hint under a card or row | 12 / 400 italic | secondary; warning and error variants use their text colours |
| Rail label | 11 / 600 | uppercase, letter spacing 0.05 em |
| "On this page" label | 11 / 700 | uppercase, 0.14 em, secondary |
| "On this page" entry | 13 / 400 | 600 and accent when selected; 12 below 1180 px |
| Choice card | 13 / 600 title, 11.5 / 400 description | |
| Control text | 13 / 500 | 600 on the accent button; 12 mono in number boxes |
| Status value | 18 / 600 | |

### 5.3 Geometry

- Radii: 8 for cards and choice cards, 6 for buttons and inputs, 5 for icon buttons and key caps, 99 for pills.
- Borders: 1 px `Line`. Selected bars (rail, "On this page") are 2 px accent. Key caps have a 2 px bottom border.
- Card: `Bg3`, 1 px `Line`, radius 8, padding 18, 16 px below it.
- Row: two columns, the text column and a control column 230 to 300 px wide, 20 px apart, centred vertically,
  12 px padding above and below, 1 px `Line` above every row except the first in its card. Every page uses this
  one row style. Every row, information rows included, reserves the 34 px of the reset button, so all controls
  end at the same x. Three controls are too wide for the control column and run under the row's text instead,
  ending at the control column's right edge: choice cards, the folder field and the file name field. The
  shortcut field stays in the column and wraps **Clear** onto a second line for a four-key chord.
- A disabled row (its `EnabledWhen` is false) is at 45% opacity and takes no input. A row that takes no input only
  for a moment (its commit waiting, an undo waiting) is not dimmed. In both, inputs, switches, sliders and buttons keep
  their own look (Fluent's disabled fills would dim them twice, or flash). A button disabled in a row that takes input
  (Clear at the default chord, Retry now while it retries) reads as disabled: no fill, the `Line` border, `TextFaint`
  text; an accent button the same. A button that could do nothing at all is not shown (the spool's with nothing
  waiting).
- Controls: button 32 px high (small 28), input 34, icon button 26 (30 for undo and redo), the switch as Fluent
  draws it (40 x 20) re-coloured, slider 4 px track with a 16 px thumb, number box 72 px wide and
  right-aligned. A neutral button on a card has the card's fill (`Bg3`) and is set apart by its `Line` border.
- Scroll bars: 10 px, thumb accent at 35%, full accent on hover.
- Motion: hovers 0.12 s; a screen fades in over 0.18 s rising 4 px. When Windows has animations turned off
  (`SPI_GETCLIENTAREAANIMATION`, re-read on a settings change) looping and decorative animation is off and
  everything rests in its settled look.

### 5.4 Where styles live

Only tokens and the few shared styles (focus ring, accent button, key cap) are application resources. Styles
used only by this window are in a `Styles` object the window loads, so the overlay, editor and toast, and
their warm-up, do not match against them.

## 6. Controls

- **Switch row.** The switch is right-aligned. If the change is refused, the switch goes back and the reason
  shows under the row.
- **Slider with number box and unit.** The slider applies while it moves. The box commits on Enter or when it
  loses focus: empty or non-numeric restores the current value; a value is snapped to the step and clamped,
  and a clamped value shows "Kept within 1 to 120" under the box for 2 s. The box reads a number as the current
  culture writes it, with its decimal separator and without thousands separators (in de-DE "12.4" is not 124: it
  restores the value). The value is in mono; the unit is in small secondary text after the box.
- **Reset to default.** An icon button at the end of a row, tooltip "Reset to default (10)". It is present only
  when the value differs from the default, and hidden without changing the layout otherwise; pressed with the
  keyboard, it hands the focus to the row's control before it hides.
- **Choice cards** for small enumerations: a grid of cards with a title and a one-line description. One Tab
  stop; arrows move and select. The selected card is not set apart by colour alone: its border is 2 px (the padding
  gives the pixel back, so nothing moves) and a check mark shows beside its title, like the rail's and "On this
  page"'s 2 px bar. Each card's description is its automation help text.
- **Hotkey field.** A field with key caps, then **Record** and **Clear** (reset to the default chord; disabled
  while the chord is the default). Recording the current chord again retries a failed registration. Click,
  Enter or Space starts recording: accent border and ring, "Press a key combination", held modifiers shown
  live, the button reads "Listening...". Esc or a click elsewhere cancels. Refusals and conflicts are shown
  under the row. While recording, the global hotkey is released (`AppServices.SuspendCaptureHotkey`, a counted
  pause in `CaptureHotkey`). The logic is `HotkeyRecorder` and `KeyMap`. It implements `IKeyRecorder` (`Shell/ShellKeys.cs`), so it takes
  keys before Alt+digit and Ctrl+Z while it records. Its automation name is the setting and the chord ("Capture
  shortcut: Ctrl+PrtScn"), or that it is listening and which modifiers are held, kept current. Clear pressed with the
  keyboard hands the focus to the field before it disables itself.
- **Folder field.** Text box, **Browse**, open-folder button, and the reachability line under it. The check
  runs off the UI thread (`CheckFolderAsync`); the picker start folder uses `SafePickerStartAsync`.
- **Pattern field.** Text box with the live preview, the note, and the token chips, as today. The chips take
  no focus: a click inserts the token at the caret, and twelve chips are not twelve Tab stops. A typed pattern the row
  refuses says that files keep the pattern in use until it is valid. A stored pattern the row would refuse
  (hand-edited) is the pattern in use, made safe when it is used (3.1): the row says so (an unknown token is written
  into file names as text; a pattern with nothing usable falls back to the default), and its preview is not dimmed.
- **Spool row** (Output, Folder): while images wait, the count, the next try and the last error under the row,
  **Open spool folder** and **Retry now**; with nothing waiting, "Nothing waiting" in their place.
- **Buttons.** Neutral (`Bg3`, `Line` border; hover: accent text and 50% accent border), accent (accent fill,
  `TextOnAccent`), and outline-danger. A busy button is disabled and its text changes ("Retrying...").
- **Toasts** from this window use the existing `ToastHost`.

## 7. Start-up, memory and budgets

- `Compose` registers `Func<IScreen>` and page factories and nothing else. No page builds its rows, no screen
  is created and no settings-only style is loaded before the window opens. No static initializer touches
  Avalonia.
- `ScreenRegistry` counts factory calls. The idle measurement (`IdleMeasure`) fails when the count is not 0.
- Attention sources and status providers subscribe only while the window is open.
- New measurement `--measure-settings`, run by `MeasureHarness` after the self-test runs, with these keys:
  `settings_open_ms` (from the call to the first frame presented), `settings_reopen_ms`,
  `settings_slowest_first_visit_ms` (the slowest first visit to a screen), `settings_retained_private_ws_mb` and
  `settings_retained_private_bytes_mb` (memory 5 s after closing, minus memory before opening, in the same
  process). Their budgets (`<key>_max`) are in `docs/budgets.json` at about 1.3 times the baseline (the worst of
  several runs, recorded in the file's description). `tools/gate.ps1` maps keys by name and fails on a budget whose
  measurement is missing (a renamed key must not pass as N/A) unless the budget is listed under `optional`. Every
  budgeted run, these included, uses the GDI capture backend (V1.md 3).
- The same run then does five more rounds of open, visit every screen and close, and reports what each added
  over the first close (`settings_reopen_rounds`, with `settings_growth_after_reopen_*` for the first round
  and `settings_growth_after_last_reopen_*` for the last). These are not budget keys: native memory moves by
  several MB between rounds without a trend. The leak check is `settings_windows_alive_after_gc`, which must
  be 0: no closed window survives a full collection. Each round runs in its own method, so the harness itself
  holds no window.
- Closing the window trims memory the same way the capture path does.
- Every existing budget must hold.

## 8. Room for growth (not built now)

- **Lists** (destinations, capture actions). Items have stable ids. An item's feature-specific options are a
  JSON object parsed by that feature's own `JsonTypeInfo<T>`, never by polymorphic deserialization. Records
  that hold collections lose value equality, which `SettingsService` relies on: add a `ValueList<T>` with
  structural equality and compare option objects with `JsonElement.DeepEquals`. Lenses address an item by id
  (`Lens<T>.Then`), and a list section opens an item as a sub-page with a way back.
- **Capture actions** stay flat: a hotkey, a source, the annotate mode and destination ids. V1.md 2.2's "no
  user-configurable task chains" stands. Hotkey registration becomes a reconcile from the wanted set to the
  registered set, with conflicts between our own chords checked before any registration, still inside a gate.
- **Secrets** (uploader tokens) are never written to `settings.json`. A secret row uses an `IValueSource`
  over a DPAPI-protected store.
- **A second hotkey row** (another capture action's shortcut) needs, besides its descriptor:
  - a value source per id: `CaptureHotkeySource` and `HotkeyStatusProvider` read the one capture hotkey of
    `AppServices` today; each needs the registration of its own id (`HotkeyWindow` ids, one `CaptureHotkey` per
    action), its own status and its own hub key (`capture#<action>` instead of the screen-wide `capture`);
  - pausing all of our chords while one field records, not only its own: a chord of another action pressed in the
    field must reach the field, not start that action (a pause counted per registration, all taken by one recording);
  - conflicts between our own chords found before anything is registered and reported as such ("Ctrl+PrtScn is
    already the shortcut of Capture window"), never as "used by another application": a section validator across the
    rows (4.1) for the message, and the reconcile of capture actions (above) inside the gate for the registration.
- **Per-tool editor options.** Tools in `Shotgun.Tools` reference Core only, so they contribute descriptors as
  data and the Editor page lists them. That needs `EditorSettingsPage.Build` to take the tool registry and append one
  section per tool that declares descriptors (a tool without any adds nothing); an option bag in `EditorSettings`
  for values that have no typed member (a `JsonObject` per tool id, read and written by the tool's own lenses and
  compared by content, so the service's no-change check still holds); and the coverage test counting those
  descriptors as leaves of the bag, so a tool's option without a descriptor, or a descriptor without a value, fails it.
- **Other screens** (history, updates). They use `OnDeactivated` and `Dispose` (the window closing) to drop bitmaps
  and cancel work (a `CancellationTokenSource` of their own, cancelled in `Dispose`), and push attention to the hub so
  the tray can show it.
- **Simple / Full.** `Advanced` marks a descriptor. When built: a switch in the top bar, and a note on a page
  when a hidden setting differs from its default.
- **Search.** `Keywords`, names and descriptions are the index.
- **Import and export, reset all.** Both go through `SettingsService`, and so through the gates. They change
  several gated settings at once, so a later gate can refuse after an earlier one applied, and today's undo (the
  earlier gate called again with before and after swapped) can fail too, leaving the outside state and the settings
  apart with only a log line. Before they are built, a gate gets a "make the outside state X" contract (idempotent,
  told only the wanted state, so undoing is just asking for the old state again), and when an undo fails the service
  commits what the outside actually holds (a registration that stuck is recorded as the setting) and reports it, so
  the two never disagree.

## 9. Tests

All GUI runs follow `/CLAUDE.md`: in-process flags only, `--profile-dir` in a temp directory, `--exit-after`,
the desktop lock.

**Unit tests**

- Migrations: fixtures per step; a v1 file with and without `version`; backup written and never overwritten; a
  newer-version file is not downgraded and turns saving off, also with members whose type changed and with a
  `version` that is not a whole number; the newer path reads every section; a migrated file that cannot be written
  back is a save error.
- Store: unknown members survive a load and save; an unknown enum word loads as the default with an issue
  (this replaces the test that expects quarantine); per-section normalization; a locked file is retried for about a
  second and then never saved, a short sharing violation costs only the retries, a normal start never waits.
- Service: a gate veto leaves `Current` and the file untouched; a gate that awaits re-applies the change on
  current settings; an update made while a gated one is pending runs after it; reactors get before and after, and
  one that throws stops neither the others nor the change; a burst of updates writes the last state once; flush
  waits for a pending gate and its write, gives up in time, and reports a failed last write; a late gate answer after
  Dispose is harmless; every enum reachable from `AppSettings` (lists and nested records included) has a lenient
  converter and none is written as a number.
- History: coalescing (and its 5 s cap) and stale entries with a fake clock; a refused undo leaves the history where
  it was; a change, a coalescing record or a Clear during a pending undo or redo.
- Launch at sign-in (`Shotgun.App.Tests`): the gate writes nothing when already in sync and refuses a write that does
  not take or fails; the source refuses a change the registration does not show after the service applied it, syncs
  with its own origin without starting another refresh, and refreshes twice per toggle, not three times.
- Schema: unique keys; lens laws for every descriptor (get after set returns the value; set of the current
  value changes nothing); each default equals the value in `new AppSettings()`.
- **Coverage**: reflect over the leaves of `AppSettings` (not `Version`, not the unknown-member holders); each
  has a descriptor or is in `StateKeys`, never both.
- Alt+digit routing; "On this page" selection for given offsets; the rail's layout with more screens than fit.
- The pages are those of `AppScreens` (no list of today's pages in a test); the registration table matches the pages
  it builds.
- The number box's parse with explicit cultures (en-US, de-DE, fr-FR); the spool describer; the backend in words; the
  stored-pattern line.

**Self-tests**

- `--selftest-settings` walks the schema: for every generic row, set each value through the row's control, check
  the live value and the saved file, undo, redo. It covers every scenario of the first Settings window's self-test
  (recording, modifiers, refusals, conflict, cancel, folder check, picker result, pattern and chips, retry, colour,
  stroke, launch at sign-in through the profile fake with the real Run key unchanged) and adds: undo through a
  gate, a deep link to a row, anchors, one Tab stop per list, the title-bar hit test, screen factories counted as 0
  before the window opens, and every way of opening the window (the tray menu item through the native menu's click
  path, a second launch through this profile's single-instance signal, the "Shortcut unavailable" toast's button),
  each with the window closed and open. It is a quality gate in V1.md section 3.
  - The walk takes its values from the descriptor (choices, both values of a bool, the range's ends and middle,
    `Samples`) and, for values that depend on the run, from the row's editor type (a folder in the test profile, the
    probe chords); a row with nothing to walk fails with what to add. The rail order, the Tab-stop walk and the walk's
    count come from the registry: a new page or screen is covered without edits.
  - Keyboard focus (2.4), from a probe of what Avalonia does with a control that becomes disabled: after a toggle
    whose commit waits (launch at sign-in, Space raised on the switch), with a second change waiting its turn and no
    false error; during and after an undo that waits (every row inert meanwhile); after Reset and Clear pressed with
    the keyboard; after a change held by a gate; a recording started with Enter whose commit completes at once never
    disables its row. Each time the focus and its ring come back.
  - Attention (2.5): the rail's dot with every section dot, the reason as automation help text, none for the folder
    while saving is off, and the checks when the window opens (an unreachable folder and a registration for another
    copy show on the rail before their pages are built; fixed while the window is closed, the next opening clears them).
  - The rail at a height where its screens do not fit; the Status cards' layout at the default and the minimum size;
    the spool's buttons shown only while images wait, and `output#spool` focusing Retry now; the shortcut field's
    automation name; the choice cards' non-colour cue and help text; "On this page" keeping the pin when Space goes to a
    switch and nothing scrolls, and letting go on PageDown; a minimised window, normal and maximised, restored as it
    was (cloaked, with show commands that activate nothing); the window shown by the fallback when its first frame is
    ignored; the second launch's foreground grant logged.
- `--selftest-theme`: Fluent resources (`ToggleSwitchFillOn`, `SliderTrackValueFill`, `SliderThumbBackground`,
  `AccentButtonBackground`, the overridden focus brush) resolve to the Shotgun accent in both variants; text
  tokens reach 4.5:1 on the surfaces they are used on; the toolbar and toast use the tokens; sample sheets are
  written to `--shots-dir` (synthetic content, kept local).
- `--selftest-dpi` case 7 runs its frame and snap checks on the main window (opened on the high-DPI monitor, waited
  for until its first frame is on screen).
- A self-test that seeds a corrupt or newer-version file gets a start-up toast; it waits for that toast to
  clear before it expects any other toast. `--selftest-faults` starts three children (`--selftest-settings-startup`)
  on a seeded settings.json: corrupt ("Settings were reset", the file renamed, the next change written), a version 3
  file with a member whose type changed, and one held open without sharing while the child starts ("Settings will not
  be saved", the Status screen's attention, the file byte for byte as it was). Each child clears its toast through
  the toast's own dismiss before it makes a change, and no other toast follows.

**By hand**: tray click, recording a physical shortcut, IME in the text fields, the folder picker, snap layouts
on the maximise button; the caption buttons clicked with the mouse (the self-test raises their `Click` and checks
their `WM_NCHITTEST` answers, but not Windows' own non-client click path); Settings coming to the front on a second
launch and from the tray while another window has the foreground, with the window open, minimised (normal and
maximised) and closed, and the taskbar button flashing when Windows refuses (an automated run never asks for the
foreground); Tab, Space and Enter through the rows with a screen reader running (the automation names and help texts).

## 10. Build order

Each phase leaves the app shippable with every gate passing. Phases 1 to 5 are done (`docs/FRICTION.md` phases 8
to 12).

1. **Model and service.** Sections 3 and 4.1, `SettingsHistory`, no visible change. The first Settings window
   kept working through an adapter over the new services.
2. **Look.** Section 5 for the toolbar, toasts and overlay; `--selftest-theme` and the accent sample sheets.
   The first Settings window was left as it was.
3. **Shell.** Sections 2, 4.2, 4.4 and 6 for the generic editors; the General and Editor pages; the Status
   screen. Opened only by a temporary flag; the tray still opened the first Settings window.
4. **Capture and Output pages.** The bespoke controls and the gate for the hotkey (the Run key's gate came
   with the General page).
5. **Switch over.** Every way of opening Settings opens the main window; the first window, its host interface
   and its self-test are deleted; budgets added; V1.md 1.6, the README and `docs/FRICTION.md` updated.
6. **Review** by a fresh pair of eyes, then fixes.
