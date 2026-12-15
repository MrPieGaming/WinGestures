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

## Hard constraints (from the original spec, do not break)

- C# WinForms on **.NET Framework 4.8**, one small `WinGestures.exe`, nothing to install, Windows 10 and 11. No extra runtimes or NuGet runtime dependencies (P/Invoke and COM interop are fine). `LangVersion` 7.3.
- **No AutoHotkey.**
- `WH_MOUSE_LL` hook + `SendInput`. The hook callback stays minimal (decide and enqueue); all work happens on the worker thread, or Windows silently drops the hook.
- All injected input is tagged (`InputSender.Tag`, `0x57470000` in `dwExtraInfo`) and ignored by the hook.
- Per-monitor DPI aware (PerMonitorV2 in `app.manifest`), correct on mixed-DPI multi-monitor setups.
- No stuck buttons, modifier keys or runaway scrolling after lock, sleep, disable, exit or a missed release. Reinstall the hook after resume and session unlock.
- **No keyboard logging.** Debug logging of button/gesture events is optional and off by default.
- **Network:** only the self-updater talks to GitHub's releases API (no login, nothing about the user sent). With both update settings off, the app makes no network calls at all.
- Gesture/scroll logic stays in `Core/` (pure, unit-tested) and out of the Win32 code.
- Elevated (admin) windows can't be hooked or controlled from a normal process. Degrade gracefully; it's documented in the README.

## Layout

| Path | What |
| --- | --- |
| `src/WinGestures/Core/` | Pure logic, no Win32: `GestureEngine`, `SwipeRecognizer`, `SlideTracker`/`SlideCurve` (desktop slide motion, measured macOS constants), `ThumbnailScale`, `ScrollModel`, `HookFilter`, `HeartbeatMonitor`, `GestureSettings` (ini format, `CurrentSettingsVersion`, migrations), `ReleaseInfo` (version parsing incl. pre-release), `DirectSwitchPolicy`, `TaskViewLaunch` |
| `src/WinGestures/Native/` | Win32: `MouseHook`, `InputSender`, `NativeMethods`, `SlideNative` (DWM thumbnails, window enumeration), `VirtualDesktopApi` (undocumented Explorer interface + `TaskViewLauncher`) |
| `src/WinGestures/App/` | `TrayApp` (menu, status line, balloons), `SettingsForm` (OK/Cancel/Apply with change tracking), `GestureService` (hook thread → queue → MTA worker thread), `SlideOverlay` (slide windows on their own STA thread, DwmFlush-paced), `Updater`, `SettingsStore`, `Logger`, `StartupManager`, `AppPaths`, `StartupOptions` |
| `tests/WinGestures.Tests/` | xUnit tests for everything in `Core/` (102 tests at 1.1.1) |
| `tests/WinGestures.E2E/` | End-to-end test that drives the real exe with synthetic input. **CI only** (it switches desktops and presses keys) |
| `tools/make-icon.ps1` | Generates `Resources/WinGestures.ico` |
| `docs/research/` | Research reports (on research branches, not on `main` unless merged deliberately) |

Data: `%APPDATA%\WinGestures\settings.ini`, logs in `%APPDATA%\WinGestures\logs\WinGestures.log` (rotates at 1 MB). Single instance via a `Local\` mutex. Command-line options: `--no-update-check`, `--update-now`, `--updated-from`, `--wait-pid`.

## Build and test

```
dotnet build WinGestures.sln -c Release
dotnet test tests/WinGestures.Tests/WinGestures.Tests.csproj -c Release --no-build
```

`TreatWarningsAsErrors` is on: a warning fails the build. Run both before every commit.

**On the owner's PC, never run anything that changes desktop state**: no switching or creating desktops, no injected key chords, no moving or closing their windows, and no killing their running `WinGestures.exe`. Read-only probes are fine. Anything that switches desktops, presses keys or needs a clean machine goes to GitHub Actions (push a `feature/**` branch, add a temporary workflow step, remove it afterwards). GitHub's runner has Windows animations turned off, so CI can't show how an animation looks.

## CI and releases (`.github/workflows/build.yml`, windows-latest)

Runs on pushes to `main`, `feature/**`, tags `v*`, and PRs:

1. Build (tag builds pass `-p:Version=<tag without v>`), then the unit tests.
2. Start the exe and check that it stays running with the mouse hook installed.
3. E2E test with direct desktop switching **on**, then again with it **off** (shortcut-key path).
4. SHA-256 file, upload artifact (`if: always()` so a failed E2E still leaves a Release build to try).
5. On a `v*` tag: `gh release create` with `WinGestures.exe` and `WinGestures.exe.sha256`. A tag containing `-` is published as a **pre-release**.
6. On non-tag builds: a real self-update test. A copy built as 0.0.1 must update itself to the latest release and restart.

**How to release:**

1. Set `<Version>` in `src/WinGestures/WinGestures.csproj`.
2. Update `README.md`.
3. Build and test locally, commit, push the branch.
4. `git tag -a vX.Y.Z -m "WinGestures X.Y.Z"` and push the tag.
5. Wait for the tag run to pass, then check that the release has both assets.
6. Prepend a short "What's new in X.Y.Z" section to the auto-generated notes (`gh release edit --notes-file`).
7. Push `main` and confirm its run passes, including the self-update test against the new release.

Never claim a release is done until the workflow passed and the assets exist.

**Versioning (SemVer):**
- Patch for fixes and tweaks.
- Minor for new features.
- **Experimental features that may be dropped** live on a `feature/<name>` branch, behind a setting, and ship as GitHub pre-releases: `vX.Y.0-beta.N`. Number the beta for the *next* release, not as a patch (for example 1.2.0-beta.1, not 1.1.1-beta), so that whatever ships next is newer than the beta.
- `releases/latest` skips pre-releases, so installed copies never auto-update to a beta. A beta auto-updates to the next stable release.
- When the owner decides: keep it → squash-merge into `main` and release `X.Y.0`; drop it → delete the branch and release without it.

## Git conventions

- **Author email:** the repo is public. Commits must use the GitHub noreply address `20156255+MrPieGaming@users.noreply.github.com`, which is set in this repo's local git config. Never commit with a personal email, and never put personal details in the repo.
- End every commit message with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>` (or the current model's line).
- Commit messages: a short imperative subject, then a body explaining *what changed for the user and why*.
- `main` gets **squash merges** from feature branches (one clean commit per feature/release). Temporary experiment commits stay on the feature branch.
- Line endings: source files use LF. Write README.md as UTF-8 without a BOM.
- Ask the owner before force-pushing, deleting branches or releases, or rewriting history.

## Code conventions

- Settings: add a property to `GestureSettings` with a safe default, write and read it in the ini, and bump `CurrentSettingsVersion` when a migration is needed. Old files must still load, and unknown or removed keys are ignored (there are tests for this). Add it to `SettingsForm` so Apply tracking includes it.
- Undocumented Windows interfaces (`VirtualDesktopApi`): only use interface IIDs with a verified vtable layout, check them at start-up against Windows' own record (registry), confirm each action took effect, guard native calls (`[HandleProcessCorruptedStateExceptions]`), and **always fall back** to the documented path (shortcut keys) with a one-time notification. Status shows in the tray menu.
- The gesture worker is **MTA** (needed for the desktop COM API). Never `ShellExecute` shell namespace extensions (e.g. Task View `shell:::{…}`) on that thread: they need STA and can return success without opening UI. `TaskViewLauncher` runs `ShellExecute` of `TaskViewLaunch.ShellFolder` on a short-lived STA thread.
- Anything that can fail at runtime gets logged (errors always; gesture detail only with debug logging on).
- UI colours: on/off states must differ by **brightness**, not only by hue (colour-blind friendly). The status dot: 3.5 px; on = lime `#39FF14` with a soft glow, off = grey `#969696`, no glow.
- Pure logic goes in `Core/` with unit tests. E2E checks are added for new gesture behaviour where CI can observe it.

## README

The README must stay accurate for an end user. It covers download, first run (the SmartScreen "More info → Run anyway" step for the unsigned exe), Keychron Launcher (thumb buttons left as default Back/Forward), every setting, updates and test builds, direct desktop switching, troubleshooting, and the elevated-window limitation. Update it in the same commit as the behaviour change.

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

## Open threads (as of 1.1.1, 2026-12-14)

- **macOS-style desktop slide:** built on `feature/macos-slide` behind the `SlideDesktops` setting (on by default there), not released yet. Research: `docs/research/macos-space-swipe.md` on branch `claude/slide-research-0c55dc` (section 9.4 has the measured macOS timing). How it works:
  - A per-monitor overlay of live DWM thumbnails follows the pointer 1:1: one desktop = monitor width plus gap (1.2.0-beta.1 used 3× Swipe distance; the owner found that far too fast).
  - After release: a critically damped spring with τ = 0.127 s, started at the hand's speed and capped at the measured flick speed, which reproduces the measured macOS exponential for flicks. 1.2.0-beta.1 always started at full flick speed, which also felt too fast.
  - Commit: past 50%, or a flick of at least 0.5 desktops/s that has moved the Swipe distance.
  - The real switch is made under the overlay, without animation, at 55% of the slide (back at 45%), done by the worker.
  - **DWM thumbnail quirk (measured on the owner's PC):** `rcSource` is in the window's own pixels from its `GetWindowRect` top-left, invisible borders included. `DwmQueryThumbnailSourceSize` is not a scale: it omits invisible borders, and for `Progman` spanning two 2560 px monitors it reports 2560×1440 for a 5120 px window. Scaling by it stretched the wallpaper 2× in 1.2.0-beta.2. Only non-per-monitor-aware windows get scaled (`ThumbnailScale`; that case is not verified on hardware). CI has one monitor and cannot show this.
  - **Windows on every desktop:** `GetWindowDesktopId` fails with `TYPE_E_ELEMENTNOTFOUND` (0x8002802B) for windows Windows assigns to no desktop (measured: Rainmeter skins, the taskbars, helper windows). They slide with both desktops, like the wallpaper. In beta.3 they slid out only, so the owner's widgets vanished until the slide ended. The E2E has a green tool window for this.
  - The overlay is inserted below the lowest *topmost* taskbar only: Explorer drops a taskbar among ordinary windows when a full-screen app is on its monitor, and inserting there would hide the windows above it.

  Known limits:
  - Chromium windows freeze on the hidden side (owner rejected the policy and flag workarounds).
  - No window shadows.
  - Every desktop shows the current wallpaper (Progman thumbnail).
  - The Windows "animations off" setting is not honoured yet.

  CI E2E checks the overlay and a mid-slide screenshot (artifact `e2e-screenshots`). Feel and constants (gap 5.7%, flick 0.5 desktops/s, commit at 50%) still need the owner's tuning. The one-shot path still uses `SwitchDesktopWithAnimation` (slot 22), which blocks the worker for about 0.45 s.
- **Direct-mode Task View stays (owner's decision).** The owner prefers the 1.1.1 direct swipe-up (`TaskViewLauncher`, no keys) and declined replacing it with Win+Tab. A rare case was reported where swipe up did nothing until Task View had been opened once from Parsec (Immersive Keyboard mode). The likely cause, still unconfirmed: Windows' foreground rules refuse to bring Task View to the front, yet `ShellExecute` still reports success, so nothing falls back. To confirm, check the debug log for `opened Task View directly` on a failed swipe. Any fix must keep the direct path, for example by checking that Task View actually opened before falling back to Win+Tab. Two earlier attempts were rejected and deleted at the owner's request: launching explorer.exe (too slow) and Win+Tab only (it dropped the direct path).
- Leftover branches still on GitHub: `feature/desktop-api` (merged into 1.1.0), `feature/slide-research` (CI experiment), `claude/dot-tuning-6bf642` (merged), `claude/slide-research-0c55dc` (report). Delete them only with the owner's OK.
