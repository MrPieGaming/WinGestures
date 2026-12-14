# WinGestures

Mac-style thumb-button gestures for Windows, made for the Keychron M5 (works with any mouse that has Back and Forward side buttons).

- **Hold Back (lower thumb button) and swipe**
  - **up**: Task View (Win+Tab)
  - **left / right**: switch virtual desktop (Win+Ctrl+Arrow). By default swiping **left** goes to the desktop on the **right**, like macOS natural swiping.
  - **down**: nothing
  - One action per press. The pointer stays where it is until you let go.
- **Hold Forward (upper thumb button) to scroll from an anchor**
  - Where you press becomes an invisible anchor. Move below it to scroll down, above it to scroll up.
  - It keeps scrolling while you hold the mouse away from the anchor, even without moving. Further away = faster, up to a cap.
  - A small dead zone around the anchor stops scrolling. Releasing the button stops at once. No momentum.
  - The pointer moves normally while you scroll, and the scrolling goes to whatever is under it, as with a scroll wheel. If you move past the point where full speed is reached, the anchor follows along, so moving back slows down or reverses the scroll straight away.
- **Just click** Back or Forward (press and release without swiping or leaving the dead zone) and you get a normal Back / Forward click.
- Everything else your mouse does passes through untouched.

It is a single small `.exe` (.NET Framework 4.8, which is built into Windows 10 and 11). No installer, no admin rights. It keeps itself up to date from this repository's releases (see [Updates](#updates)); apart from that it never touches the network.

## Download

1. Open the [latest release](../../releases/latest) and download **WinGestures.exe**.
2. Put it somewhere permanent that you can write to, for example `C:\Users\<you>\Apps\WinGestures\WinGestures.exe` (not `Program Files`, or it cannot update itself). If you use **Start with Windows**, it remembers this location; if you move the exe later, just run it once from the new place.

## First run

Double-click `WinGestures.exe`.

The exe is not code-signed, so the first time Windows may show **"Windows protected your PC"** (SmartScreen):

1. Click **More info**.
2. Click **Run anyway**.

If instead nothing seems to happen, or Windows says the file is blocked: right-click the exe → **Properties** → tick **Unblock** at the bottom → **OK**, then run it again.

WinGestures then sits in the notification area (bottom right; you may need to click **^** to see it, and you can drag it onto the taskbar to keep it visible). A short notice appears the first time.

### Keychron Launcher

Leave the two thumb buttons on their **default Back and Forward** functions in Keychron Launcher (or any other mouse software). WinGestures listens for the standard Back (XButton1) and Forward (XButton2) buttons; if they are remapped to keys or macros, it never sees them.

## Tray menu

Right-click the tray icon:

| Item | What it does |
| --- | --- |
| **Enabled** | Turns all gestures on or off. When off, the icon is greyed and the mouse behaves exactly as without WinGestures (the hook is removed). |
| **Settings...** | Opens the settings window (also: left-click the icon). |
| **Start with Windows** | Starts WinGestures when you sign in (per-user, no admin needed). |
| **Open log folder** | Opens `%APPDATA%\WinGestures\logs`. |
| *WinGestures 1.0.2* | The version you are running (greyed out, for reference). |
| **Check for updates...** | Checks GitHub now. When a newer version is known, this item reads **Install update x.y.z...** in bold. |
| **Exit** | Stops WinGestures. |

Only one copy runs at a time; starting it again just tells you it is already running.

## Settings

| Setting | Default | Range | Meaning |
| --- | --- | --- | --- |
| Scroll speed | 100 % | 10–400 % | How quickly the scroll speed grows as you move away from the anchor. |
| Maximum scroll speed | 15 notches/s | 0.5–40 | Speed cap. One notch = one click of a normal scroll wheel (usually 3 lines). |
| Dead zone | 10 px | 2–100 | No scrolling within this distance of the anchor. |
| Invert scroll direction | off | | On: moving the mouse down scrolls up. |
| Swipe distance | 60 px | 20–400 | How far you move while holding Back before a swipe counts. |
| Invert desktop direction | off | | Off = natural (swipe left → desktop on the right). On: swipe left → desktop on the left. |
| Check for updates automatically | on | | Checks GitHub one minute after start, then once a day. |
| Install updates automatically | on | | Installs a newer version by itself. Off: you get a notification and install with one click. |
| Debug logging | off | | Writes button and gesture events to the log. Never logs keyboard input. |

Distances are in logical pixels and are scaled for each monitor's display scaling, so they feel the same on a 100 % and a 200 % monitor.

Scroll speed grows with distance (to the power 1.4): just past the dead zone it creeps for fine control, and it picks up quickly as you move further. With the defaults, 10 px past the dead zone is about 0.4 notches per second, 30 px about 1.8, 60 px about 4.8, and the cap of 15 notches per second is reached about 135 px out. Moving further does not build up anything: the offset stops at that distance, so moving back towards the anchor slows down or reverses straight away.

**Apply** puts changes into effect while the window stays open, so you can tune them as you try; it is greyed out when nothing has changed. **OK** applies and closes, **Cancel** closes without applying anything not yet applied.

Settings are saved in `%APPDATA%\WinGestures\settings.ini`. Delete that file to go back to defaults.

## Updates

From version 1.0.2, WinGestures updates itself from this repository's [releases](../../releases):

- One minute after it starts, and then once a day, it asks GitHub for the latest release. This is an anonymous request to `api.github.com`; nothing about you or your PC is sent.
- If there is a newer version, it downloads `WinGestures.exe` and checks its size, its SHA-256 checksum (published with every release) and its version number. Anything that doesn't match is thrown away.
- It then waits until you are not holding a thumb button, puts the new exe in place of the old one, and restarts. A notification tells you it was updated. The whole switch takes about a second.

To decide yourself, untick **Install updates automatically** in Settings: you then get a notification, and clicking it (or **Install update...** in the tray menu) shows the update and installs it. Untick **Check for updates automatically** too to stop all network access; **Check for updates...** in the menu still works on demand.

The exe has to be in a folder you can write to for this to work. If it isn't, WinGestures tells you and offers to open the release page.

## Troubleshooting

**Nothing happens when I hold a thumb button.**
Check the tray icon is in colour (enabled). Make sure the buttons are plain Back/Forward in Keychron Launcher and in any other mouse software (Logi Options+, etc.), and that no other tool (AutoHotkey script, X-Mouse Button Control) is grabbing them. Turn on **Debug logging**, try again, and look in the log: every press should show up as `Back down` / `Forward down`.

**Gestures don't work over some windows (Task Manager, Registry Editor, installers, apps "Run as administrator").**
Windows does not let a normal program see or send input to windows that run with administrator rights. Over those windows the thumb buttons simply act as normal Back/Forward, and swipes/scrolling started elsewhere may not reach them. If you need gestures there too, run WinGestures itself as administrator (right-click → Run as administrator; to start it elevated at sign-in, create a Task Scheduler task with "Run with highest privileges" instead of using Start with Windows).

**Scrolling is jumpy in some old programs.**
WinGestures sends many small wheel steps for smooth scrolling. Modern apps (browsers, Office, Explorer, most Electron/UWP apps) use them directly. Some older programs collect them and only move a full notch (3 lines) at a time.

**The wrong window scrolls.**
Windows sends the wheel to the window under the pointer when *Settings → Bluetooth & devices → Mouse → Scroll inactive windows when hovering over them* is on (the default). Otherwise it goes to the focused window.

**The pointer seems frozen.**
While Back is held, the pointer is deliberately held where you pressed. It is released the moment you let go. If a release is ever lost (for example the mouse disconnects mid-gesture), click any other mouse button, which cancels the gesture. The same click also stops scrolling if a Forward release is ever lost. Gestures are also cancelled automatically when you lock the PC, it goes to sleep, you disable WinGestures, or Windows stops delivering input to it.

**Swiping switches desktops the "wrong" way.**
Tick **Invert desktop direction** in Settings.

**Swiping does nothing.**
You need more than one virtual desktop to switch (Win+Tab → New desktop). Swipe further, or lower **Swipe distance**.

**A gesture fires when I just wanted to click.**
Raise **Swipe distance** (Back) or **Dead zone** (Forward).

**Updating failed.**
Look in the log for the reason. You can always update by hand: exit WinGestures, download the new `WinGestures.exe` from the [releases](../../releases/latest), replace the old file and start it.

**I want it gone.**
Untick **Start with Windows**, choose **Exit**, delete the exe and the folder `%APPDATA%\WinGestures`.

### Logs

`%APPDATA%\WinGestures\logs\WinGestures.log` always records start-up, errors and events like sleep/resume and hook reinstalls. Button and gesture events are added only when **Debug logging** is on. The log is capped at about 1 MB (one older file is kept). Update checks and installs are logged too. WinGestures never logs keyboard input, and its only network access is the update check described above.

## How it works

- A low-level mouse hook (`WH_MOUSE_LL`) runs on its own high-priority thread. The callback only decides whether to block the event and queues a small record; all real work happens on a separate worker thread, so Windows never times out (and silently drops) the hook.
- Thumb-button presses are held back. When you release without a gesture, WinGestures sends the normal click itself with `SendInput`.
- While Back is held, pointer movement is blocked (so the pointer stays put) and measured instead. While Forward is held, the pointer moves normally and its distance from the anchor is measured.
- Anchor scrolling runs on a timer (about 125 Hz while scrolling) and sends wheel deltas smaller than 120, carrying the fractions between steps.
- Everything WinGestures injects is tagged, and the hook ignores its own input.
- While a gesture is held, WinGestures sends itself a tagged 1-pixel "heartbeat" move twice a second, which its hook swallows. If the hook stops seeing heartbeats (lock screen, hook removed by Windows), the gesture is cancelled and the hook is reinstalled, so scrolling can never run away.
- The hook is reinstalled after resume from sleep and after unlocking. Key combinations are sent as one atomic press-and-release batch, so no modifier key can stay down.
- Per-monitor DPI aware (v2): positions are physical pixels and distances are scaled by the DPI of the monitor where the gesture starts.

The gesture and scroll logic (`src/WinGestures/Core`) has no Win32 code and is covered by unit tests. The Win32 parts are in `src/WinGestures/Native`, the tray app in `src/WinGestures/App`.

## Building

Requires Windows, the .NET SDK (6 or later) and an internet connection for NuGet packages:

```powershell
dotnet build WinGestures.sln -c Release
dotnet test tests\WinGestures.Tests\WinGestures.Tests.csproj -c Release --no-build
```

The exe is `src\WinGestures\bin\Release\net48\WinGestures.exe`.

`tests\WinGestures.E2E` is an end-to-end check that injects synthetic thumb-button input into a running WinGestures and watches what it sends back. It moves the pointer, switches desktops and opens Task View, so it is meant for CI, not your own desktop.

GitHub Actions (`.github/workflows/build.yml`) builds, runs the unit tests, starts the exe and checks it stays running, runs the end-to-end check, and on a `v*` tag publishes a release with `WinGestures.exe` and its `WinGestures.exe.sha256` (which the updater uses). On other builds it also runs a real self-update: a copy built as version 0.0.1 is started with `--update-now` and must replace itself with the latest release and restart. To release a new version, raise `<Version>` in `src\WinGestures\WinGestures.csproj`, then:

```powershell
git tag v1.0.3
git push origin v1.0.3
```

Command-line options (not needed in normal use): `--no-update-check` (no network in this run), `--update-now` (check at once and install a newer release without asking).

The icon is generated by `tools\make-icon.ps1`.
