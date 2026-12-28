# WinGestures: maintainer guide for agents

This file is how this project is maintained. Follow it so every session and agent works the same way.

**Keep this file up to date.** Every agent, including linked sessions, is responsible for it, not just the master session. Update it in the same commit as the change whenever you:
- change or add a practice: build, test, CI, release, git or code conventions;
- learn something the next agent would otherwise have to rediscover: a Windows quirk, a verified API detail, a pitfall;
- get a new preference or decision from the owner;
- change the layout, settings, constraints or open threads described below.

Keep entries short and factual, and remove what is no longer true. Never add personal details (the repo is public).

## What the app is

A Windows tray app that gives a mouse's two thumb buttons Mac-style gestures (made for the Keychron M5, whose Mac setup the owner wants matched):

- **Back (XButton1), hold and swipe:** up = Task View, left/right = switch virtual desktop (natural direction by default: swipe left goes to the desktop on the right), down = nothing. One action per press. The pointer is frozen for the whole press.
- **Forward (XButton2), hold and move:** finger-like drag scrolling. Scroll is proportional to movement and stops the moment the mouse stops: no momentum, no "keeps scrolling from an anchor", vertical only. The pointer moves freely.
- A press and release inside the dead zone (or below the swipe threshold) must still produce the normal Back/Forward click. All other mouse input passes through untouched.

## Hard constraints (from the original spec and later owner decisions, do not break)

- C# WinForms on **.NET Framework 4.8**, one small `WinGestures.exe`, Windows 10 and 11. No extra runtimes or NuGet runtime dependencies (P/Invoke and COM interop are fine). `LangVersion` 7.3.
- **The exe is its own installer** (owner's decision, 1.2.0): Program Files, Start menu, Windows' list of installed apps, uninstaller, one administrator prompt. Running it without installing must keep working. Keep `WinGestures.exe` the only download, or older versions can't update themselves.
- **No AutoHotkey.**
- `WH_MOUSE_LL` hook + `SendInput`. The hook callback stays minimal (decide and enqueue); all work happens on the worker thread, or Windows silently drops the hook.
- All injected input is tagged (`InputSender.Tag`, `0x57470000` in `dwExtraInfo`) and ignored by the hook.
- Per-monitor DPI aware (PerMonitorV2 in `app.manifest`), correct on mixed-DPI multi-monitor setups.
- No stuck buttons, modifier keys or runaway scrolling after lock, sleep, disable, exit or a missed release. Reinstall the hook after resume and session unlock.
- **No keyboard logging.** Debug logging of button/gesture events is optional and off by default.
- **Network:** only the self-updater talks to GitHub's releases API (no login, nothing about the user sent). With both update settings off, the app makes no network calls at all.
- **Automatic updates are the user's choice** (owner's decision): on by default, offered in setup and in Settings. When off, a new version is announced but never downloaded or installed by itself, also in administrator mode.
- Gesture/scroll logic stays in `Core/` (pure, unit-tested) and out of the Win32 code.
- Windows hides input from a normal process while an elevated window is in front. **Work in administrator apps** (off by default, installed copy only) solves that by running WinGestures elevated; see [Installed app and administrator mode](#installed-app-and-administrator-mode). Without it, degrade gracefully. The lock screen and Windows' permission prompts can't be supported.

## Layout

| Path | What |
| --- | --- |
| `src/WinGestures/Core/` | Pure logic, no Win32: `GestureEngine`, `SwipeRecognizer`, `ScrollModel`, `HookFilter`, `HeartbeatMonitor`, `GestureSettings` (ini format, `CurrentSettingsVersion`, migrations), `ReleaseInfo` (version parsing incl. pre-release), `DirectSwitchPolicy`, `TaskViewLaunch` (incl. `TaskViewOpenSequence`, `ForegroundWindow`), `LaunchPolicy` (run, hand off to the task, or offer to install), `AdminTaskDefinition` (the task's XML and permissions) |
| `src/WinGestures/Native/` | Win32: `MouseHook`, `InputSender`, `NativeMethods`, `VirtualDesktopApi` (undocumented Explorer interface + `TaskViewLauncher`), `UserRights` (elevation, acting with normal rights while elevated) |
| `src/WinGestures/App/` | `TrayApp` (menu, status line, balloons), `SettingsForm` (OK/Cancel/Apply with change tracking), `GestureService` (hook thread → queue → MTA worker thread), `TaskViewOpener` (Direct-mode Task View on its own STA thread), `Updater`, `SettingsStore`, `Logger`, `StartupManager`, `AppPaths`, `StartupOptions`, `Installer`, `SetupForm`, `AdminTask` (Task Scheduler), `SingleInstance` |
| `tests/WinGestures.Tests/` | xUnit tests for everything in `Core/`, plus some of `App/` (141 tests at 1.2.0) |
| `tests/WinGestures.E2E/` | End-to-end test that drives the real exe with synthetic input, including a foreground-lock test (types into its own window, then swipes up, at the default and at a 2147483647 ms lock timeout, and restores the timeout). **CI only** (it switches desktops and presses keys) |
| `tests/installed-app.ps1` | Setup, administrator mode, abuse attempts, updates and uninstall, in a real sign-in with normal rights. **CI only** (it creates an administrator account and allows Remote Desktop) |
| `tools/make-icon.ps1` | Generates `Resources/WinGestures.ico` |
| `docs/research/` | Research reports (on research branches, not on `main` unless merged deliberately) |

Data: `%APPDATA%\WinGestures\settings.ini`, logs in `%APPDATA%\WinGestures\logs\WinGestures.log` (rotates at 1 MB). Single instance via a `Local\` mutex; `Local\` events ask the running copy to show Settings or to exit. Command-line options: `--no-update-check`, `--update-now`, `--updated-from`, `--wait-pid`, `--startup`, `--install` (with `--start-with-windows`, `--work-as-admin`, `--quiet`), `--uninstall` (with `--quiet`). Internal: `--from-task`, `--setup-step`, `--for-user`, `--caller-pid`.

## Installed app and administrator mode

- **Setup:** the part that needs rights is the same exe, started through Windows' prompt with `--setup-step`. It must never accept a file name or URL from its caller: any program can start it, and the user would be approving WinGestures. For an update it downloads and checks the release itself.
- **Administrator mode is on exactly when the scheduled task `WinGestures <user SID>` exists.** It is not in `settings.ini`, which any program can edit. The task runs only the Program Files exe. Its permissions let the user read and start it; only administrators can change it.
- The task overrides Task Scheduler's defaults: allowed on battery, no three-day limit, priority 4 (the default 7 is below normal, bad for a mouse hook).
- The task runs as whoever creates it, so it can't be set up when a different account approves the prompt (`SetupResult.DoneWithoutAdminMode`).
- **While elevated, touch user-writable folders only through `UserRights.RunAsNormalUser`** (a planted link could otherwise redirect a write into a protected folder), and open links and folders with `UserRights.OpenAsNormalUser`.
- The installed copy stages updates in its own Program Files folder. Without administrator mode it can't replace itself, so it notifies and asks for permission per update (`Updater.NeedsPermission`).
- Known limits: programs of the same user have other ways around Windows' prompt, so this doesn't stop malware that already runs. With automatic updates on, whoever controls the GitHub account can run code as administrator on PCs that use this mode.

## Build and test

```
dotnet build WinGestures.sln -c Release
dotnet test tests/WinGestures.Tests/WinGestures.Tests.csproj -c Release --no-build
```

`TreatWarningsAsErrors` is on: a warning fails the build. Run both before every commit.

**On the owner's PC, never run anything that changes desktop state**: no switching or creating desktops, no injected key chords, no moving or closing their windows, no installing or uninstalling, and no killing their running `WinGestures.exe`. Read-only probes are fine. Anything that switches desktops, presses keys or needs a clean machine goes to GitHub Actions (push a `feature/**` branch, add a temporary workflow step, remove it afterwards). GitHub's runner has Windows animations turned off, so CI can't show how an animation looks.

## CI and releases (`.github/workflows/build.yml`, windows-latest)

Runs on pushes to `main`, `feature/**`, tags `v*`, and PRs:

1. Build (tag builds pass `-p:Version=<tag without v>`), then the unit tests.
2. Write `settings.ini` with debug logging on (the E2E test reads which Task View step worked from the log), start the exe and check that it stays running with the mouse hook installed.
3. E2E test with direct desktop switching **on**, then again with it **off** (shortcut-key path).
4. SHA-256 file, upload artifact (`if: always()` so a failed E2E still leaves a Release build to try).
5. Installed-app test (`tests/installed-app.ps1`), then upload pictures of the setup and settings windows (artifact `Windows`): check layouts there.
6. On a `v*` tag: `gh release create` with `WinGestures.exe` and `WinGestures.exe.sha256`. A tag containing `-` is published as a **pre-release**.
7. On non-tag builds: a real self-update test. A copy built as 0.0.1 must update itself to the latest release and restart.

The runner signs in as the built-in Administrator, where **everything is elevated**, so the ordinary E2E steps can't show problems with rights. The installed-app test signs an ordinary administrator account in over Remote Desktop to the same machine. Windows approves prompts by itself there, so the prompt is not tested.

**How to release:**

1. Set `<Version>` in `src/WinGestures/WinGestures.csproj`.
2. Update `README.md`.
3. Build and test locally, commit, push the branch.
4. Squash onto the current `main` locally (don't push it yet) and check that its tree is identical to the tested branch.
5. `git tag -a vX.Y.Z -m "WinGestures X.Y.Z"` on that commit, and push only the tag.
6. Wait for the tag run to pass, then check that the release has both assets, and that the downloaded exe matches the checksum and version.
7. Prepend a short "What's new in X.Y.Z" section to the auto-generated notes (`gh release edit --notes-file`).
8. Push `main` and confirm its run passes, including the self-update test against the new release.

Never claim a release is done until the workflow passed and the assets exist.

**Versioning (SemVer):**
- Patch for fixes and tweaks.
- Minor for new features.
- **Experimental features that may be dropped** live on a `feature/<name>` branch, behind a setting, and ship as GitHub pre-releases: `vX.Y.0-beta.N`. Number the beta for the *next* release, not as a patch (for example 1.2.0-beta.1, not 1.1.1-beta), so that whatever ships next is newer than the beta.
- `releases/latest` skips pre-releases, so installed copies never auto-update to a beta. A beta auto-updates to the next stable release.
- When the owner decides: keep it → squash-merge into `main` and release `X.Y.0`; drop it → delete the branch and release without it.

## Git conventions

- **Author email:** the repo is public. Commits must use the GitHub noreply address `20156255+MrPieGaming@users.noreply.github.com`, which is set in this repo's local git config. Never commit with a personal email, and never put personal details in the repo.
- End every commit message with `Co-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>` (or the current model's line).
- Commit messages: a short imperative subject, then a body explaining *what changed for the user and why*.
- `main` gets **squash merges** from feature branches (one clean commit per feature/release). Temporary experiment commits stay on the feature branch.
- Line endings: source files use LF. Write README.md as UTF-8 without a BOM.
- Ask the owner before force-pushing, deleting branches or releases, or rewriting history.

## Code conventions

- Settings: add a property to `GestureSettings` with a safe default, write and read it in the ini, and bump `CurrentSettingsVersion` when a migration is needed. Old files must still load, and unknown or removed keys are ignored (there are tests for this). Add it to `SettingsForm` so Apply tracking includes it.
- Undocumented Windows interfaces (`VirtualDesktopApi`): only use interface IIDs with a verified vtable layout, check them at start-up against Windows' own record (registry), confirm each action took effect, guard native calls (`[HandleProcessCorruptedStateExceptions]`), and **always fall back** to the documented path (shortcut keys) with a one-time notification. Status shows in the tray menu.
- The gesture worker is **MTA** (needed for the desktop COM API). Never `ShellExecute` shell namespace extensions (e.g. Task View `shell:::{…}`) on that thread: they need STA and can return success without opening UI. `TaskViewOpener` runs the whole Task View sequence (launch, verify, retry, Win+Tab) on a short-lived STA thread, so the worker never waits; a real launch error is posted back to the worker queue.
- `ShellExecute` success does not mean the UI appeared (foreground lock). Verify the visible result.
- **Never inject keys to gain foreground rights** (Alt tricks etc.): under Parsec or Remote Desktop they go to the other PC. Use the tagged zero-movement mouse event (`InputSender.ZeroMove`).
- Anything that can fail at runtime gets logged (errors always; gesture detail only with debug logging on).
- UI colours: on/off states must differ by **brightness**, not only by hue (colour-blind friendly). The status dot: 3.5 px; on = lime `#39FF14` with a soft glow, off = grey `#969696`, no glow.
- Pure logic goes in `Core/` with unit tests. E2E checks are added for new gesture behaviour where CI can observe it.

## README

The README must stay accurate for an end user. It covers download, installing and running without installing (the SmartScreen "More info → Run anyway" step for the unsigned exe), Keychron Launcher (thumb buttons left as default Back/Forward), every setting, updates and test builds, direct desktop switching, administrator apps, troubleshooting, and uninstalling. Update it in the same commit as the behaviour change.

## Working with the owner

- **Never fix a bug by removing or replacing behaviour the owner asked for** (for example, swapping a direct path for a shortcut-key workaround). Fix it inside the requested behaviour, or ask the owner first.
- Make reasonable decisions yourself and state them at the end. Ask (with a multiple-choice question) only when the decision is genuinely theirs: product feel, privacy, anything public or irreversible.
- **Be honest about testing.** Nobody but the owner can test with the physical mouse, so never claim the gestures *feel* right or are verified on their hardware. Say exactly what was tested where (unit tests, CI E2E, read-only probe on their PC) and what wasn't.
- Reports: say what's now true first, then what was tested, then what wasn't, then a short checklist for the owner to try, and the release link. Plain language, no internal jargon.
- Feel matters more than spec. The owner compares everything with the same mouse on macOS: finger-like drag scrolling, and smooth macOS-like desktop slides.

## Session roles

The original session is the **master control session**:
- It delegates work to linked sessions and stays the sole manager.
- It reviews their diffs, merges their branches, bumps versions, tags and publishes releases.

Linked sessions:
- Work on their own branch/worktree (branches named `claude/<task>-<id>`; CI only runs on `feature/**`).
- Must **not** change the version, tag, publish releases, or merge into `main` or `feature/*`.
- End with a report: the branch, the commit, what changed, what was tested, and open questions for the owner.
- Update this file on their branch when their work changes anything in it. The master session reviews that edit along with the rest of the diff.

## Open threads (as of 1.2.0, 2026-12-28)

- **Administrator mode:** the owner confirmed that gestures work in two games that run as administrator. Not tested: clicking **Install update** in an installed copy without administrator mode (only the elevated step behind it is).
- **macOS-style live desktop slide:** the research report is `docs/research/macos-space-swipe.md` on branch `claude/slide-research-0c55dc`. Its recommendation: a per-monitor overlay of live DWM thumbnails that follows the mouse 1:1, a real non-animated switch early under the overlay, and a spring on release. Waiting on the owner's answers to its 7 open questions before anything is built. The animated switch call (`SwitchDesktopWithAnimation`, slot 22) blocks the worker for about 0.45 s; fix that in whatever is built next.
- **Direct-mode Task View stays (owner's decision), verified with a no-keys retry since 1.1.2.** The owner tried the test build before release and it worked for them; Parsec wasn't confirmed separately. Cause of "swipe up does nothing": Windows' foreground lock. After the user types in a window, Explorer is refused the front, yet `ShellExecute` still reports success. On the owner's PC some program had set the live `ForegroundLockTimeout` to 2147483647 (registry still 200000), so the lock never expired; Parsec is suspected but unproven. The fix (`App/TaskViewOpener`, logic in `Core/TaskViewOpenSequence`): launch directly; wait up to 300 ms for Explorer to take the front; if not, send a tagged zero-movement `SendInput` mouse event and `AllowSetForegroundWindow(Explorer PID)`, then launch again; Win+Tab last. A refusal is transient: logged at Info, never marks the direct path failed. Still open: which program sets `ForegroundLockTimeout` to "never" (the log now reports it).
- Other branches on GitHub (2026-12-28): `claude/slide-research-0c55dc` (slide research report), `feature/macos-slide` (12 commits of live-slide work, not merged), `cursor/codesign-smartscreen-9d26` (1 commit: optional Azure Authenticode signing in CI, not merged). The `v1.2.0-beta.1` to `beta.3` pre-releases are that slide work; it is not in 1.2.0. Branches of released versions have been deleted. Delete the others only with the owner's OK.

## Verified Windows details

- **Explorer in CI:** restarted with a rights-stripped token on the runner's own desktop, it has no virtual desktops or Task View. Use a real sign-in (see `tests/installed-app.ps1`). An open Remote Desktop window also sends its pointer position into the session, which looks like a real mouse; the test keeps it minimized.
- Objects created by an elevated process are closed to the user's normal programs by default. `SingleInstance` therefore names the user in the permissions of its mutex and events.
- **Task View window (CI, windows-2025 / build 26100):** in front it is Explorer's `XamlExplorerHostIslandWindow` titled "Task View" (not `MultitaskingViewFrame`). It doesn't show up in `EnumWindows` with `IsWindowVisible`. When Explorer is allowed the front, its `ForegroundStaging` window comes first, 0 to 12 ms after `ShellExecute` returns, and Task View itself about 50 to 60 ms after. On the first open in a session, Task View took more than 300 ms, so verification must accept any Explorer window that takes the front, not only the Task View class.
- **The Task View command toggles:** run while Task View is open, it closes it. So never run it again while Task View may still be opening; `TaskViewOpenSequence` doesn't verify or retry when Task View was already in front.
- **Foreground lock reproduces in CI:** type into a window with `SendInput` (`KEYEVENTF_UNICODE`), then swipe up. The plain launch is refused with the default (200000 ms) and with 2147483647 ms. The runner's own live `ForegroundLockTimeout` is already 2147483647.
- **The zero-movement event is what grants the right:** without it, `AllowSetForegroundWindow` fails with error 5 and the plain retry is refused (CI control runs). With it, the retry opened Task View with no keys every time. A low-level mouse hook in another process did not see the zero-movement event in CI.
- `AllowSetForegroundWindow` failing beforehand does not predict a refusal: Explorer was often allowed the front while WinGestures was not. Don't use it as a probe.
- Setting `ForegroundLockTimeout` at runtime (`SPI_SETFOREGROUNDLOCKTIMEOUT`, `fWinIni` 0) works from the foreground process. Only the E2E harness does this; the app only reads it.
