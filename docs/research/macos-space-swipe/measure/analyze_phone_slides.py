"""Slide position per frame from a stabilised phone video (see stabilize_phone_video.py).

Two Spaces, A and B, with B to the right of A. A frame is modelled as the strip
[left neighbour | A | gap | B] moved left by p * (W + gap): p = 0 shows A, p = 1 shows B,
p < 0 reveals the Space to the left of A (its content is unknown, so it is skipped).
Profiles are column means of the screen, contrast-normalised locally, so the phone's
auto-exposure does not matter.

    python analyze_phone_slides.py STAB.npz --a T0 T1 --b T0 T1 [--csv out.csv]
--a / --b: time ranges (s) where A / B is shown at rest.
"""
import argparse, math, sys
import numpy as np


def normalise(prof, win=25):
    """Subtract a local mean and divide by a local spread, ignoring NaNs."""
    v = np.isfinite(prof)
    x = np.where(v, prof, 0.0); w = v.astype(float)
    k = np.ones(win)
    s = np.convolve(x, k, "same"); n = np.convolve(w, k, "same")
    mean = s / np.maximum(n, 1)
    s2 = np.convolve(np.where(v, (prof - mean) ** 2, 0.0), k, "same")
    sd = np.sqrt(s2 / np.maximum(n, 1)) + 2.0
    out = (prof - mean) / sd
    out[~v] = np.nan
    return out


def sample(prof, pos):
    """Linear interpolation of prof at positions pos (NaN outside)."""
    W = len(prof)
    i = np.floor(pos).astype(int); f = pos - i
    ok = (i >= 0) & (i < W - 1)
    out = np.full(pos.shape, np.nan)
    ii = i[ok]
    out[ok] = prof[ii] * (1 - f[ok]) + prof[ii + 1] * f[ok]
    return out


def cost(frame, A, B, p, gap, band=6):
    W = len(frame)
    x = np.arange(W, dtype=float)
    s = p * (W + gap)
    a = x + s
    model = np.full(W, np.nan)
    inA = (a >= 0) & (a <= W - 1)
    model[inA] = sample(A, a[inA])
    b = a - W - gap
    inB = (b >= 0) & (b <= W - 1)
    if B is not None:
        model[inB] = sample(B, b[inB])
    seam1, seam2 = W - s, W - s + gap  # where A ends and B starts on screen
    seam0 = -s  # where A starts (left neighbour beyond it)
    keep = np.isfinite(model) & np.isfinite(frame)
    keep &= (np.abs(x - seam1) > band) & (np.abs(x - seam2) > band) & (np.abs(x - seam0) > band)
    n = keep.sum()
    if n < W * 0.12:
        return np.inf
    return float(np.mean(np.abs(frame[keep] - model[keep])))


def best_p(frame, A, B, gap, lo=-0.6, hi=1.1):
    W = len(frame)
    grid = np.arange(lo, hi, 2.0 / (W + gap))
    cs = np.array([cost(frame, A, B, p, gap) for p in grid])
    j = int(np.argmin(cs))
    p = grid[j]
    step = 1.0 / (W + gap)
    for _ in range(6):  # golden-ish refinement to ~1/32 px
        c = [cost(frame, A, B, q, gap) for q in (p - step, p, p + step)]
        p = (p - step, p, p + step)[int(np.argmin(c))]
        step /= 2
    return p, cost(frame, A, B, p, gap), cs


def model_bank(A, B, gap, W, grid, blurs, band=6):
    """Model profiles for every p in grid and every motion-blur length (px), NaN where unknown."""
    x = np.arange(W, dtype=float)
    base = np.full((len(grid), W), np.nan)
    for k, p in enumerate(grid):
        s = p * (W + gap)
        a = x + s
        inA = (a >= 0) & (a <= W - 1)
        base[k, inA] = sample(A, a[inA])
        b = a - W - gap
        inB = (b >= 0) & (b <= W - 1)
        base[k, inB] = sample(B, b[inB])
        for seam in (W - s, W - s + gap, -s):
            base[k, np.abs(x - seam) <= band] = np.nan
    bank = []
    v = np.isfinite(base).astype(float)
    z = np.where(np.isfinite(base), base, 0.0)
    cz = np.concatenate([np.zeros((len(grid), 1)), np.cumsum(z, axis=1)], axis=1)
    cv = np.concatenate([np.zeros((len(grid), 1)), np.cumsum(v, axis=1)], axis=1)
    for L in blurs:
        if L <= 1:
            bank.append(base.copy()); continue
        h = L // 2
        lo = np.clip(np.arange(W) - h, 0, W); hi = np.clip(np.arange(W) + h + 1, 0, W)
        cnt = cv[:, hi] - cv[:, lo]
        m = (cz[:, hi] - cz[:, lo]) / np.maximum(cnt, 1)
        m[cnt < (hi - lo)] = np.nan  # blur window touches an unknown part
        bank.append(m)
    return np.stack(bank)  # blurs x grid x W


def solve_path(prof, A, B, gap, t, max_step=0.45, smooth=0.6):
    """Best p per frame: cost of every (p, blur) per frame, then the cheapest smooth path (Viterbi)."""
    W = prof.shape[1]
    step = 2.0 / (W + gap)
    grid = np.arange(-0.6, 1.1 + step, step)
    blurs = list(range(0, 161, 8))
    bank = model_bank(A, B, gap, W, grid, blurs)
    n = len(prof)
    C = np.full((n, len(grid)), np.inf); Lbest = np.zeros((n, len(grid)))
    for i, f in enumerate(prof):
        diff = np.abs(bank - f[None, None, :])
        ok = np.isfinite(diff)
        cnt = ok.sum(axis=2)
        c = np.where(ok, diff, 0).sum(axis=2) / np.maximum(cnt, 1)
        c[cnt < W * 0.3] = np.inf
        c = c + 0.0008 * np.array(blurs)[:, None]  # prefer less blur when equal
        j = np.argmin(c, axis=0)
        C[i] = c[j, np.arange(len(grid))]
        Lbest[i] = np.array(blurs)[j]
    # Viterbi with a hard limit on the step and a small cost per unit of movement
    K = int(max_step / step)
    D = C[0].copy(); back = np.zeros((n, len(grid)), int)
    for i in range(1, n):
        best = np.full(len(grid), np.inf); arg = np.zeros(len(grid), int)
        for dk in range(-K, K + 1):
            prev = np.roll(D, dk)
            if dk > 0: prev[:dk] = np.inf
            elif dk < 0: prev[dk:] = np.inf
            cand = prev + smooth * abs(dk) * step
            better = cand < best
            best[better] = cand[better]; arg[better] = (np.arange(len(grid)) - dk)[better]
        D = best + C[i]; back[i] = arg
    k = int(np.argmin(D)); path = [k]
    for i in range(n - 1, 0, -1):
        k = back[i, k]; path.append(k)
    path = path[::-1]
    ps, cs, bl = [], [], []
    for i, k in enumerate(path):
        p = grid[k]
        if 0 < k < len(grid) - 1 and np.isfinite(C[i, k - 1:k + 2]).all():  # parabolic refinement
            c0, c1, c2 = C[i, k - 1], C[i, k], C[i, k + 1]
            den = c0 - 2 * c1 + c2
            if den > 0: p += 0.5 * (c0 - c2) / den * step
        ps.append(p); cs.append(C[i, k]); bl.append(Lbest[i, k])
    return np.array(ps), np.array(cs), np.array(bl)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("npz")
    ap.add_argument("--a", type=float, nargs=2, required=True)
    ap.add_argument("--b", type=float, nargs=2, required=True)
    ap.add_argument("--csv")
    a = ap.parse_args()
    d = np.load(a.npz)
    t, sc = d["t"], d["screen"]
    with np.errstate(all="ignore"):
        raw = np.nanmean(sc, axis=1)
    prof = np.array([normalise(r) for r in raw])
    W = prof.shape[1]

    def rest(r):
        idx = (t >= r[0]) & (t <= r[1])
        with np.errstate(all="ignore"):
            return np.nanmedian(prof[idx], axis=0)
    A, B = rest(a.a), rest(a.b)

    # gap: fit on frames clearly mid-switch (both Spaces visible), found with gap = 0 first
    p0, prev = [], 0.0
    for f in prof:
        q = best_p(f, A, B, 0, lo=max(-0.6, prev - 0.4), hi=min(1.1, prev + 0.4))[0]
        p0.append(q); prev = q
    p0 = np.array(p0)
    mid = np.nonzero((p0 > 0.25) & (p0 < 0.75))[0]
    gaps = list(range(0, 61, 2))
    if len(mid):
        tot = [sum(best_p(prof[i], A, B, g)[1] for i in mid[:: max(1, len(mid) // 8)]) for g in gaps]
        gap = gaps[int(np.argmin(tot))]
    else:
        gap = 0
    print("profile width %d px, gap between Spaces %d px (%.1f%% of the width)" % (W, gap, 100.0 * gap / W))

    ps, cs, blur = solve_path(prof, A, B, gap, t)
    hand = d["hand"]
    if a.csv:
        with open(a.csv, "w") as fh:
            fh.write("t_s,progress,match_cost,blur_px,hand_x_ref_px\n")
            for i in range(len(t)):
                fh.write("%.4f,%.5f,%.4f,%d,%s\n" % (t[i], ps[i], cs[i], blur[i], "" if not np.isfinite(hand[i]) else "%.1f" % hand[i]))
    for i in range(len(t)):
        bar = int(round((ps[i] + 1) * 30))
        print("%3d %6.3f %7.4f %5.2f %3d %s|" % (i, t[i], ps[i], cs[i], blur[i], " " * max(0, bar)))


if __name__ == "__main__":
    main()
