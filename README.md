# WinGestures

Mac-style thumb-button gestures for Windows, made for the Keychron M5 (works with any mouse that has Back and Forward side buttons).

- **Hold Back (lower thumb button) and swipe**
  - **up**: Task View
  - **left / right**: switch virtual desktop. By default swiping **left** goes to the desktop on the **right**, like macOS natural swiping.
  - *Test builds:* the desktops slide with the mouse, like a trackpad swipe on macOS, and you let go to finish or cancel (see [Desktop slide](#desktop-slide-test-builds)).
  - Both go straight to Windows rather than as shortcut keys, so they work even while an app captures the keyboard, such as Parsec with *Immersive keyboard mode* or Remote Desktop (see [Direct desktop switching](#direct-desktop-switching)).
  - **down**: nothing
  - One action per press. The pointer stays where it is until you let go.
- **Hold Forward (upper thumb button) and move to drag-scroll**
  - Works like a finger: the page scrolls as you move the mouse up or down, in proportion to how far you move, and stops the moment you stop. Move down to scroll down, up to scroll up (or the other way round with **Invert scroll direction**).
  - Smooth: the movement is sent as a fine stream of small scroll steps. Vertical only, no momentum.
  - The pointer moves normally, and the scrolling goes to whatever is under it, as with a scroll wheel.
  - A small dead zone around where you pressed lets a press with a slight wobble still count as a click.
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
| *● Direct desktop switching: on / off / unavailable* | Status only (clicking it does nothing). Lime dot: swipes and Task View go straight to Windows. Grey dot: shortcut keys are used, because the setting is off or because Windows didn't allow it (hover for the reason). See [Direct desktop switching](#direct-desktop-switching). |
| **Check for updates...** | Checks GitHub now. When a newer version is known, this item reads **Install update x.y.z...** in bold. |
| **Exit** | Stops WinGestures. |

Only one copy runs at a time; starting it again just tells you it is already running.

## Settings

| Setting | Default | Range | Meaning |
| --- | --- | --- | --- |
| Scroll speed | 100 % | 10–400 % | How far the page scrolls per bit of mouse movement. At 100 %, each pixel of mouse movement scrolls about 1.7 px of a typical web page. |
| Dead zone | 10 px | 2–100 | Moving less than this (up or down) from where you pressed Forward still counts as a normal Forward click. |
| Invert scroll direction | off | | On: moving the mouse down scrolls up. |
| Swipe distance | 60 px | 20–400 | How far you move while holding Back before a swipe counts. With the desktop slide: how far a quick flick has to go to switch. |
| Invert desktop direction | off | | Off = natural (swipe left → desktop on the right). On: swipe left → desktop on the left. |
| Switch desktops and open Task View directly | on | | *Experimental.* On: asks Windows directly, so it works while Parsec or Remote Desktop captures the keyboard. Off: sends Win+Ctrl+Arrow and Win+Tab. |
| Slide desktops with the mouse, like macOS | on | | *Test builds only.* On: the desktops follow the mouse while you hold Back (see [Desktop slide](#desktop-slide-test-builds)). Off: one switch with Windows' own animation once you've moved the swipe distance. Needs direct switching. |
| Check for updates automatically | on | | Checks GitHub one minute after start, then once a day. |
| Install updates automatically | on | | Installs a newer version by itself. Off: you get a notification and install with one click. |
| Debug logging | off | | Writes button and gesture events to the log. Never logs keyboard input. |

Distances are in logical pixels and are scaled for each monitor's display scaling, so they feel the same on a 100 % and a 200 % monitor.

Scrolling follows your hand one to one: the same movement always scrolls the same amount, and the dead zone only counts once per press (after that every movement scrolls). Pointer acceleration in Windows applies, so a quick move scrolls further than a slow one, just as it moves the pointer further.

**Apply** puts changes into effect while the window stays open, so you can tune them as you try; it is greyed out when nothing has changed. **OK** applies and closes, **Cancel** closes without applying anything not yet applied.

Settings are saved in `%APPDATA%\WinGestures\settings.ini`. Delete that file to go back to defaults.

## Updates

From version 1.0.2, WinGestures updates itself from this repository's [releases](../../releases):

- One minute after it starts, and then once a day, it asks GitHub for the latest release. This is an anonymous request to `api.github.com`; nothing about you or your PC is sent.
- If there is a newer version, it downloads `WinGestures.exe` and checks its size, its SHA-256 checksum (published with every release) and its version number. Anything that doesn't match is thrown away.
- It then waits until you are not holding a thumb button, puts the new exe in place of the old one, and restarts. A notification tells you it was updated. The whole switch takes about a second.

To decide yourself, untick **Install updates automatically** in Settings: you then get a notification, and clicking it (or **Install update...** in the tray menu) shows the update and installs it. Untick **Check for updates automatically** too to stop all network access; **Check for updates...** in the menu still works on demand.

The exe has to be in a folder you can write to for this to work. If it isn't, WinGestures tells you and offers to open the release page.

**Test builds.** New features that may not stay are first published as *pre-releases* with versions like `1.2.0-beta.1`. Installed copies never update to a pre-release on their own; you download one by hand to try it. A test build then updates itself to the next regular release (`1.2.0` or later), whether or not that release keeps the feature.

## Direct desktop switching

*New in 1.1.0, experimental: it relies on an undocumented part of Windows, so it falls back to shortcut keys whenever that doesn't work. You can turn it off in Settings.*

Shortcut keys such as Win+Ctrl+Arrow and Win+Tab go to whichever app has the keyboard. Apps that capture the keyboard to forward it to another PC, such as **Parsec with Immersive keyboard mode** or Remote Desktop, would send them to that other PC. So WinGestures switches desktops and opens Task View without keys:

- **Desktops**: through the same interface Windows uses for its own desktop switching, with the same slide animation as Win+Ctrl+Arrow (on Windows 11 24H2 and later; older versions switch without the animation). Focus moves to the new desktop exactly as with the keys, so typing doesn't keep going to Parsec after you swipe away.
- **Task View**: through the shell command behind the taskbar's Task View button. (1.1.1 fixes swipe-up Task View when Direct desktop switching is on.)

Microsoft doesn't document the desktop interface and changes it between Windows versions. WinGestures recognises Windows 10, Windows 11 22H2/23H2 and Windows 11 24H2 or later, checks it against Windows' own record at start-up, and confirms every switch. If any of that fails (an unknown Windows build, or Explorer misbehaving), it **falls back to the shortcut keys**, shows a notification once, and the tray menu line turns grey (hover over it for the reason). Everything still works then, just not while another app captures the keyboard. WinGestures tries again after sleep or unlocking, or when you turn the setting off and on.

Scrolling and Back/Forward clicks are unaffected: like your real scroll wheel and buttons, they go to the window under the pointer, so over a Parsec window they reach the remote PC.

## Desktop slide (test builds)

*In test builds only, and may change or be dropped.* With **Slide desktops with the mouse** on, a sideways swipe with Back held works like a trackpad swipe between Spaces on macOS:

- **While you hold Back**, the current desktop and the next one slide with the mouse, with a dark gap between them. They move exactly as far as the pointer would, as if you were dragging the desktop. You can stop, hold, or move back.
- **Let go** past halfway, or with a quick flick of at least the **Swipe distance**, and it glides to the next desktop. Otherwise it glides back. The glide carries on at the speed your hand was moving and slows down smoothly to a stop, with no bounce. After a quick flick it follows the exact curve measured from a recording of macOS.
- **Where there is no desktop**, it stretches a little and springs back.
- **Up** still opens Task View, and a plain press is still a Back click.

Apps on both desktops keep playing during the slide, including videos, games and live wallpapers such as Wallpaper Engine. The slide shows them through live window previews from Windows. Windows really switches desktops halfway through the slide, so focus moves to the new desktop at that point. Chrome, Edge and apps built on them (Discord, VS Code, Spotify) pause drawing while their desktop isn't shown, so they look frozen on the smaller part of the screen until the switch. Desktop widgets such as Rainmeter skins, which Windows shows on every desktop, slide in with the new desktop as well. Window shadows don't show during the slide, and every desktop shows the current desktop's wallpaper.

If the slide can't be shown (direct switching unavailable, for example), the swipe switches desktops as before.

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

**Swipes go to the remote PC in Parsec or Remote Desktop.**
Check the tray menu: **Direct desktop switching** should have a lime-green dot. If it's grey, hover over it for the reason; to try again, turn **Switch desktops and open Task View directly** off and on in Settings. When it's grey, WinGestures uses shortcut keys, which an app that captures the keyboard receives instead of your PC.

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
- While Back is held, pointer movement is blocked (so the pointer stays put) and measured instead. While Forward is held, the pointer moves normally and its vertical movement is measured.
- Drag scrolling is sent on a timer (about 125 Hz while Forward is held): the movement since the last step is sent in full as wheel events that are each smaller than 120 (a fast drag becomes several in one batch), with fractions carried between steps. Nothing is capped or queued, so the page moves exactly as far as your hand does.
- Everything WinGestures injects is tagged, and the hook ignores its own input.
- While a gesture is held, WinGestures sends itself a tagged 1-pixel "heartbeat" move twice a second, which its hook swallows. If the hook stops seeing heartbeats (lock screen, hook removed by Windows), the gesture is cancelled and the hook is reinstalled, so scrolling can never run away.
- The hook is reinstalled after resume from sleep and after unlocking. Key combinations are sent as one atomic press-and-release batch, so no modifier key can stay down.
- The desktop slide (test builds) is a click-through, topmost window per monitor, just below the taskbar, showing live DWM thumbnails of each visible window of the current and the next desktop. They are moved every frame, timed by the clock rather than by frame count, so the speed is the same at any refresh rate. The real switch happens under it, without Windows' animation, when the slide passes halfway.
- Desktop switches go through Explorer's `IVirtualDesktopManagerInternal` (called through its vtable, only for interface IDs whose layout is known, and verified against the registry's record of the current desktop); Task View through `shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}`. Failures fall back to the shortcut keys.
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
