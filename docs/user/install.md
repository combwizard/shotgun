# Install and uninstall

Shotgun has no installer. It is one file, `Shotgun.exe`, that you put in a folder and run, and it sits in the notification area. Uninstalling means deleting that file, plus the few leftovers listed under [Uninstall](#uninstall).

## Requirements

- Windows 10 or Windows 11.
- A 64-bit PC. The release is built for `win-x64` only.

`Shotgun.exe` is self-contained: it carries its own copy of .NET, so you do not need to install a runtime. It is about 64 MB.

You do not need administrator rights. Shotgun writes only to your own profile, to the folder you save images in, and to the current-user part of the registry when you turn on [launch at sign-in](#launch-at-sign-in).

## Install

1. Download `Shotgun.exe` from the [latest release](https://github.com/combwizard/shotgun/releases/latest).
2. Put it in a folder you will keep, for example `C:\Tools\Shotgun`.
3. Run `Shotgun.exe`.

Shotgun opens no window. Look for its icon in the notification area at the right end of the taskbar. If you do not see it, open the overflow with the small arrow, and drag the icon out to keep it visible. Hover the icon to see the capture shortcut, for example "Shotgun (Ctrl+PrtScn)".

Keep the exe where it is. [Launch at sign-in](#launch-at-sign-in) remembers its full path.

### Windows says "Windows protected your PC"

`Shotgun.exe` is not code-signed, so SmartScreen may warn about it the first time it runs. Click **More info**, then **Run anyway**.

If you would rather not run a downloaded exe, you can [build it yourself](building.md) from the source.

## First run

There is nothing to set up. Shotgun starts with these defaults:

- **Ctrl+PrtScn** starts a capture.
- After you pick a region, it opens in the [editor window](editor.md).
- **Done** copies the image to the clipboard and saves it as a PNG in `Pictures\Shotgun`.

[Getting started](getting-started.md) walks through the first capture.

Shotgun creates its files as it needs them:

| What | Where | Created |
| --- | --- | --- |
| Log | `%LOCALAPPDATA%\Shotgun\logs\shotgun-<date>.log` | At every start. One file per day, kept for 7 days. |
| Settings | `%APPDATA%\Shotgun\settings.json` | The first time a setting is saved: a change in Settings, or a colour or stroke size you pick in the editor (the editor remembers them). |
| Saved images | `Pictures\Shotgun`, or the folder you choose | At the first save, or when you choose **Open save folder** in the tray menu. |
| Spool | `%LOCALAPPDATA%\Shotgun\spool` | At the first save. Images wait here until they reach the save folder. |
| Window state | `%LOCALAPPDATA%\Shotgun\state.json` | When you close the Settings window. It remembers the last screen and the window size. |
| Licences | `%LOCALAPPDATA%\Shotgun\licences.txt` | When you choose **Open licences** in [Settings](settings.md#about). |

See [Files and logs](files.md) for what each file holds.

If another program already uses **Ctrl+PrtScn** (ShareX does, for example), a notification titled "Shortcut unavailable" appears at the bottom right, and the tray tooltip reads "Shotgun (hotkey unavailable)". Until you pick another shortcut in [Settings](settings.md), use **Capture region** in the tray menu. [Troubleshooting](troubleshooting.md) has more.

## Launch at sign-in

Launch at sign-in is off by default. To have Shotgun start in the tray when you sign in to Windows:

1. Right-click the tray icon and choose **Settings**.
2. Open **General** (or press **Alt+4**).
3. Turn on **Launch at sign-in**.

![The General screen of Settings, with the app theme, Launch at sign-in and the version](images/settings-general-light.png#only-light)
![The General screen of Settings, with the app theme, Launch at sign-in and the version](images/settings-general-dark.png#only-dark)

Shotgun writes a value named `Shotgun` under `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run`. Its data is the full, quoted path of `Shotgun.exe`. It is per user, so it needs no administrator rights. Turning the switch off deletes the value.

The row reads the registry every time, so it shows what Windows will really do:

| What the row says | Meaning |
| --- | --- |
| "Shotgun starts in the tray when you sign in to Windows" | The value is there and points at this `Shotgun.exe`. |
| "Turned off in Task Manager (Startup apps), so Windows will not start it" | The value is there, but Shotgun is disabled under **Startup apps** in Task Manager. Turn it on there. |
| "Registered for another copy of Shotgun; turn on to use this one" | The value points at another `Shotgun.exe`, for example the one you had before you moved it. Turn the switch on to point it at this one. |

In the last two cases the **General** entry in the rail also shows an amber dot.

## Only one copy runs

Running `Shotgun.exe` while it is already running starts no second copy. The running Shotgun opens its Settings window instead (or brings it to the front if it is open), and the new process exits. This is also a quick way to get to Settings when the tray icon is hidden.

## Upgrade

1. Right-click the tray icon and choose **Quit**. Windows will not let you replace a running exe.
2. Replace `Shotgun.exe` with the new one.
3. Run `Shotgun.exe` again.

Your settings are kept: they live in `%APPDATA%\Shotgun`, not next to the exe. Images still waiting in the spool are kept too, and Shotgun tries to move them to the save folder as soon as it starts.

If **Launch at sign-in** was on and the exe stayed in the same place, it keeps working. If you put the new exe somewhere else, the row says "Registered for another copy of Shotgun; turn on to use this one": turn it on again.

Shotgun does not check for updates, and it has no code that connects to the internet. Watch the [releases page](https://github.com/combwizard/shotgun/releases) to hear about new versions. The version you run is shown in the Settings window's top bar and under **General**, **About**, for example "Shotgun 0.1.1". Two copies can have the same version. The build time below it, such as "Build 2026-11-12 14:03", tells them apart, and it is also in the tray tooltip.

## Uninstall

1. If **Launch at sign-in** is on, turn it off first (Settings, **General**). This removes the registry value.
2. Make sure no images are waiting to be saved. While some are, the tray tooltip says how many (for example "1 image waiting to be saved") and the tray menu has **Open spool folder**. Those images exist only in the spool: copy them somewhere first if you want to keep them.
3. Right-click the tray icon and choose **Quit**.
4. Delete `Shotgun.exe`.

That removes the program. Shotgun leaves these behind, and each is safe to delete:

| What | Where | When it exists |
| --- | --- | --- |
| Settings | `%APPDATA%\Shotgun` (`settings.json`, plus `settings.json.bad-<timestamp>` or `settings.json.v1.bak` if a file was ever repaired or upgraded) | Once a setting was saved |
| Window state | `%LOCALAPPDATA%\Shotgun\state.json` | Once the Settings window was closed |
| Logs | `%LOCALAPPDATA%\Shotgun\logs` | Always |
| Licences | `%LOCALAPPDATA%\Shotgun\licences.txt` | Once you opened the licences from Settings |
| Spool | `%LOCALAPPDATA%\Shotgun\spool` | Once an image was saved. Usually empty, unless images were still waiting (step 2). |
| Launch at sign-in | `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run`, value `Shotgun` | Only if you left **Launch at sign-in** on |
| Your images | `Pictures\Shotgun`, or the folder you chose | These are your screenshots. Keep them or delete them as you like. |

To remove everything else in one go, delete the folders `%APPDATA%\Shotgun` and `%LOCALAPPDATA%\Shotgun`. Delete the registry value with Registry Editor if you left it behind.

Shotgun adds no Start menu entries, shortcuts, services, scheduled tasks or machine-wide settings.
