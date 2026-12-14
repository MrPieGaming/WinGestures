# A macOS-style live desktop slide for WinGestures: research report

Date: 14 December 2026. Branch: `claude/slide-research-0c55dc` (the experiment also ran from `feature/slide-research`).

The question: can WinGestures make "hold Back and move the mouse" slide between virtual desktops the way a
trackpad swipe moves between full-screen Spaces on macOS? The slide should follow the hand, keep apps
running with no frozen snapshot, and add no noticeable performance cost.

How each claim is marked:

- **[verified]**: measured in this research, in the GitHub Actions experiment (Windows Server 2025, build 26100.33828,
  1024×768, 64 Hz, software-rendered DWM, animations off) or by reading the cited source code.
- **[source]**: stated by the cited document or project, not checked here.
- **[inferred]**: my reasoning from the evidence. Not measured.

## Summary

- **macOS** does not use a snapshot. Each app draws into its own window surface and WindowServer, the compositor,
  places those surfaces on screen. During a Space swipe the Dock turns the finger's progress into a position and
  WindowServer draws both Spaces' windows at that offset. The apps never notice. [source/inferred]
- **Windows can do the same thing.** A DWM thumbnail of a window on *another* virtual desktop is **live**. The
  window is cloaked, but DWM keeps compositing whatever the app draws. [verified] Windows' own four-finger touchpad
  swipe already works this way inside Explorer, using DirectComposition thumbnails of each window [source]. Nothing
  outside Explorer can drive that code without injecting into Explorer, so WinGestures has to build its own.
- **The catch is the apps.** Chromium-based apps (Edge, Chrome, Discord, VS Code, Spotify and other Electron apps)
  **stop drawing while their window is on another desktop.** Their thumbnail shows the last frame from when you left
  that desktop. [verified with Edge 158] Edge started drawing again about 65–80 ms after the real switch [verified, coarse].
- **Recommended design:** while Back is held, show a topmost, click-through overlay per monitor. It holds live DWM
  thumbnails of the current desktop's windows and the neighbouring desktop's windows, plus that desktop's wallpaper,
  and it follows the mouse 1:1. Make the real, non-animated `SwitchDesktop` call under the overlay **early**, as soon
  as the gesture has a direction. The incoming windows are then genuinely visible to their apps and play live, as on
  macOS. If the user cancels, switch back. On release, a spring settles the slide, then the overlay is removed.
  Idle cost is zero.
- **Cost:** about 1,500 lines of production code and 500 lines of tests for the full version, or about 900 for a
  minimal version. Runtime cost is small: a few milliseconds of CPU to set up, under 0.1 ms of CPU per frame on the
  DirectComposition path, and about 0.1–0.3 ms per window per frame on the public-API path. GPU cost is drawing
  about two extra screens per frame, only during the gesture.
- **After the user's answers (section 8):**
  - Wallpaper Engine's wallpaper is live in a thumbnail of `Progman` on the user's PC, so nothing needs caching.
  - Chromium apps are the only content that cannot be live on both desktops at once. The only ways to change that are
    a browser policy or per-app flags, and the user rejected both (8.4). Default plan: make the real switch at the
    halfway point, so frozen Chromium content is only ever on the smaller part of the screen.
  - The first version should use the public thumbnail API. The undocumented route is a spike for later, only if the
    public route stutters.

---

## 1. How macOS does it

### 1.1 The gesture and who runs it

- "Swipe between full-screen apps" is a three- or four-finger horizontal swipe on a trackpad, or a two-finger swipe
  on a Magic Mouse. Non-Apple mice have no native gesture: their buttons can only send Control-Arrow, which plays a
  fixed animation that does not follow the hand. [source: [Apple, Multi-Touch gestures](https://support.apple.com/en-us/102482);
  [Apple Community](https://discussions.apple.com/thread/256195960): swipes follow finger speed, Control-Arrow runs at
  a fixed rate]
- The trackpad driver turns the swipe into private "dock swipe" events: a `kCGSEventDockControl` (type 30) event
  paired with a `kCGSEventGesture` (type 29) companion. These carry the **phase** (began/changed/ended), the
  **cumulative progress** and the **velocity**. **The Dock**, not WindowServer, owns the state machine. It decides
  where the Spaces sit and whether the switch completes. [source: [jorvik notes](https://jorvik-software.pages.dev/notes/2026/04/10/when-the-stars-align)
  gives CGEvent fields 132 = phase, 124 = progress, 129 = velocity; [iss](https://github.com/joshuarli/iss) taps
  these events and replays them]
- Proof that velocity drives the release decision: tools such as *iss* and *InstantSpaceSwitcher* post a begin and an
  end event with a very high velocity (about ±400). The Dock then completes the switch with no visible animation.
  [source: iss README, jorvik notes]
- At the first or last Space the Dock itself refuses to move further. Users see this as a rubber-band bounce.
  [source: iss README says "the Dock itself handles attempts to move past the first or last space"; the bounce is
  common knowledge and was not measured here]

### 1.2 Why apps keep running mid-swipe (confirmed, with one correction)

- On macOS every app draws its windows into its own backing store, a GPU surface (IOSurface). **WindowServer**
  (the Quartz Compositor) is the only process that composes those surfaces into the screen image, and it also routes
  input. [source: [Wikipedia, Quartz Compositor](https://en.wikipedia.org/wiki/Quartz_Compositor);
  [Eclectic Light, "WindowServer: display compositor and input event router"](https://eclecticlight.co/2020/06/08/windowserver-display-compositor-and-input-event-router/)]
- So a Space swipe is a **compositor transform**. The Dock tells WindowServer (through private SkyLight calls) to
  show the windows of both Spaces and offset them by the swipe progress. The apps keep drawing into their surfaces
  as usual, and every composed frame shows their newest content. That is why video keeps playing: nothing is
  snapshotted. [inferred from the architecture. Apple documents no swipe internals. The SkyLight calls involved
  (`SLSShowSpaces`, `SLSHideSpaces`, `SLSManagedDisplaySetCurrentSpace`) appear in reverse-engineering notes:
  [jorvik redux](https://jorvik-software.pages.dev/notes/2026/04/11/when-the-stars-align-redux),
  [SkyLightInternals gist](https://gist.github.com/hym3242/28c83569bf23b351eb015fc22d0333d0)]
- **Correction / nuance:** apps can find out when their window is not visible (`NSWindow.occlusionState`) and throttle
  rendering then. Chromium on macOS does this. [source: [Chromium Mac occlusion design](https://www.chromium.org/developers/design-documents/mac-occlusion)]
  A window on an inactive Space is not visible, so a browser there may be paused. When the swipe reveals that Space,
  WindowServer reports it visible and the app resumes within a frame or two. So "fully live" holds for the outgoing
  Space. The incoming Space is live within a frame or two of the gesture starting. [inferred; the user can check
  this on their Mac, see the open questions]

### 1.3 Feel: tracking, release, spring, edges, look

- **1:1 tracking:** the Spaces follow the fingers, and pausing the fingers pauses the slide mid-transition.
  [source: Apple Community thread above]
- **Release:** completion depends on how far you dragged and how fast you were moving at release. A fast flick
  completes even from a short drag, and a slow release under about half way snaps back. Apple publishes no
  thresholds or spring constants, and none were found in reverse-engineering sources. [source/inferred]
- **A tuned approximation exists.** *Interspace* ([github.com/cnrad/interspace](https://github.com/cnrad/interspace)),
  a macOS app that replaces the Dock's swipe with its own overlay, uses these values [source, read from its
  `Config.swift`, `TransitionMath.swift` and `TransitionController.swift`]:
  - progress = finger travel × 0.9 per trackpad width (× sensitivity), with the natural direction taken from the system setting;
  - commit if |progress| > 0.25, **or** if release velocity > 1.5 Spaces/s and progress > 0.03; velocity is clamped to ±8;
  - snap with a **critically damped spring** (damping ratio 1.0, response 0.19 s; ω = 2π/response,
    k = ω², c = 2ω), integrated in fixed 2 ms steps so it behaves the same at any refresh rate;
  - rubber band past the first or last Space: `(1 − 1/(d·0.55/0.12 + 1)) · 0.12`, at most 12% of a screen;
  - visual: a 28 pt gap between screens, slight scale-down (to 94%), dimming of the off-centre screen and a shadow.
    These are Interspace's own design choices, not necessarily Apple's.
- **Duration:** it depends on the release velocity, typically a few hundred milliseconds. Users report that the
  animation is slower on 120 Hz displays than on 60 Hz ones [source: Interspace README; Apple Community threads,
  unverified]. Control-Arrow plays a fixed animation.
- **Reduce Motion** (System Settings › Accessibility › Motion) replaces the slide with a **crossfade** of about the
  same length. [source: [OSXDaily](https://osxdaily.com/2018/12/17/how-reduce-motion-mac-disable-animations/),
  Apple Community thread above]
- **Gap and shadow:** recent macOS shows a thin dark gap and a soft shadow between the sliding Spaces. [inferred from
  observation, not measured. The user can confirm by recording a slow swipe on their Mac.]

### 1.4 Focus and input

- The Dock consumes the gesture, so apps receive no scroll or move events while it is in progress. [source: dock-swipe
  events go to the Dock; iss/Interspace suppress them before the Dock sees them]
- When the switch completes, keyboard focus and the menu bar move to the app that was last active on the target
  Space. A cancelled swipe leaves focus where it was. [inferred, standard macOS behaviour]

---

## 2. What Windows allows

### 2.1 Measured on Windows build 26100 (GitHub Actions)

The experiment is in `tests/ExperimentSlide/` and its workflow copy is in `docs/research/macos-space-swipe/`. It
created a second desktop and opened a plain GDI test app (repaints every 33 ms) and two Edge windows there. It went
back to desktop 1 and showed a topmost tool window with DWM thumbnails of those windows. Logs:
`docs/research/macos-space-swipe/ci-run-49363513487-log.txt` and `ci-run-49364570851-dcomp-log.txt`.

| # | Finding | Evidence |
|---|---|---|
| W1 | Windows on another desktop are DWM-cloaked (`DWMWA_CLOAKED = 2`, shell cloak) and `IsWindowOnCurrentVirtualDesktop` is false. | [verified] |
| W2 | **`DwmRegisterThumbnail` of such a cloaked window works and is live.** The GDI app's thumbnail changed 83% of its pixels each second while cloaked, the same as a window on the current desktop (85%). | [verified] `thumbs-t0.png` vs `thumbs-t2.png`: B went from 277 to 322 |
| W3 | **Edge stops drawing while on another desktop.** Its thumbnail changed 0.000 over 2 s. The same page in Edge started with `--disable-features=CalculateNativeWinOcclusion` stayed live (58%). So DWM is not freezing it: Chromium's occlusion tracker throttles windows on other desktops. | [verified]; matches [Chromium docs](https://chromium.googlesource.com/chromium/src/+/main/docs/windows_native_window_occlusion_tracking.md): "Windows on other virtual desktops are considered occluded… rendering stops" |
| W4 | After a real switch, Edge's thumbnail changed again within 65–78 ms. Sampling was only every ~60 ms, so this is an upper bound. | [verified, coarse] |
| W5 | A **topmost `WS_EX_TOOLWINDOW` window is not cloaked by a desktop switch**: it stays on screen through `SwitchDesktop`. A normal window was cloaked. So an overlay survives the commit. | [verified] |
| W6 | An opaque topmost tool window covering Edge did **not** make Edge stop drawing. Chromium does not count tool windows as occluders. | [verified] (EDGE1 stayed live under the overlay after the switch) |
| W7 | The non-animated internal `SwitchDesktop` (vtable slot 9) returned in 11.5–12.6 ms, and the desktop was confirmed current after 16–22 ms. `SwitchDesktopWithAnimation` (slot 22) **blocks the caller for 426–484 ms** even with animations off. | [verified, CI with few windows] |
| W8 | `DwmRegisterThumbnail` takes 0.03–0.7 ms and `DwmUpdateThumbnailProperties` takes 0.06–1.0 ms per call. Moving 4 thumbnails every frame cost 1.0 ms/frame of API calls. Moving 32 cost 3.0–3.2 ms/frame (≈0.1 ms per call) and the median frame interval rose from 16 to 25–26 ms. | [verified on a VM with software rendering; real hardware will be faster but the per-call cost is a cross-process round trip] |
| W9 | The undocumented **`DwmpCreateSharedThumbnailVisual`** (dwmapi ordinal 147) works on 26100. It returns a DirectComposition visual holding a live thumbnail, **also of a cloaked window**. Moving the whole tree costs **33–50 µs of CPU per frame** (one `SetOffsetX` and one `Commit`), with no frame-interval penalty. **But only the first call per device/destination succeeded.** Further calls returned `E_INVALIDARG`, and one source window always did. The cause is unknown: probably a wrong guess at the signature on this build. | [verified] `dcomp-thumbnail.png`; signature from [ADeltaX](https://blog.adeltax.com/dwm-thumbnails-but-with-idcompositionvisual/) |
| W10 | `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` hides the overlay from screen capture (98% of the captured area changed to what is underneath). | [verified] |
| W11 | `PrintWindow(PW_RENDERFULLCONTENT)` of a cloaked window works in 29–44 ms. It gives a snapshot, and for Edge only its last (stale) frame. Useful only as a fallback. | [verified] |

![thumbnails at t0](macos-space-swipe/thumbs-t0.png) ![thumbnails 2 s later](macos-space-swipe/thumbs-t2.png)

*Top left: a window on the current desktop. Top right: a window on the other desktop (cloaked), still live. Bottom
left: Edge on the other desktop, frozen at 382. Bottom right: Edge with occlusion tracking off, live.*

### 2.2 From sources (not measured here)

- **Windows already has an interactive slide.** Precision-touchpad four-finger swipes run in Explorer
  (`twinui.pcshell.dll`): `VirtualDesktopGestureHandler::InitializeContext`, `VirtualDesktopGestureWindow` (creates a
  `VirtualDesktopGestureSwitcher` window), `MakeBackgroundThumbnail`/`MakeBackgroundThumbnailFromThumbnailCache`
  (wallpaper images from the shell thumbnail cache, plus a walk over all top-level windows), and
  `VirtualDesktopGestureWindow::Commit(IVirtualDesktopGestureHandlerPrivate*, …, float, bool)` for the release. The
  settle animation is built with UI Animation storyboards on `CDCompAbstractThumbnail` (`twinui.dll`).
  [source: Windhawk mods [smooth-virtual-desktop-switching](https://github.com/ramensoftware/windhawk-mods/blob/main/mods/smooth-virtual-desktop-switching.wh.cpp)
  and [faster-virtual-desktop-switching](https://github.com/ramensoftware/windhawk-mods/blob/main/mods/faster-virtual-desktop-switching.wh.cpp),
  [PR #7915](https://github.com/ramensoftware/windhawk-mods/pull/7915)]. In other words, Microsoft builds it from
  DirectComposition thumbnails of each window plus a wallpaper image [inferred from the symbol names], the same
  design recommended below. **WinGestures cannot drive it.** It is reachable only through code injected into
  Explorer (the Windhawk approach) or a virtual precision-touchpad HID driver. `InjectSyntheticPointerInput` supports
  only touch and pen. [source: [Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-injectsyntheticpointerinput)]
  Both are out of scope for a single exe with no installer.
- **Desktop Duplication API** captures only the composed screen, so it cannot see other desktops. [inferred from its
  design]
- **Windows.Graphics.Capture** of a window on another desktop: OBS users report black or frozen captures in that case
  [source: [OBS forum](https://obsproject.com/forum/threads/window-capture-on-windows-10-virtual-desktop.132275/)].
  Even where it works, it copies every frame into the capturing process's GPU memory. DWM thumbnails need no copy and
  no work in the app, so they are strictly better here. Not tested.
- **Task View** shows other desktops' windows. Explorer has private access to the same thumbnails. [inferred]
- **Prior art:** the *wyndow* project's animation spike chose public `DwmRegisterThumbnail` updated every frame over
  the DComp variant. It noted that thumbnails lack the window drop shadow and that a UWP app (Settings) "keeps its
  old layout while cloaked". [source: [wyndow PR #37](https://github.com/fmgoliveira/wyndow/pull/37)] No existing
  Windows tool was found that does a live, finger-tracking slide for a mouse.

### 2.3 Consequences for "live" on Windows

| Window on the incoming desktop | Live during the slide if the switch is made at the end | …if the switch is made at the start |
|---|---|---|
| Classic Win32 / D3D apps, games, Parsec, video players | live (W2) | live |
| Chromium/Electron (Edge, Chrome, Discord, VS Code, Spotify…) | **frozen at the frame from when you left that desktop**, then jumps (W3) | live within ~1–5 frames (W4) |
| UWP/WinUI apps that react to visibility | may be stale [source: wyndow] | live |
| Exclusive-fullscreen games, DRM video, windows that exclude themselves from capture | black or empty in thumbnails [inferred] | same |

The outgoing desktop is the mirror image. Made at the end, it stays live. Made at the start, its Chromium windows
freeze at the frame from the moment the gesture began, which is fresh and is sliding away.

---

## 3. Recommended design for WinGestures

### 3.1 Gesture mapping (hold Back + move)

- The press works as today: Back is swallowed, the pointer is frozen, and movement comes from the hook's blocked
  `WM_MOUSEMOVE` deltas.
- **Direction lock:** after about 8–12 px of travel, decide horizontal or vertical. Vertical keeps today's
  one-shot Task View. Horizontal starts the slide.
- **Progress:** `p = −Σdx / travel`, in natural direction (move left → the desktop on the right comes in). `travel`
  is a setting, by default about 35–40% of the monitor width in mouse counts, so a comfortable wrist movement covers
  one desktop. Mouse deltas arrive at up to 1000 Hz. Keep only the latest value per frame. Past the first or last
  desktop, apply Interspace's rubber band (at most 12%).
- **Release of Back = finger lift.** Velocity is a least-squares slope over the last 60–80 ms of samples. Commit if
  |p| > 0.35 (a mouse lacks a trackpad's precision, so a little more than Interspace's 0.25), or if velocity exceeds
  about 1.5 desktops/s in the same direction with |p| > 0.03. Otherwise cancel.
- **Settle:** a critically damped spring (response 0.20–0.25 s), integrated in fixed 2 ms steps and seeded with the
  release velocity. It should end in about 150–300 ms.
- One slide moves one desktop. Today's "flick fires once at the threshold" stays as a setting and as the fallback.

### 3.2 What is live and what is a snapshot

- **Live:** every visible window of the current desktop and of the target desktop, through DWM thumbnails, plus
  the taskbar and windows pinned to all desktops. Those are kept fixed, not sliding.
- **Snapshot:** only the **wallpaper** of the target desktop, decoded once and cached, scaled to the monitor. If all
  desktops share one wallpaper (common), use a live thumbnail of the desktop window (`Progman`/`WorkerW`) for both
  sides, and nothing is cached at all.
- **Made live by switching early (recommended):** as soon as the direction locks, call the non-animated
  `SwitchDesktop` to the target **under the overlay** (~12–22 ms, W7). The incoming apps are uncloaked, so Chromium
  and UWP apps resume drawing (W4), and the overlay keeps showing them through thumbnails. If the gesture is
  cancelled, switch back under the overlay. Trade-offs:
  - focus moves at the start of the gesture rather than the end;
  - a cancel costs a second switch;
  - the outgoing desktop's Chromium windows freeze for the remaining ~0.3 s;
  - a "late commit" setting can keep today's semantics.

### 3.3 Frame pipeline

1. **Gesture start (direction locked), t = 0:**
   1. Enumerate windows (`EnumWindows`, top-down z-order). Keep visible, non-minimised windows: uncloaked ones for
      the current desktop, and for the target desktop those whose `IVirtualDesktopManager.GetWindowDesktopId` equals
      its id.
   2. Clip each window to each monitor.
   3. Show one pre-created overlay window per monitor: topmost, `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE |
      WS_EX_TRANSPARENT | WS_EX_NOREDIRECTIONBITMAP`, optionally `WDA_EXCLUDEFROMCAPTURE`.
   4. Build two layers per monitor: wallpaper, window thumbnails in z-order, and fixed taskbar/pinned thumbnails on top.
2. **First frame:** setup is a few ms of CPU (W8/W9), so the overlay is on screen at the next composition,
   about 1–2 frames (7–14 ms at 144 Hz) after the direction lock. While the overlay is at offset 0 it shows exactly
   what the screen showed, so its appearance is invisible.
3. **Early commit:** `SwitchDesktop(target)` runs on the desktop-API thread. The overlay is a tool window, so it
   stays up (W5).
4. **Per frame (render thread, paced by `DwmFlush`, only while the gesture runs):** read the latest progress and
   set the two layer offsets plus a gap/shadow strip, then commit.
   - **Path A (preferred): DirectComposition.** One `SetOffsetX` per layer and one `Commit`: ~0.03–0.05 ms of CPU
     per frame, atomic, and independent of the number of windows (W9). Needs one shared-thumbnail visual per window,
     which **does not work yet** past the first (W9). It needs a reverse-engineering spike on the
     `DwmpCreateSharedThumbnailVisual` signature for build 26100/26300.
   - **Path B (works today): public `DwmRegisterThumbnail`** on the overlay window, with `DwmUpdateThumbnailProperties`
     per window per frame: ~0.1–0.3 ms each on the CI VM (W8). Updates are not atomic across thumbnails, so windows
     may be a frame apart while moving [inferred]. A cheaper public variant to try is two host windows per monitor
     (one per layer) moved with one `DeferWindowPos` per frame and clipped to the monitor with `SetWindowRgn`
     [inferred, not measured].
5. **Release:** the spring runs in the same loop. Path A could instead hand DirectComposition a cubic animation so
   DWM runs it without the app [inferred].
6. **End:**
   - If the switch was not already made (late-commit mode), switch now (~15–20 ms).
   - Wait until `GetCurrentDesktop` equals the target and two `DwmFlush` calls have passed.
   - Hide the overlay, or fade it over ~80 ms to hide small mismatches. Because the thumbnails are live and already in
     place, the hand-off is almost pixel-identical.
   - Release the thumbnails. Keep the D3D/DComp device and the overlay windows hidden for reuse, with no timers.
7. **Watchdog:** the overlay is removed 2 s after a release, whatever happens. Explorer restarting mid-gesture means
   cancel and remove.

### 3.4 Fallbacks

- Desktop API unavailable, overlay/DComp creation fails, a secure desktop or lock screen, or only one desktop: use
  today's one-shot switch (slot 22, or the keys). With one desktop, rubber band only.
- Windows animations off (`SPI_GETCLIENTAREAANIMATION` = 0, Windows' counterpart of Reduce Motion): crossfade the
  two layers in place of sliding, or switch instantly, as on macOS.
- Foreground window is exclusive fullscreen (rare on Windows 11): skip the slide.

### 3.5 Multi-monitor, DPI, HDR, refresh rate

- Windows virtual desktops switch **all monitors at once**, so all monitors slide together, each with its own
  overlay. This differs from macOS's per-display Spaces, but it is what Windows' own animation does. Windows that
  span monitors are clipped per monitor with `rcSource`.
- WinGestures is already per-monitor DPI aware v2. All rectangles are physical pixels, so mixed DPI needs no scaling
  logic. [inferred]
- HDR: DWM composes the thumbnails itself, so HDR content stays HDR. The cached wallpaper is SDR and is shown at the
  SDR white level, like the real wallpaper. [inferred]
- 120–144 Hz: the per-frame work is tiny (W9). DWM, not the app, sets the pace.

---

## 4. Implementation estimate (C#, .NET Framework 4.8, P/Invoke and vtable COM only)

| Component | Lines (approx.) |
|---|---|
| `SlideTracker` (Core, pure): direction lock, progress, rubber band, velocity fit, commit rule, fixed-step spring | 250 |
| Window collector: z-order enumeration, cloak and desktop-id checks, monitor clipping, taskbar and pinned windows, exclusions | 250 |
| Wallpaper cache per desktop and monitor: registry path, fit modes (fill/fit/stretch/centre/tile/span), shared-wallpaper shortcut | 200 |
| Overlay windows and lifecycle: per monitor, show/hide, watchdog, `DwmFlush` render loop thread | 300 |
| Renderer B (public thumbnails) | 200 |
| Renderer A (D3D11 + DComp device, visuals, wallpaper surface through `IDCompositionSurface`/GDI, gap/shadow bitmap, ordinal 147) | 400 |
| `VirtualDesktopApi` additions: switch to a given desktop without animation, list desktops and ids, wallpaper path | 80 |
| `GestureService`/engine integration and settings (enable slide, travel distance, early/late commit) | 150 |
| Unit tests for the tracker, spring and collector filtering | 300 |
| E2E on CI: slide completes or cancels, overlay gone, desktop correct, nothing left behind | 200 |

- **Full version:** about 1,800 lines, of which about 1,300 are production code. A rough guess at effort: a few
  focused sessions, plus a reverse-engineering spike for renderer A.
- **Minimal version** (renderer B only, early commit, same-wallpaper case via the `Progman` thumbnail, otherwise a
  plain dark background): about 900 lines including tests.

Neither the 500–800-line estimate for a snapshot overlay nor this one includes tuning time on the user's hardware.

## 5. Expected performance cost

- **Idle:** zero CPU and no timers or threads. Memory: a few MB for the kept D3D/DComp device and hidden overlay
  windows, or none if they are created per gesture (+20–50 ms to the first frame). Cached wallpapers cost
  width×height×4 per desktop per monitor (about 15 MB at 2560×1440). Cache only the neighbours of the current
  desktop, or nothing when all desktops share one wallpaper.
- **Per gesture, CPU:** enumeration plus thumbnail setup of about 2–10 ms. Per frame, under 0.1 ms on path A, or
  about 0.1–0.3 ms per window on path B (a VM figure). One or two switches cost about 15–25 ms each, off the UI
  thread.
- **Per gesture, GPU:** DWM draws up to two extra screens of thumbnails per frame (roughly 2 × 1440p reads at
  144 Hz), negligible on a discrete GPU. While the overlay is up, a full-screen flip-model app (e.g. Parsec) leaves
  independent flip and is composed. That can cost one frame of latency at the start and end. [inferred]
- **Latency to the first frame:** about 1–2 compositions after the direction lock (W8/W9).

What will look different from macOS:

- incoming Chromium/UWP content may need 1–5 frames to resume (early commit), or stays stale for the whole slide
  (late commit);
- the outgoing desktop's Chromium windows freeze for the rest of the gesture (early commit);
- window drop shadows are missing from thumbnails [source: wyndow];
- DRM video and protected windows show black;
- the mouse lacks a trackpad's precision, so travel and thresholds need tuning;
- all monitors move together.

## 6. Open risks

1. **Undocumented interfaces:** `IVirtualDesktopManagerInternal` is already in use. Ordinal 147 is new, has a
   partly unknown signature (W9), and may change with Windows updates. Renderer B is the safety net.
2. **Switch speed on real machines:** W7 was measured on a VM with three windows. Forum reports of slow Windows 11
   switching (wallpaper loading, many windows) concern the animated path, but the non-animated call has not been
   timed on the user's PC (this research does not switch desktops there).
3. **Early commit side effects:** focus moves early, keystrokes during the gesture go to the new desktop, and the
   taskbar redraws under the overlay. A cancel means two switches, so rapid back-and-forth may expose Explorer races.
4. **The overlay may fail to disappear** if the app hangs or crashes mid-gesture. Mitigations: the watchdog, a
   `WM_DESTROY` on exit, and the overlay being click-through. An abnormal exit kills the windows anyway.
5. **Elevated windows:** DWM thumbnails of elevated windows from a non-elevated process are expected to work
   [inferred, not tested; the CI runner is admin]. The hook still cannot see input when an elevated window is
   foreground, as today.
6. **Thumbnail fidelity:** missing shadows, possibly different rounded corners, protected content shown black.
7. **CI cannot show animations or measure real-GPU cost.** Validating the feel needs the user's machine. A safe check
   is a "preview" build that slides thumbnails of the current and next desktop **without switching**: it changes no
   desktop state and could run on the user's PC.

## 7. Questions only the user can answer

(Answered on 14 December 2026: see section 8.)

1. Do all your desktops use the same wallpaper? If so, the incoming desktop can be fully live with nothing cached.
2. Early or late commit? Early makes the incoming Chromium apps (browsers, Discord) play live but moves focus at the
   start of the gesture. Late keeps focus until release but shows those apps frozen until the end.
3. On your Mac: put a playing video in Chrome on Space 2, go to Space 1 and start swiping very slowly. Is the video
   moving from the first moment, or does it start after a beat? (This tells whether macOS itself briefly shows stale
   content.)
4. Should the taskbar stay fixed (as macOS keeps the Dock) or slide with the desktop?
5. How many monitors, at what refresh rates, and is HDR on?
6. Mouse travel for one full desktop: closer to a short flick (~5 cm) or a full sweep (~10 cm)?
7. Is it worth a separate spike (reverse-engineering the DComp shared-thumbnail signature) to get the cheaper
   path A, or should the first version use path B only?

## 8. Follow-up: the user's answers and what they change

The user answered the questions in section 7 on 14 December 2026. Their answers, and research done because of them:

| # | Answer | Effect on the design |
|---|---|---|
| 1 | Uses Wallpaper Engine. | See 8.1: its wallpaper is live in a thumbnail on this PC, and no wallpaper cache is needed. |
| 2 | Wants everything playing until it is fully off screen. | See 8.2: true for everything except Chromium apps, which need one opt-in setting. |
| 3 | On the Mac, a Chrome video on the incoming Space plays from the very first moment of a slow swipe. | macOS shows the incoming Space live from the start [user-observed]. This is the bar to meet. |
| 4 | The taskbar does not need to slide. | Keep it fixed, as in 3.2. |
| 5 | Any monitor setup, refresh rate or HDR should work. | Per-monitor overlays as in 3.5. Drive the animation from time, not frame count, so 60, 144 and mixed refresh rates all work. With mixed rates, pace with `DCompositionWaitForCompositorClock` (Windows 11) rather than `DwmFlush` [inferred]. |
| 6 | Mouse travel similar to today's. | Reuse the existing **Swipe distance** setting (default 60 logical px) as the commit point. Make one full desktop of travel about 3× that (≈180 px), so that releasing past the current trigger distance commits. |
| 7 | Asked what the spike means. | See 8.3. |

### 8.1 Wallpaper Engine (measured on the user's PC, read-only)

What was checked: running processes, Wallpaper Engine's `config.json` (read, not changed), and the desktop window tree. Then a
probe window about 640×180 px was shown for about 3 s in the corner of the screen. It was topmost, click-through and never
focused, and it showed DWM thumbnails of `Progman`. No desktop was switched, and no window was moved or closed. The probe
is [`macos-space-swipe/probe-wallpaper-thumbnail.ps1`](macos-space-swipe/probe-wallpaper-thumbnail.ps1).

- **Where it draws [verified].** Wallpaper Engine (`wallpaper32.exe`) draws into child windows of a `WorkerW`, which is
  itself a **child of `Progman`** (the Windows 11 24H2+ desktop layout). On this PC there are two such windows:
  - `WPEVideoWallpaper`, a video, on the left monitor;
  - `WPEDesktopDX11Window`, a scene, on the right monitor.
  
  `Progman` is a top-level window covering the whole desktop, 5120×1440 here. Its style includes
  `WS_EX_NOREDIRECTIONBITMAP`.
- **Its frames show up in a thumbnail [verified].** A DWM thumbnail of `Progman` shows Wallpaper Engine's frames live.
  - At 1:1 scale, 93% of the video's pixels and 25% of the scene's pixels changed within 0.7 s. The scene is slow city
    lights.
  - Scaled down 8×, the figures were 30% and 11%.
  - Wallpaper Engine was using about 18% of the GPU's 3D engine and 13% of its video decoder at the time.
  - A first run with a coarse threshold reported 0% change. That was the measure, not the thumbnail: the rerun showed
    the scaled thumbnail is live too.
- **Same wallpaper on every desktop [verified].** Wallpaper Engine's experimental per-virtual-desktop wallpapers are off
  (`vdesktopenabled = false`), so every desktop shows the same live wallpaper. The thumbnail also includes the desktop
  icons (`SHELLDLL_DefView` is a child of `Progman`). That is correct, because Windows shows the same icons on every
  desktop.
- **The overlay does not trip its fullscreen pause [verified with a near-invisible overlay].** Wallpaper Engine is set to
  pause when another application is fullscreen (`playbackfullscreen = pause`). A full-screen, topmost, click-through,
  never-activated tool window did not pause it: the thumbnail stayed live (99% and 26% changed). That overlay had alpha
  1/255. The real overlay will be opaque. A forum reply attributed to the developer says the fullscreen check needs the
  fullscreen window to have focus, which the overlay never takes. So the real overlay should not pause it either
  [source + inferred; recheck with the preview build].
- **Design consequence.** Use one live `Progman` thumbnail per monitor as the wallpaper layer, cropped with `rcSource`.
  Nothing is cached, and Wallpaper Engine keeps animating through the whole slide.
  - For the macOS look, slide two copies of it with the gap between them. It is the same picture, so the incoming copy
    is correct. The cost is one extra thumbnail per monitor.
  - Keeping the wallpaper still and sliding only the windows is a cheaper option.
  - The wallpaper cache in section 4 (about 200 lines) is still needed for people whose desktops have different static
    wallpapers. If Wallpaper Engine's per-desktop mode is ever turned on, the incoming wallpaper only exists after the
    switch. In that case show the current wallpaper on both sides and accept a change at the hand-off [inferred].

### 8.2 Keeping everything playing on both desktops

Most content is already live on both sides for the whole slide, whenever the real switch happens:

- classic Win32 and Direct3D apps, games, video players, Parsec and Wallpaper Engine (W2, 8.1) [verified].

The exception is Chromium-based apps. The rules below are [verified] by reading the Chromium source
(`ui/aura/native_window_occlusion_tracker_win.cc` and `ui/gfx/win/hwnd_util.cc`). Running behaviour is W3 and W4.

- Chromium marks its window hidden, and stops drawing, when the window is **cloaked** and `IVirtualDesktopManager` says
  it is not on the current desktop. It hooks the cloak/uncloak events and recomputes 16 ms after them.
- Another window only counts as covering a Chromium window if it is visible, opaque, **not `WS_EX_TOOLWINDOW`**
  (the taskbar excepted) and **not `WS_EX_TRANSPARENT`**. The overlay is both a tool window and click-through, so it
  never makes Chromium think it is covered. The current desktop's Chromium apps therefore stay live under the overlay
  until the real switch [verified from source; not run].
- So at any moment, exactly one desktop's Chromium apps are frozen: the one that is not current. **No choice of switch
  time makes both sides live.**

Options to get "everything playing":

1. **Turn off Chromium's occlusion detection (recommended as an opt-in setting).**
   - **Edge:** the `WindowOcclusionEnabled` policy, set to 0, makes it keep drawing when covered or on another desktop.
     The policy is documented for Edge 89 and later on Windows, and refreshes without a restart [source: Microsoft
     Learn].
   - **Chrome:** the same Chromium policy. Chrome's own policy page could not be read here; Samsung's Chromium-based
     documentation lists it for Chrome on Windows since version 90 [source, not checked against Google's page].
   - **Electron apps** (Discord, VS Code, Spotify) do not read browser policies. They need the command-line switch
     `--disable-features=CalculateNativeWinOcclusion` in their shortcut. In CI that switch kept Edge live on another
     desktop (W3, 0.585 changed) [verified for Edge; inferred for Electron].
   - **Costs:**
     - Those apps keep painting while hidden all the time, not only during a gesture, which costs some background GPU,
       CPU and battery.
     - Browsers show "managed by your organization" while any policy is set.
     - Writing under `Software\Policies` probably needs administrator rights [inferred].
   - With this on, both desktops are fully live for the whole slide, like macOS. The switch can then happen at
     **release**, so focus stays put until the user lets go.
2. **Without it, switch at the start (default).** The incoming desktop's Chromium apps resume within about 65–80 ms
   (W4). The outgoing desktop's Chromium apps freeze on a frame that is only milliseconds old while sliding away.
   - Switching at the end would instead show the incoming apps' frame from when the user last left that desktop, which
     could be minutes old, and then jump.
   - The start is the less visible of the two [inferred].
3. **Temporarily pin the incoming desktop's windows (not recommended).** Pinning a window to all desktops through the
   undocumented `IVirtualDesktopPinnedApps` would uncloak it so it keeps drawing, and it would be unpinned at release.
   This changes real windows: z-order, taskbar buttons, and possibly covering the outgoing Chromium windows so that they
   freeze. If WinGestures crashed mid-gesture, the windows would stay pinned. Not worth it.

### 8.3 The two drawing routes, explained

The overlay shows other windows' live content through DWM thumbnails. There are two ways to get them and move them
every frame.

- **Route B, the public API (`DwmRegisterThumbnail`):**
  - Documented and supported since Windows Vista; it worked in every CI run.
  - Each window's thumbnail is moved with its own call every frame, at about 0.1–0.3 ms each on the CI VM.
  - With 15 windows that is roughly 1.5–4.5 ms per frame. A 144 Hz frame lasts 6.9 ms, so many windows at high refresh
    rates could make it stutter [inferred].
  - A cheaper public variant to measure: put each desktop's thumbnails in their own host window and move the two host
    windows instead. That is one `DeferWindowPos` per frame, however many windows there are [inferred, not measured].
- **Route A, undocumented (`DwmpCreateSharedThumbnailVisual`):**
  - It gives each window's thumbnail as a DirectComposition visual. All of them go into one tree, and the whole tree
    moves with one offset change and one commit, about 0.03–0.05 ms per frame, which is about 100× cheaper.
  - Updates are also atomic: every window moves on the same frame.
  - It is not documented and could change with a Windows update.
  - In CI only the first thumbnail per destination worked; further calls failed with `E_INVALIDARG`.
- **The spike:** a time-boxed experiment, about half a day, to find out why the later calls fail, probably an
  argument or flag the call expects. It decides whether route A is usable.
- **Recommendation:** build the first version on route B, measure it on the user's PC with their real window count,
  and do the spike only if route B stutters. Route B stays the fallback either way.

### 8.4 Options without a browser policy or per-app flags

The user rejected both options in 8.2:

- the policy, because browsers then show "managed by your organization";
- the shortcut flags, as too much work for an average user.

Remaining options:

1. **The `CHROME_HEADLESS` environment variable: tested, does not work.** [source: `ui/aura/native_window_occlusion_tracker.cc`]
   - **What the code does:** Chromium turns native occlusion tracking off when this variable is set, unless a test-only
     feature is enabled. It reads the variable once, when the app starts. The code comment says it exists for
     chromedriver.
   - **What WinGestures would do:** set it once per user under `HKCU\Environment`. That needs no admin rights, shows
     no banner, and edits no shortcuts. It would cover Chrome, Edge and every Electron app (Discord, VS Code, Spotify),
     because they all share this code [inferred for Electron].
   - **Catches:**
     - Apps only see it after they restart.
     - It is an unofficial switch that Chromium could change.
     - Chromium also reads it elsewhere to mean "running unattended", for example in crash reporting [from memory,
       not verified]. Its other side effects are unknown and need checking app by app.
   - **CI result [verified]:** it does **not** help.
     - In [run 49391969684](macos-space-swipe/ci-run-49391969684-chrome-headless-log.txt), an Edge 158 started with
       only `CHROME_HEADLESS=1` and no flags stayed frozen on the other desktop (0.000 changed), exactly like a normal
       Edge.
     - The variable only turns off an "always track" mode. The normal occlusion check, including the "on another
       desktop" rule, still runs.
     - No policy-free, flag-free way to keep Chromium drawing on a hidden desktop was found. The chrome://flags entry
       for it also appears to be gone from current Chromium (`flag-metadata.json` has no entry) [source, partly
       checked].
2. **Switch halfway, with no setting at all.** Make the real switch when the slide passes 50%.
   - Before that point, the outgoing desktop covers most of the screen and is fully live. Only the incoming Chromium
     windows, on the smaller part of the screen, show their old frame.
   - After it, the incoming desktop is live within about 70 ms (W4), and only the outgoing Chromium windows freeze, on
     a frame a few hundred ms old, while they slide off.
   - Frozen Chromium content is therefore always on the smaller part of the screen.
   - Focus moves at the halfway point. A cancel after it costs a switch back.
   - This is the best result available with no configuration at all [inferred].
3. **Pinning windows** (8.2, option 3) stays rejected. It changes real windows and leaves them pinned if WinGestures
   crashes.

## 9. Matching macOS's timing and feel exactly

The user decided that being fully live like macOS is not worth the effort, given the operating-system differences in
sections 8.2 and 8.4. The goal now is to copy **the switching animation itself**: its speed curves, its duration and
how it responds to the hand. Frozen Chromium content mid-slide is accepted.

### 9.1 What is publicly known about the native slide

- **Duration** [source]:
  - A full native slide takes **about 750–900 ms**. annoynt measured this from 120 fps screen recordings on macOS 27.0.1,
    on a built-in 120 Hz display. Its author notes external monitors may differ.
  - A 2020 blog post gives 630 ms for the slide, plus 150 ms before the window underneath becomes active, and says
    the slide grows longer on a 21:9 display (1180 ms in total).
  - Interspace claims the slide takes twice as long at 120 Hz as at 60 Hz. No method is given.
- **Shape** [source, qualitative only]:
  - The blog post calls it "ease out".
  - annoynt says that after a fast flick the Dock plays "the same spring" as its own slide, and that the Dock does not
    map gesture progress 1:1. A synthetic drag in annoynt's tests jumped about 20% on the first frame, stalled near 80%
    and then snapped.
  - **No public source gives the curve:** no Bezier control points, spring constants or percent-at-time data.
    instantspaces patches a duration constant inside the Dock but does not state its stock value.
- **Third-party imitations** (their own choices, not measurements):
  - Interspace: a critically damped spring with a response of 0.19 s, commit past 25% or on a flick faster than
    1.5 Spaces/s, and a 12% rubber band.
  - Spacewalk: 240 ms "smooth" easing.
  
  These are tuned by eye, not copied from macOS.

So the exact curve has to be **measured**; 9.4 has the measurement from the user's MacBook.

### 9.2 Measuring it: a tool, already checked

[`macos-space-swipe/measure/`](macos-space-swipe/measure/README.md) holds:

- `measure_slide.py`, which takes an ordinary Mac screen recording, finds the slide position in every frame and fits
  a Bezier curve with a duration, plus a damped spring.
- A recording guide for the user's Mac:
  - Ctrl+arrow switches;
  - quick flicks;
  - slow drags that complete or spring back;
  - a full-trackpad-width drag, to measure how far the slide moves for a given finger travel;
  - the rubber band.

On synthetic videos with known curves it recovered:

- a 500 ms Bezier to within 1 ms, with control points within 0.01;
- spring response and damping to within about 3%;
- the gap between Spaces to within 1 px.

That held for variable-frame-rate video too [verified; table in the measure README]. Expected accuracy on a real
60 fps recording is about one frame (17 ms) in timing [inferred].

### 9.3 Reproducing a measured curve on Windows

The overlay from section 3 can play any curve exactly, at any refresh rate:

- **Time-based, not frame-based.** Each frame computes the position as curve(t − t₀) from
  `QueryPerformanceCounter`, so 60 Hz, 144 Hz and mixed-rate monitors all follow the same timing [inferred].
- **Aim at the moment the frame is shown.** Evaluate the curve at the next vblank from
  `DwmGetCompositionTimingInfo` (or the DirectComposition frame statistics), not at the moment of computation. This
  removes a constant one-frame lag [inferred].
- **The same three behaviours as macOS:**
  1. **Tracking:** while Back is held, the slide follows the mouse with the measured finger-to-slide ratio
     (adapted to mouse counts and the existing *Swipe distance*).
  2. **Release:** the measured spring takes over **at the current speed**, so there is no jump in velocity.
  3. **Fixed animation:** for the one-shot flick, the measured Bezier and duration, like Ctrl+arrow on the Mac.
- **Rubber band:** the measured overshoot at the first and last desktop.
- **Constants in one place:** they go into a pure `SlideCurve` class. Unit tests compare its output with the
  measured CSV files point by point, so the feel cannot drift by accident.
- **The real switch** (non-animated, about 12–22 ms in CI) happens under the overlay while the curve plays. The
  overlay waits for it before disappearing, so the curve's timing is never cut short.
- **Size:** about 100 extra lines beyond section 4's estimate for `SlideCurve`, its tests and the CSV fixtures. A
  version with only the one-shot fixed animation (no tracking or cancel) would be about 700 lines in total, tests
  included [inferred].

### 9.4 Measured on the user's MacBook (14 December 2026)

**Recording.** The user filmed their MacBook with an iPhone: handheld, 1080×1920, HDR, 30 fps, 14.7 s, trackpad swipes
between two Spaces. It holds about 6 s of slow back-and-forth drags and four quick complete switches. It has no
Ctrl+arrow switches.

**Where the video is.** The video is kept **outside the repository**, at
`Documents\coding_projects\WinGestures-research-data\macos-space-swipe\`, because it is large and the iPhone file
carries GPS location tags. Only the measurements are committed.

**Method.** [verified pipeline; scripts in [`measure/`](macos-space-swipe/measure/README.md)]
1. Every frame was registered to one reference frame with features on the keyboard, which is rigid with the screen
   (at least 468 RANSAC inliers per frame). The screen was then cut out, so the phone's movement drops out.
2. Each frame's column profile was contrast-normalised, so the phone's auto-exposure drops out.
3. The slide position was solved for the whole clip at once, as the cheapest smooth path, with each frame's motion
   blur modelled (up to about 80 px at 30 fps).
4. The noise floor is about 0.005 of a screen (2–3 px of the 492-px profile).

Per-frame data: [`results/2026-12-14-progress-per-frame.csv`](macos-space-swipe/measure/results/2026-12-14-progress-per-frame.csv).
Fits: [`results/2026-12-14-fit-output.txt`](macos-space-swipe/measure/results/2026-12-14-fit-output.txt).
Plot: [`results/2026-12-14-trackpad-switches.png`](macos-space-swipe/measure/results/2026-12-14-trackpad-switches.png).

**Results** [measured, one MacBook, 30 fps; ±1 frame = ±33 ms in timing]:

| What | Value |
|---|---|
| Tracking while the fingers are down | The slide follows the hand with no lag visible at 30 fps. It starts and stops in the same frame as the hand, and a still hand holds the slide still mid-way (6.3–6.7 s, held at 12%). Nothing snaps while the fingers are down. |
| Slide per finger travel | About 0.006 of a screen per reference pixel of hand movement, roughly **1.1–1.8 screens per full trackpad width**. This is low confidence: the hand position is the centroid of skin-coloured pixels. |
| A quick flick, from first motion | 50% at 133–167 ms, 90% at 333–367 ms, 99% at 533–633 ms. Visually finished in about **0.55–0.65 s**, total motion about 0.7 s. This is consistent with annoynt's ~0.75–0.9 s for a full slide. |
| Peak speed in a flick | 5.1–5.7 screens/s, reached at 25–50% of the way (67–133 ms). |
| **After release: exponential settle** | From about half-way on, the remaining distance shrinks to **0.77 of itself every 33 ms**, steady to ±0.03 across all four switches from 35% left down to the noise floor. That is a pure exponential with **τ ≈ 0.127 s** (0.124–0.129 s per switch), with **no overshoot or bounce**. A spring with a bounce, or even critical damping, would change the per-frame ratio over time; it does not. |
| Whole flick as one fixed curve (for a one-shot animation) | About **700 ms**, close to `cubic-bezier(0.35, 0.2, 0.07, 1.0)` (fits: 660–755 ms, rms 0.005–0.011). |
| Gap between the Spaces | About 5.7% of the screen width (28 of 492 px). This is less certain, because the measurement excludes a band at each edge. |
| Not measurable from this video | The Ctrl+arrow animation (not recorded), the rubber band at the last Space (not recorded), and whether the outgoing Space dims (the phone's auto-exposure hides it). |

**What this means for WinGestures** [inferred]:

- **While Back is held:** move the slide 1:1 with the mouse, with no smoothing, so it has no lag. Default travel:
  one full desktop for about 3× the existing *Swipe distance* (section 8), to tune by feel.
- **On release:** the slide goes to the target (next desktop, or back), closing the remaining distance exponentially
  with τ = 0.127 s:
  - per frame, `p += (target − p) · (1 − exp(−dt / 0.127))`, with `dt` the real time since the last frame;
  - this is identical at 60, 144 or mixed refresh rates;
  - stop and hand off when less than half a pixel is left.
  
  This is simpler than a spring and matches the measurement better.
- **Commit rule:** commit if the slide is past the halfway point or the release speed is high, else return.
  annoynt and Interspace use 25–35% plus a flick speed; keep section 3.1's values until the user tunes them.
- **One-shot flick mode** (today's gesture, no tracking): play about 700 ms of `cubic-bezier(0.35, 0.2, 0.07, 1.0)`.
  Or, closer still, a short push to about 45% at about 5 screens/s, then the same exponential.
- **Ctrl+arrow and the rubber band** still need a recording if they should match exactly. A Mac screen recording
  (⌘⇧5) would give clean 60 fps frames instead of camera footage.

## Sources

- Apple: [Use Multi-Touch gestures on Mac](https://support.apple.com/en-us/102482)
- [Apple Community: speed up desktop switching animation in macOS Tahoe](https://discussions.apple.com/thread/256195960)
- [jorvik-software notes: When the Stars Align](https://jorvik-software.pages.dev/notes/2026/04/10/when-the-stars-align) and [Redux](https://jorvik-software.pages.dev/notes/2026/04/11/when-the-stars-align-redux)
- [iss: Instant Space Switcher](https://github.com/joshuarli/iss); [Interspace](https://github.com/cnrad/interspace) (`Config.swift`, `TransitionMath.swift`, `TransitionController.swift`)
- [SkyLightInternals gist](https://gist.github.com/hym3242/28c83569bf23b351eb015fc22d0333d0)
- [Wikipedia: Quartz Compositor](https://en.wikipedia.org/wiki/Quartz_Compositor); [Eclectic Light: WindowServer](https://eclecticlight.co/2020/06/08/windowserver-display-compositor-and-input-event-router/)
- [Chromium: Mac occlusion](https://www.chromium.org/developers/design-documents/mac-occlusion); [Chromium: Windows native window occlusion tracking](https://chromium.googlesource.com/chromium/src/+/main/docs/windows_native_window_occlusion_tracking.md)
- [OSXDaily: Reduce Motion on Mac](https://osxdaily.com/2018/12/17/how-reduce-motion-mac-disable-animations/)
- Microsoft: [DWM thumbnail overview](https://learn.microsoft.com/en-us/windows/win32/dwm/thumbnail-ovw); [InjectSyntheticPointerInput](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-injectsyntheticpointerinput); [Raymond Chen on cloaking](https://devblogs.microsoft.com/oldnewthing/20200302-00/?p=103507)
- Windhawk mods: [smooth-virtual-desktop-switching](https://github.com/ramensoftware/windhawk-mods/blob/main/mods/smooth-virtual-desktop-switching.wh.cpp), [faster-virtual-desktop-switching](https://github.com/ramensoftware/windhawk-mods/blob/main/mods/faster-virtual-desktop-switching.wh.cpp), [PR #7915](https://github.com/ramensoftware/windhawk-mods/pull/7915)
- [ADeltaX: DWM Thumbnails, but with IDCompositionVisual](https://blog.adeltax.com/dwm-thumbnails-but-with-idcompositionvisual/)
- [wyndow: animation spike issue #2](https://github.com/fmgoliveira/wyndow/issues/2) and [PR #37](https://github.com/fmgoliveira/wyndow/pull/37)
- [OBS forum: window capture with virtual desktops](https://obsproject.com/forum/threads/window-capture-on-windows-10-virtual-desktop.132275/)
- macOS slide timing: [annoynt](https://github.com/biozalp/annoynt) (`Sources/Annoynt/Core/SpeedCurve.swift`, `docs/JOURNAL.md`), [grumpy.website/753](https://grumpy.website/753), [Spacewalk](https://github.com/InsaneArts/Spacewalk), [instantspaces](https://github.com/flawnn/instantspaces), [SpaceJumper](https://github.com/alberti42/SpaceJumper)
- Chromium source: [native_window_occlusion_tracker_win.cc](https://chromium.googlesource.com/chromium/src/+/main/ui/aura/native_window_occlusion_tracker_win.cc), [hwnd_util.cc](https://chromium.googlesource.com/chromium/src/+/main/ui/gfx/win/hwnd_util.cc)
- Microsoft: [Edge policy WindowOcclusionEnabled](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-browser-policies/windowocclusionenabled); Samsung: [window occlusion enabled](https://developer.samsung.com/browser/policy/window-occlusion-enabled.html)
- Wallpaper Engine: [2.1 release notes (per-desktop wallpapers, experimental)](https://steamdb.info/patchnotes/8867475); Steam discussions (a developer-attributed reply that fullscreen pause needs focus, seen in search results; the thread was not opened): https://steamcommunity.com/app/431960/discussions/
- CI runs (this research): [Experiment slide runs on `feature/slide-research`](https://github.com/MrPieGaming/WinGestures/actions/workflows/experiment-slide.yml), runs 49363513487 (thumbnails) and 49364570851 (DirectComposition)
