"""Fit curves to the per-frame progress from analyze_phone_slides.py.

    python fit_phone_slides.py progress.csv [--plot out.png] [--trackpad-width-px 285]

For every complete switch (A to B or B to A) it reports timings and fits, on the progress
normalised to run from 0 to 1:
* after release (taken as the frame of peak speed): a damped spring, and a pure exponential;
* the whole motion: a cubic Bezier with a duration.
For the slow drags it relates the slide to the hand's position on the trackpad.
"""
import argparse, csv, math, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from measure_slide import bezier_progress, spring_progress, nelder_mead


def load(path):
    rows = list(csv.DictReader(open(path)))
    t = [float(r["t_s"]) for r in rows]
    p = [float(r["progress"]) for r in rows]
    h = [float(r["hand_x_ref_px"]) if r["hand_x_ref_px"] else float("nan") for r in rows]
    return t, p, h


def switches(t, p):
    """(i0, i1, direction) for each move from rest near 0 to rest near 1, or back."""
    out, i = [], 1
    n = len(p)
    while i < n:
        if abs(p[i] - p[i - 1]) > 0.02:
            j = i
            while j < n - 1 and abs(p[j + 1] - p[j]) > 0.0015:
                j += 1
            a, b = p[max(0, i - 2)], p[j]
            if abs(b - a) > 0.8:
                # extend the end until within 0.3% of the final value
                out.append((max(0, i - 2), j, 1 if b > a else -1))
            i = j + 1
        else:
            i += 1
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("csv"); ap.add_argument("--plot")
    ap.add_argument("--trackpad-width-px", type=float, default=285.0)
    a = ap.parse_args()
    t, p, h = load(a.csv)
    results = []
    for (i0, i1, d) in switches(t, p):
        a0, a1 = p[i0], p[i1]
        q = [(x - a0) / (a1 - a0) for x in p[i0:i1 + 1]]
        tt = [x - t[i0] for x in t[i0:i1 + 1]]
        v = [0.0] + [(q[k] - q[k - 1]) / (tt[k] - tt[k - 1]) for k in range(1, len(q))]
        k = max(range(len(q)), key=lambda j: v[j])
        start = next(j for j in range(len(q)) if q[j] > 0.01)
        def when(f):
            return next((tt[j] for j in range(len(q)) if q[j] >= f), float("nan"))
        print("\n%s switch at %.3f s: %d frames" % ("A->B" if d > 0 else "B->A", t[i0], i1 - i0 + 1))
        print("  from first motion: 50%% at %.0f ms, 90%% at %.0f ms, 99%% at %.0f ms; peak speed %.1f screens/s at %.0f ms (p=%.2f)"
              % (1000 * (when(.5) - tt[start]), 1000 * (when(.9) - tt[start]), 1000 * (when(.99) - tt[start]),
                 v[k], 1000 * (tt[k] - tt[start]), q[k]))
        # release tail: spring and exponential, from the peak-speed frame
        ts_, qs = [x - tt[k] for x in tt[k:]], q[k:]
        def sc(z):
            resp, zeta, v0 = z
            if resp <= 0.02 or zeta <= 0.05: return 1e9
            return sum((spring_progress(x, qs[0], v0, resp, zeta) - y) ** 2 for x, y in zip(ts_, qs)) / len(qs)
        best = None
        for z0 in (0.8, 1.0, 1.3):
            r = nelder_mead(sc, [0.4, z0, v[k]], [0.1, 0.2, 1.0])
            if best is None or r[1] < best[1]: best = r
        (resp, zeta, v0), err = best
        def ec(z):
            tau, = z
            if tau <= 0.005: return 1e9
            return sum((1 - (1 - qs[0]) * math.exp(-x / tau) - y) ** 2 for x, y in zip(ts_, qs)) / len(qs)
        (tau,), eerr = nelder_mead(ec, [0.12], [0.03])
        print("  after peak speed: spring response %.3f s, damping %.2f, start speed %.1f/s (rms %.4f); exponential tau %.3f s (rms %.4f)"
              % (resp, zeta, v0, math.sqrt(err), tau, math.sqrt(eerr)))
        # whole motion as a Bezier
        def bc(z):
            t0, dur, x1, y1, x2, y2 = z
            if dur <= 0.05 or not (0 <= x1 <= 1 and 0 <= x2 <= 1): return 1e9
            return sum((bezier_progress((x - t0) / dur, x1, y1, x2, y2) - y) ** 2 for x, y in zip(tt, q)) / len(q)
        bb = None
        for g in ([0.25, 0.1, 0.25, 1.0], [0.4, 0.0, 0.2, 1.0], [0.3, 0.6, 0.1, 1.0]):
            r = nelder_mead(bc, [tt[start] - 0.02, 0.5, *g], [0.02, 0.1, 0.1, 0.1, 0.1, 0.1], iters=1500)
            if bb is None or r[1] < bb[1]: bb = r
        (t0, dur, x1, y1, x2, y2), berr = bb
        print("  whole motion as a Bezier: %.0f ms, cubic-bezier(%.2f, %.2f, %.2f, %.2f) (rms %.4f)"
              % (dur * 1000, x1, y1, x2, y2, math.sqrt(berr)))
        results.append(dict(t=tt, q=q, k=k, start=start, d=d, spring=(resp, zeta, v0), tau=tau, t_abs=t[i0]))

    # slow drags: slide vs hand position, before the first switch
    first = min((r["t_abs"] for r in results), default=t[-1])
    pairs = [(hh, pp) for tt_, pp, hh in zip(t, p, h) if tt_ < first and math.isfinite(hh)]
    if len(pairs) > 10:
        n = len(pairs); mx = sum(x for x, _ in pairs) / n; my = sum(y for _, y in pairs) / n
        sxx = sum((x - mx) ** 2 for x, _ in pairs); sxy = sum((x - mx) * (y - my) for x, y in pairs)
        syy = sum((y - my) ** 2 for _, y in pairs)
        slope = sxy / sxx; r = sxy / math.sqrt(sxx * syy)
        print("\nslow drags (%d frames before %.1f s): slide = %.5f per hand px (r = %.2f)" % (n, first, slope, r))
        print("  = %.2f screens per full trackpad width (trackpad %.0f px wide in the reference frame)"
              % (abs(slope) * a.trackpad_width_px, a.trackpad_width_px))

    if a.plot and results:
        plot(results, a.plot)


def plot(results, path):
    try:
        import numpy as np, cv2
    except ImportError:
        print("plot skipped: needs numpy and opencv"); return
    Wd, Hd, m = 900, 520, 60
    img = np.full((Hd, Wd, 3), 255, np.uint8)
    tmax = 0.7
    X = lambda x: int(m + (x / tmax) * (Wd - 2 * m)); Y = lambda y: int(Hd - m - y * (Hd - 2 * m))
    for gx in np.arange(0, tmax + 1e-9, 0.1):
        cv2.line(img, (X(gx), Y(0)), (X(gx), Y(1.05)), (225, 225, 225), 1)
        cv2.putText(img, "%d" % round(gx * 1000), (X(gx) - 12, Hd - m + 22), cv2.FONT_HERSHEY_SIMPLEX, 0.45, (60, 60, 60), 1)
    for gy in (0, 0.25, 0.5, 0.75, 1.0):
        cv2.line(img, (X(0), Y(gy)), (X(tmax), Y(gy)), (225, 225, 225), 1)
        cv2.putText(img, "%.2f" % gy, (8, Y(gy) + 5), cv2.FONT_HERSHEY_SIMPLEX, 0.45, (60, 60, 60), 1)
    cv2.putText(img, "ms after the slide starts moving", (Wd // 2 - 130, Hd - 12), cv2.FONT_HERSHEY_SIMPLEX, 0.5, (40, 40, 40), 1)
    cv2.putText(img, "macOS Space switch, trackpad swipe: progress (measured, 30 fps)", (m, 30), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (20, 20, 20), 1)
    shades = [(30, 30, 30), (90, 90, 90), (150, 150, 150), (60, 60, 60)]
    marks = ["o", "s", "^", "x"]
    for n_, r in enumerate(results):
        c = shades[n_ % 4]
        t0 = r["t"][r["start"]]
        pts = [(X(x - t0), Y(y)) for x, y in zip(r["t"], r["q"]) if 0 <= x - t0 <= tmax]
        for a_, b_ in zip(pts, pts[1:]):
            cv2.line(img, a_, b_, c, 1)
        for (px, py) in pts:
            mk = marks[n_ % 4]
            if mk == "o": cv2.circle(img, (px, py), 4, c, 1)
            elif mk == "s": cv2.rectangle(img, (px - 3, py - 3), (px + 3, py + 3), c, 1)
            elif mk == "^": cv2.drawMarker(img, (px, py), c, cv2.MARKER_TRIANGLE_UP, 9, 1)
            else: cv2.drawMarker(img, (px, py), c, cv2.MARKER_TILTED_CROSS, 8, 1)
        cv2.putText(img, "switch %d (%s)" % (n_ + 1, "A->B" if r["d"] > 0 else "B->A"), (Wd - 230, Hd - m - 110 + 22 * n_),
                    cv2.FONT_HERSHEY_SIMPLEX, 0.5, c, 1)
    cv2.imwrite(path, img)
    print("plot written to", path)


if __name__ == "__main__":
    main()
