"""Turn a handheld phone video of a MacBook into a steady, screen-only view, frame by frame.

The phone moves, so every frame is registered to one reference frame with ORB features on the
keyboard and laptop body (rigid with the screen, unlike the screen's own content), and warped
into the reference frame's coordinates. Writes an .npz with, per frame:

* t          real timestamps (s)
* screen     the rectified screen rows used for measuring (grey, float32), NaN where the camera did not see it
* hand       mean x of skin-coloured pixels over the trackpad (reference pixels), NaN when no hand is found
* inliers    RANSAC inliers of the registration (a quality check)

Needs numpy and opencv-python-headless. Usage:
    python stabilize_phone_video.py VIDEO OUT.npz --ref-time 1.0 --screen X0 Y0 X1 Y1 --keyboard Y0 Y1 --trackpad X0 Y0 X1 Y1
Coordinates are in pixels of the frame scaled to --width (default 540), after the video's rotation.
"""
import argparse, json, re, subprocess
import numpy as np
import cv2


def probe_size(path):
    out = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries",
                          "stream=width,height:stream_side_data=rotation", "-of", "json", path],
                         capture_output=True, text=True, check=True).stdout
    st = json.loads(out)["streams"][0]
    w, h = st["width"], st["height"]
    rot = 0
    for sd in st.get("side_data_list", []):
        rot = int(sd.get("rotation", 0))
    if abs(rot) % 180 == 90:
        w, h = h, w
    return w, h


def frames(path, width):
    w0, h0 = probe_size(path)
    height = int(round(h0 * width / w0 / 2) * 2)
    cmd = ["ffmpeg", "-v", "info", "-hide_banner", "-i", path, "-vf", "scale=%d:%d,showinfo" % (width, height),
           "-fps_mode", "passthrough", "-pix_fmt", "bgr24", "-f", "rawvideo", "-"]
    import tempfile, os
    logf = tempfile.NamedTemporaryFile(delete=False, suffix=".log")
    p = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=logf)  # a file, so a full pipe cannot block ffmpeg
    size = width * height * 3
    raw_frames = []
    while True:
        buf = p.stdout.read(size)
        if len(buf) < size:
            break
        raw_frames.append(np.frombuffer(buf, np.uint8).reshape(height, width, 3))
    p.wait(); logf.close()
    with open(logf.name, encoding="utf-8", errors="replace") as fh:
        err = fh.read()
    os.unlink(logf.name)
    stamps = [float(m) for m in re.findall(r"pts_time:\s*([-0-9.e]+)", err)]
    return raw_frames, stamps


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("video"); ap.add_argument("out")
    ap.add_argument("--width", type=int, default=540)
    ap.add_argument("--ref-time", type=float, default=1.0)
    ap.add_argument("--screen", type=int, nargs=4, required=True, metavar=("X0", "Y0", "X1", "Y1"))
    ap.add_argument("--keyboard", type=int, nargs=2, required=True, metavar=("Y0", "Y1"))
    ap.add_argument("--trackpad", type=int, nargs=4, required=True, metavar=("X0", "Y0", "X1", "Y1"))
    a = ap.parse_args()

    fr, ts = frames(a.video, a.width)
    ts = ts[:len(fr)]
    ri = int(np.argmin([abs(t - a.ref_time) for t in ts]))
    ref = cv2.cvtColor(fr[ri], cv2.COLOR_BGR2GRAY)
    H, W = ref.shape
    orb = cv2.ORB_create(4000)
    mask = np.zeros_like(ref); mask[a.keyboard[0]:a.keyboard[1], :] = 255
    kr, dr = orb.detectAndCompute(ref, mask)
    bf = cv2.BFMatcher(cv2.NORM_HAMMING, crossCheck=True)

    sx0, sy0, sx1, sy1 = a.screen
    tx0, ty0, tx1, ty1 = a.trackpad
    screens, hands, inl = [], [], []
    ones = np.full((H, W), 255, np.uint8)
    for i, f in enumerate(fr):
        g = cv2.cvtColor(f, cv2.COLOR_BGR2GRAY)
        # search the keyboard band with some margin, since the phone moves
        m = np.zeros_like(g); m[max(0, a.keyboard[0] - 120):min(H, a.keyboard[1] + 120), :] = 255
        kf, df = orb.detectAndCompute(g, m)
        Hm, ninl = None, 0
        if df is not None and len(kf) > 20:
            ms = sorted(bf.match(df, dr), key=lambda x: x.distance)[:800]
            if len(ms) >= 12:
                src = np.float32([kf[x.queryIdx].pt for x in ms]); dst = np.float32([kr[x.trainIdx].pt for x in ms])
                Hm, inmask = cv2.findHomography(src, dst, cv2.RANSAC, 2.0)
                ninl = int(inmask.sum()) if inmask is not None else 0
        if Hm is None:
            screens.append(np.full((sy1 - sy0, sx1 - sx0), np.nan, np.float32)); hands.append(np.nan); inl.append(0)
            continue
        warped = cv2.warpPerspective(g, Hm, (W, H), flags=cv2.INTER_LINEAR)
        valid = cv2.warpPerspective(ones, Hm, (W, H), flags=cv2.INTER_NEAREST)
        s = warped[sy0:sy1, sx0:sx1].astype(np.float32)
        s[valid[sy0:sy1, sx0:sx1] < 255] = np.nan
        screens.append(s)
        # hand: skin-coloured pixels on the trackpad, in reference coordinates
        wc = cv2.warpPerspective(f, Hm, (W, H))
        pad = wc[ty0:ty1, tx0:tx1]
        ycc = cv2.cvtColor(pad, cv2.COLOR_BGR2YCrCb)
        skin = (ycc[..., 1] > 140) & (ycc[..., 1] < 180) & (ycc[..., 2] > 85) & (ycc[..., 2] < 130)
        cols = np.nonzero(skin.sum(axis=0) > 3)[0]
        hands.append(float(tx0 + np.median(np.nonzero(skin)[1])) if skin.sum() > 200 else np.nan)
        inl.append(ninl)
    np.savez_compressed(a.out, t=np.array(ts, np.float64), screen=np.stack(screens), hand=np.array(hands),
                        inliers=np.array(inl), ref_index=ri)
    print("frames %d, reference %d (t=%.3f), median inliers %d, min %d"
          % (len(fr), ri, ts[ri], int(np.median(inl)), int(np.min(inl))))


if __name__ == "__main__":
    main()
