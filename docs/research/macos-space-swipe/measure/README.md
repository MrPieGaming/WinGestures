# Measuring the macOS Space slide

Nobody has published the curve macOS uses to slide between Spaces. The best public data, from annoynt's 120 fps
recordings, gives only the duration. These two scripts measure the curve from an ordinary screen recording.

- `measure_slide.py VIDEO [--start S --end S]` finds the slide position in every frame and fits two models:
  - a cubic Bezier with a duration, the usual model for a fixed animation such as Ctrl+→;
  - a damped spring (response, damping ratio, starting speed), the usual model after a trackpad release.

  It needs only Python 3 and `ffmpeg` on PATH. It reads each frame's real timestamp, so variable-frame-rate Mac
  recordings work. It handles a gap between the Spaces and a cancelled swipe that springs back to the same Space.
- `make_test_video.py` makes synthetic recordings with a known curve, to check the measurement.

## Accuracy, checked on synthetic videos (640×400, H.264, 60 fps)

| Video | Set | Measured |
|---|---|---|
| Bezier, 500 ms, (0.25, 0.1, 0.25, 1) | as set | 501 ms, (0.248, 0.106, 0.250, 1.000), rms 0.0005 |
| Same, one frame in three dropped (variable frame rate) | as set | 501 ms, (0.249, 0.112, 0.249, 1.000) |
| Spring from rest, response 0.35 s, damping 0.85, speed 6/s | as set | 0.341 s, 0.87, 5.80/s (fit from the start) |
| Bouncy spring, response 0.5 s, damping 0.6 | as set | 0.517 s, 0.58, overshoot 10.8% |
| Cancelled swipe: out to 0.3, spring back, response 0.3 s, damping 1.0 | as set | 0.307 s, 0.98 |
| Gap between the Spaces, 18 px of 640 | 13.5 px at 480 | 13 px |

## How to record on the Mac

1. **Set up.**
   - Turn Reduce Motion off (System Settings → Accessibility → Display).
   - Have two Spaces next to each other that look clearly different, such as different wallpapers with a few windows.
   - Nothing on screen should move by itself: pause videos and close animated pages. Moving content confuses the
     match.
   - If the Mac has a 120 Hz ProMotion display, note that, and also note the macOS version.
2. **Start a full-screen recording** with ⌘⇧5 → *Record Entire Screen*, or with QuickTime → *New Screen Recording*.
3. **Do these, waiting about 2 seconds after each one** so every slide starts and ends at rest:
   1. Ctrl+→, then Ctrl+←, twice. These show the fixed animation.
   2. A quick flick of the swipe gesture to the next Space and back, twice.
   3. A slow drag about halfway, a one-second hold, then release, so it completes.
   4. A slow drag about a quarter of the way, then release, so it springs back.
   5. With fingers at one edge of the trackpad, a slow drag across its full width, a hold, then release. This shows
      how far the slide moves for a given finger travel.
   6. A swipe past the last Space, then release, to show the rubber band.
4. Stop the recording and copy the `.mov` file to the Windows PC.

## Analysing

Find the times of each slide, for example from the progress column of a first pass, then run one slide at a time:

```
python measure_slide.py recording.mov --start 3.0 --end 5.5 --csv ctrl-right.csv
```

Each clip must start before the motion and end after it has fully settled. For a release after a drag, pass
`--fit-from` with the time of the release. The first frame where the speed starts to fall is a good estimate.

## Phone video of the screen (what was actually recorded on 2026-12-14)

A handheld phone video works too, with three extra steps. They need `numpy` and `opencv-python-headless`.

```
python stabilize_phone_video.py VIDEO stab.npz --ref-time 1.0 --screen 8 225 500 505 --keyboard 580 760 --trackpad 90 765 375 940
python analyze_phone_slides.py stab.npz --a 0.0 1.4 --b 8.6 9.8 --csv progress.csv
python fit_phone_slides.py progress.csv --plot curves.png
```

1. `stabilize_phone_video.py` registers every frame to a reference frame with ORB features on the keyboard,
   which is rigid with the screen. It then cuts out the screen and records where the hand is on the trackpad. The
   coordinates are pixels of the reference frame scaled to 540 px wide: look at one frame to choose them.
2. `analyze_phone_slides.py` takes the rest periods of Space A and Space B (B to the right of A). It solves the
   slide position for every frame as the cheapest smooth path, modelling each frame's motion blur, which matters at
   30 fps.
3. `fit_phone_slides.py` finds the complete switches, then reports their timings, a spring fit and an exponential
   fit of the settle after peak speed, and a Bezier fit of the whole motion. It also relates the slow drags to the
   hand.

Results from the user's MacBook are in [`results/`](results/) and in section 9.4 of the report.
