"""Make a synthetic screen recording of a Space slide with a known curve, to test measure_slide.py.

    python make_test_video.py OUT.mp4 bezier DURATION_S X1 Y1 X2 Y2
    python make_test_video.py OUT.mp4 spring P0 V0 RESPONSE_S DAMPING
    python make_test_video.py OUT.mp4 cancel P_MAX T_OUT_S RESPONSE_S DAMPING
"""
import math, random, subprocess, sys
sys.path.insert(0, __import__("os").path.dirname(__file__))
from measure_slide import bezier_progress, spring_progress

W, H, FPS = 640, 400, 60


def space(seed):
    rnd = random.Random(seed)
    img = [[0] * W for _ in range(H)]
    for _ in range(40):  # "windows": rectangles of different greys
        x0, y0 = rnd.randrange(W), rnd.randrange(H)
        w, h, g = rnd.randrange(40, 260), rnd.randrange(30, 200), rnd.randrange(20, 235)
        for y in range(y0, min(H, y0 + h)):
            row = img[y]
            for x in range(x0, min(W, x0 + w)):
                row[x] = g
    return img


def main():
    out, kind, *nums = sys.argv[1:]
    nums = [float(n) for n in nums]
    a, b = space(1), space(2)
    if kind == "bezier":
        dur, x1, y1, x2, y2 = nums
        curve = lambda t: bezier_progress(t / dur, x1, y1, x2, y2)
        total = dur + 0.3
    elif kind == "cancel":
        pmax, t_out, resp, zeta = nums  # ease out to pmax over t_out, then a spring back to 0
        def curve(t):
            if t < t_out: return pmax * math.sin(t / t_out * math.pi / 2)
            return spring_progress(t - t_out, pmax, 0.0, resp, zeta, 0.0)
        total = t_out + 4 * resp + 0.3
    else:
        p0, v0, resp, zeta = nums
        curve = lambda t: spring_progress(t, p0, v0, resp, zeta)
        total = 4 * resp + 0.3
    lead = 0.25  # still frames before the motion
    n = int((lead + total) * FPS)
    ff = subprocess.Popen(["ffmpeg", "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "gray", "-s", "%dx%d" % (W, H),
                           "-r", str(FPS), "-i", "-", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-crf", "20", out],
                          stdin=subprocess.PIPE)
    for i in range(n):
        t = i / FPS - lead
        p = 0.0 if t < 0 and kind == "bezier" else curve(max(t, 0.0))
        s = p * (W + 18)  # the strip [space a | 18 px gap | space b] moves by W + gap
        buf = bytearray(W * H)
        for y in range(H):
            if y < H * 0.06:  # fixed menu bar
                buf[y * W:(y + 1) * W] = bytes([200]) * W
                continue
            ra, rb = a[y], b[y]
            for x in range(W):
                xa = x + s
                if xa < W:
                    v = ra[int(xa)] if xa >= 0 else 0
                else:
                    xb = xa - W - 18  # 18 px dark gap between Spaces
                    v = 10 if xb < 0 else (rb[int(xb)] if xb < W else 0)
                buf[y * W + x] = v
        ff.stdin.write(bytes(buf))
    ff.stdin.close(); ff.wait()


if __name__ == "__main__":
    main()
