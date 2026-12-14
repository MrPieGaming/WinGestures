"""Measure the macOS Space-switch slide from a screen recording.

Reads a video with ffmpeg (no Python packages needed), finds each frame's slide position
(progress: 0 = first Space fully shown, 1 = next Space fully shown), and fits two models:

* a cubic Bezier easing with a duration (how a fixed animation such as Ctrl+Arrow is usually built);
* a damped spring (response, damping ratio, starting velocity), which is how a trackpad release behaves.

Usage:
    python measure_slide.py VIDEO [--start S] [--end S] [--width 480] [--csv out.csv] [--fit-from auto|S]

How it works: every frame is reduced to one row of numbers, the mean brightness of each column over
the middle of the screen (the menu bar and Dock stay still on macOS, so their rows are skipped).
A frame mid-slide is the first frame's row shifted left by p*W, followed by the last frame's row.
For each frame the p with the smallest difference is found, to sub-pixel accuracy.
"""
import argparse, math, os, re, shutil, subprocess, sys


def ffprobe_info(path):
    out = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries",
                          "stream=width,height,avg_frame_rate,r_frame_rate", "-of", "default=nw=1", path],
                         capture_output=True, text=True, check=True).stdout
    d = dict(l.split("=", 1) for l in out.split() if "=" in l)
    def rate(s):
        n, _, m = s.partition("/")
        return float(n) / float(m or 1)
    return int(d["width"]), int(d["height"]), rate(d.get("avg_frame_rate", "0/1")) or rate(d["r_frame_rate"])


def read_profiles(path, width, start, end, top=0.12, bottom=0.82):
    """Return (times, profiles). Each profile is the column means of rows top..bottom of the frame."""
    w0, h0, fps = ffprobe_info(path)
    height = max(2, round(h0 * width / w0 / 2) * 2)
    cmd = ["ffmpeg", "-v", "info", "-hide_banner"]
    if start is not None: cmd += ["-ss", str(start)]
    cmd += ["-i", path]
    if end is not None: cmd += ["-t", str(end - (start or 0))]
    # Screen recordings from macOS have a variable frame rate (a frame only when something changes),
    # so keep every frame as it is and read its real timestamp from showinfo.
    cmd += ["-vf", "scale=%d:%d:flags=area,format=gray,showinfo" % (width, height), "-fps_mode", "passthrough",
            "-f", "rawvideo", "-"]
    res = subprocess.run(cmd, capture_output=True, check=True)
    raw = res.stdout
    stamps = [float(m) for m in re.findall(r"pts_time:\s*([-0-9.e]+)", res.stderr.decode("utf-8", "replace"))]
    frame = width * height
    n = len(raw) // frame
    r0, r1 = int(height * top), int(height * bottom)
    profiles = []
    for i in range(n):
        base = i * frame
        cols = [0] * width
        for y in range(r0, r1):
            row = raw[base + y * width: base + (y + 1) * width]
            for x in range(width):
                cols[x] += row[x]
        k = float(r1 - r0)
        profiles.append([c / k for c in cols])
    if len(stamps) >= n:
        times = [(start or 0) + t for t in stamps[:n]]
    else:
        times = [(start or 0) + i / fps for i in range(n)]
    return times, profiles, fps


def frame_error(prof, first, last, p, W, seam_band, gap=0.0):
    """Mean absolute difference between prof and the model: a strip [first | gap | last] moved left by p*(W+gap)."""
    s = p * (W + gap)
    err, cnt = 0.0, 0
    seam = W - s
    for x in range(W):
        if abs(x - seam) < seam_band or abs(x - seam - gap) < seam_band:
            continue
        a = x + s  # position on the strip
        if 0 <= a <= W - 1:
            i = int(a); f = a - i
            v = first[i] if i >= W - 1 else first[i] * (1 - f) + first[i + 1] * f
        elif last is not None and W + gap <= a <= 2 * W + gap - 1:
            b = a - W - gap
            i = int(b); f = b - i
            v = last[i] if i >= W - 1 else last[i] * (1 - f) + last[i + 1] * f
        else:
            continue  # inside the gap or past either end
        err += abs(prof[x] - v); cnt += 1
    return err / cnt if cnt > W * (0.25 if last is not None else 0.1) else float("inf")


def find_progress(prof, first, last, W, direction, gap=0.0, lo=-0.25, hi=1.25):
    if direction < 0:  # slide to the right: mirror everything
        prof, first = prof[::-1], first[::-1]
        last = last[::-1] if last is not None else None
    band = W * 0.015
    best, bp = float("inf"), 0.0
    steps = int((hi - lo) * W / 3)
    for k in range(steps + 1):
        p = lo + (hi - lo) * k / steps
        e = frame_error(prof, first, last, p, W, band, gap)
        if e < best: best, bp = e, p
    step = 3.0 / W  # refine down to about 1/8 pixel
    for _ in range(5):
        cands = [bp - step, bp, bp + step]
        errs = [frame_error(prof, first, last, c, W, band, gap) for c in cands]
        j = min(range(3), key=lambda i: errs[i])
        bp, best = cands[j], errs[j]
        step /= 2
    return bp, best


def detect_direction(profs, first, W):
    """+1 if the content moves left (next Space comes in from the right), -1 if it moves right.
    Uses the first frame that clearly differs from the first one, and only the middle half of the
    screen, which the outgoing Space still covers early in the slide."""
    early = None
    for pr in profs:
        if sum(abs(a - b) for a, b in zip(pr, first)) / W > 1.0:
            early = pr
            break
    if early is None:
        return 1
    best = (float("inf"), 0)
    for sh in range(-W // 4, W // 4 + 1):
        e = sum(abs(early[x] - first[x + sh]) for x in range(W // 4, 3 * W // 4)) / (W // 2)
        if e < best[0]: best = (e, sh)
    return 1 if best[1] >= 0 else -1


def estimate_gap(profs, first, last, W, direction):
    """Gap between the two Spaces, in profile pixels: the one that fits the mid-slide frames best."""
    sample = profs[len(profs) // 3: 2 * len(profs) // 3: max(1, len(profs) // 12)] or profs
    best = (float("inf"), 0)
    for g in range(0, int(W * 0.12) + 1, 1):
        tot = sum(find_progress(pr, first, last, W, direction, g)[1] for pr in sample)
        if tot < best[0]: best = (tot, g)
    return best[1]


# ---------- models ----------

def bezier_progress(t, x1, y1, x2, y2):
    """CSS-style cubic-bezier easing: map time fraction t to progress."""
    if t <= 0: return 0.0
    if t >= 1: return 1.0
    s = t
    for _ in range(12):  # Newton on x(s) = t
        x = 3 * (1 - s) ** 2 * s * x1 + 3 * (1 - s) * s * s * x2 + s ** 3 - t
        dx = 3 * (1 - s) ** 2 * x1 + 6 * (1 - s) * s * (x2 - x1) + 3 * s * s * (1 - x2)
        if abs(dx) < 1e-9: break
        s = min(1.0, max(0.0, s - x / dx))
    return 3 * (1 - s) ** 2 * s * y1 + 3 * (1 - s) * s * s * y2 + s ** 3


def spring_progress(t, p0, v0, response, zeta, target=1.0):
    """Damped spring from p0 (velocity v0, progress/s) towards target. response = 2*pi/omega0."""
    if t <= 0: return p0
    return target - 1.0 + _spring_to_one(t, p0 - target + 1.0, v0, response, zeta)


def _spring_to_one(t, p0, v0, response, zeta):
    w = 2 * math.pi / response
    x0 = p0 - 1.0
    if abs(zeta - 1) < 1e-6:
        return 1 + (x0 + (v0 + w * x0) * t) * math.exp(-w * t)
    if zeta < 1:
        wd = w * math.sqrt(1 - zeta * zeta)
        return 1 + math.exp(-zeta * w * t) * (x0 * math.cos(wd * t) + (v0 + zeta * w * x0) / wd * math.sin(wd * t))
    r = w * math.sqrt(zeta * zeta - 1)
    a, b = -zeta * w + r, -zeta * w - r
    c2 = (v0 - a * x0) / (b - a); c1 = x0 - c2
    return 1 + c1 * math.exp(a * t) + c2 * math.exp(b * t)


def nelder_mead(f, x0, scale, iters=600):
    n = len(x0)
    pts = [list(x0)] + [[x0[j] + (scale[j] if j == i else 0) for j in range(n)] for i in range(n)]
    vals = [f(p) for p in pts]
    for _ in range(iters):
        order = sorted(range(n + 1), key=lambda i: vals[i])
        pts = [pts[i] for i in order]; vals = [vals[i] for i in order]
        c = [sum(p[j] for p in pts[:-1]) / n for j in range(n)]
        r = [c[j] + (c[j] - pts[-1][j]) for j in range(n)]; fr = f(r)
        if fr < vals[0]:
            e = [c[j] + 2 * (c[j] - pts[-1][j]) for j in range(n)]; fe = f(e)
            pts[-1], vals[-1] = (e, fe) if fe < fr else (r, fr)
        elif fr < vals[-2]:
            pts[-1], vals[-1] = r, fr
        else:
            k = [c[j] + 0.5 * (pts[-1][j] - c[j]) for j in range(n)]; fk = f(k)
            if fk < vals[-1]:
                pts[-1], vals[-1] = k, fk
            else:
                for i in range(1, n + 1):
                    pts[i] = [pts[0][j] + 0.5 * (pts[i][j] - pts[0][j]) for j in range(n)]
                    vals[i] = f(pts[i])
    i = min(range(n + 1), key=lambda i: vals[i])
    return pts[i], vals[i]


def fit_bezier(ts, ps):
    def cost(q):
        t0, dur, x1, y1, x2, y2 = q
        if dur <= 0.02 or not (0 <= x1 <= 1 and 0 <= x2 <= 1): return 1e9
        return sum((bezier_progress((t - t0) / dur, x1, y1, x2, y2) - p) ** 2 for t, p in zip(ts, ps)) / len(ts)
    best = None
    for guess in ([0.25, 0.1, 0.25, 1.0], [0.0, 0.0, 0.58, 1.0], [0.42, 0.0, 0.58, 1.0], [0.2, 0.8, 0.2, 1.0]):
        q, v = nelder_mead(cost, [ts[0], ts[-1] - ts[0], *guess], [0.02, 0.05, 0.1, 0.1, 0.1, 0.1])
        if best is None or v < best[1]: best = (q, v)
    return best


def fit_spring(ts, ps, vs, target=1.0):
    t0 = ts[0]
    def cost(q):
        resp, zeta, v0 = q
        if resp <= 0.02 or zeta <= 0.05: return 1e9
        return sum((spring_progress(t - t0, ps[0], v0, resp, zeta, target) - p) ** 2 for t, p in zip(ts, ps)) / len(ts)
    best = None
    for z in (0.7, 1.0, 1.3):
        q, v = nelder_mead(cost, [0.3, z, vs], [0.05, 0.1, 1.0])
        if best is None or v < best[1]: best = (q, v)
    return best


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("video")
    ap.add_argument("--start", type=float); ap.add_argument("--end", type=float)
    ap.add_argument("--width", type=int, default=480)
    ap.add_argument("--csv")
    ap.add_argument("--fit-from", default="auto", help="time (s) where the spring fit starts; auto = peak speed")
    a = ap.parse_args()
    if not shutil.which("ffmpeg"): sys.exit("ffmpeg is needed on PATH")

    ts, profs, fps = read_profiles(a.video, a.width, a.start, a.end)
    W = a.width
    first, last = profs[0], profs[-1]
    same_space = sum(abs(a - b) for a, b in zip(first, last)) / W < 2.0
    if same_space:
        print("starts and ends on the same Space: a cancelled swipe; matching the outgoing Space only")
        last = None
    d = detect_direction(profs, first, W)
    # frames in motion, for the gap estimate
    if same_space:
        g = 0
    else:
        raw = [find_progress(pr, first, last, W, d)[0] for pr in profs]
        mid_frames = [pr for pr, p in zip(profs, raw) if 0.2 < p < 0.8] or profs
        g = estimate_gap(mid_frames, first, last, W, d)
    print("gap between Spaces: %d px of %d (%.1f%% of the width)" % (g, W, 100.0 * g / W))
    ps, errs = [], []
    for pr in profs:
        p, e = find_progress(pr, first, last, W, d, g)
        ps.append(p); errs.append(e)
    print("frames %d (nominal %.2f fps), direction %s, median match error %.2f grey levels"
          % (len(ps), fps, "left (next Space comes from the right)" if d > 0 else "right", sorted(errs)[len(errs) // 2]))

    # motion window
    moving = [i for i in range(1, len(ps)) if abs(ps[i] - ps[i - 1]) > 0.002]
    if not moving: sys.exit("no motion found")
    i0, i1 = max(0, moving[0] - 1), min(len(ps) - 1, moving[-1] + 1)
    vel = [0.0] + [(ps[i] - ps[i - 1]) / max(1e-6, ts[i] - ts[i - 1]) for i in range(1, len(ps))]
    t_start = ts[i0]
    print("\n t(ms)  progress  speed(/s)  match-err")
    for i in range(i0, i1 + 1):
        print("%6.0f  %8.4f  %9.2f  %8.2f" % ((ts[i] - t_start) * 1000, ps[i], vel[i], errs[i]))
    if a.csv:
        with open(a.csv, "w") as f:
            f.write("t_ms,progress,speed,match_error\n")
            for i in range(len(ps)):
                f.write("%.2f,%.5f,%.4f,%.3f\n" % ((ts[i] - t_start) * 1000, ps[i], vel[i], errs[i]))

    seg_t, seg_p = ts[i0:i1 + 1], ps[i0:i1 + 1]
    target = 0.0 if same_space else 1.0
    if same_space:
        k = max(range(i0, i1 + 1), key=lambda i: ps[i])
        print("\nfurthest point %.3f at %.0f ms; back to rest at %.0f ms"
              % (ps[k], (ts[k] - t_start) * 1000, (ts[i1] - t_start) * 1000))
    else:
        end_p = seg_p[-1]
        def when(frac):
            for t, p in zip(seg_t, seg_p):
                if p >= frac * end_p: return (t - t_start) * 1000
            return float("nan")
        print("\nreached 10/50/90/99%% of the way at %.0f / %.0f / %.0f / %.0f ms; overshoot %.1f%%; peak speed %.2f /s"
              % (when(.1), when(.5), when(.9), when(.99), max(0.0, (max(seg_p) - end_p) / max(1e-9, end_p) * 100),
                 max(abs(v) for v in vel[i0:i1 + 1])))
        q, v = fit_bezier(seg_t, [p / end_p for p in seg_p])
        print("bezier fit: start %+.0f ms, duration %.0f ms, cubic-bezier(%.3f, %.3f, %.3f, %.3f), rms %.4f"
              % ((q[0] - t_start) * 1000, q[1] * 1000, q[2], q[3], q[4], q[5], math.sqrt(v)))

    if a.fit_from == "auto":
        if same_space:  # the spring starts where the slide turns back
            k = max(range(i0, i1 + 1), key=lambda i: ps[i])
        else:
            k = max(range(i0, i1 + 1), key=lambda i: abs(vel[i]))
    else:
        k = min(range(len(ts)), key=lambda i: abs(ts[i] - float(a.fit_from)))
    st, sp = ts[k:i1 + 1], ps[k:i1 + 1]
    if not same_space:
        sp = [p / seg_p[-1] for p in sp]
    if len(st) >= 4:
        v0 = vel[k] if same_space else vel[k] / seg_p[-1]
        q, v = fit_spring(st, sp, v0, target)
        print("spring fit from %.0f ms: response %.3f s, damping ratio %.2f, start speed %.2f /s, rms %.4f"
              % ((ts[k] - t_start) * 1000, q[0], q[1], q[2], math.sqrt(v)))


if __name__ == "__main__":
    main()
