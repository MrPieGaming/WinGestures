// Throwaway research experiment for docs/research/macos-space-swipe.md. Runs on GitHub Actions only:
// it creates a virtual desktop and switches desktops, which must never happen on the user's PC.
//
// Questions it settles:
//  1. Does a DWM thumbnail (DwmRegisterThumbnail) of a window on ANOTHER virtual desktop (cloaked)
//     update live, or show a frozen frame? For a plain Win32 (GDI) window and for Edge.
//  2. Does Edge (Chromium) stop rendering while its window is on another desktop, and how fast does
//     it resume after the switch?
//  3. Does a WS_EX_TOOLWINDOW topmost overlay stay visible across a desktop switch (not cloaked)?
//  4. Cost of DwmRegisterThumbnail / DwmUpdateThumbnailProperties, per call and per frame.
//  5. How long the non-animated internal SwitchDesktop takes.
//  6. PrintWindow(PW_RENDERFULLCONTENT) of a cloaked window, as a snapshot fallback.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ExperimentSlide
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length >= 4 && args[0] == "animator")
            {
                Application.EnableVisualStyles();
                Application.Run(new AnimatorForm(args[1], int.Parse(args[2]), int.Parse(args[3])));
                return 0;
            }
            bool dcomp = args.Length >= 1 && args[0] == "dcomp";
            string outDir = dcomp ? args[1] : args.Length >= 1 ? args[0] : Path.Combine(Path.GetTempPath(), "wgx-out");
            Directory.CreateDirectory(outDir);
            Experiment.LogFile = Path.Combine(outDir, dcomp ? "progress-dcomp.txt" : "progress.txt");
            try
            {
                return dcomp ? new Experiment(outDir).RunDComp() : new Experiment(outDir).Run();
            }
            catch (Exception ex)
            {
                Experiment.Log("FATAL " + ex);
                return 1;
            }
            finally
            {
                File.WriteAllText(Path.Combine(outDir, dcomp ? "log-dcomp.txt" : "log.txt"), Experiment.LogText.ToString());
            }
        }
    }

    /// <summary>A plain GDI window that repaints a changing colour and counter every 33 ms.</summary>
    internal sealed class AnimatorForm : Form
    {
        private readonly string _name;
        private int _n;
        public AnimatorForm(string name, int x, int y)
        {
            _name = name;
            Text = "WGX-" + name;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(x, y);
            Size = new Size(320, 240);
            DoubleBuffered = true;
            var t = new System.Windows.Forms.Timer { Interval = 33 };
            t.Tick += (s, e) =>
            {
                _n++;
                Invalidate();
                if (_n % 5 == 0)
                {
                    try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "wgx-" + _name + ".txt"), _n.ToString()); } catch { }
                }
            };
            t.Start();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            int hue = (_n * 7) % 360;
            using (var b = new SolidBrush(FromHue(hue))) e.Graphics.FillRectangle(b, ClientRectangle);
            using (var f = new Font("Arial", 48, FontStyle.Bold)) e.Graphics.DrawString(_name + " " + _n, f, Brushes.Black, 8, 40);
        }
        private static Color FromHue(int h)
        {
            double x = (1 - Math.Abs((h / 60.0) % 2 - 1)) * 255;
            int c = 255, xi = (int)x;
            switch (h / 60)
            {
                case 0: return Color.FromArgb(c, xi, 0);
                case 1: return Color.FromArgb(xi, c, 0);
                case 2: return Color.FromArgb(0, c, xi);
                case 3: return Color.FromArgb(0, xi, c);
                case 4: return Color.FromArgb(xi, 0, c);
                default: return Color.FromArgb(c, 0, xi);
            }
        }
    }

    /// <summary>The overlay stand-in: topmost, borderless, tool window, never activated.</summary>
    internal sealed class HostForm : Form
    {
        private readonly bool _noRedirection;
        public HostForm(Rectangle r, bool noRedirection = false)
        {
            _noRedirection = noRedirection;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = r;
            BackColor = Color.FromArgb(40, 40, 40);
            TopMost = true;
            ShowInTaskbar = false;
            Text = "WGX-HOST";
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/ | 0x8 /*TOPMOST*/;
                if (_noRedirection) cp.ExStyle |= 0x00200000 /*NOREDIRECTIONBITMAP*/;
                return cp;
            }
        }
    }

    internal sealed class Experiment
    {
        public static readonly StringBuilder LogText = new StringBuilder();
        public static string LogFile;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        public static void Log(string s)
        {
            string line = "[" + Clock.ElapsedMilliseconds.ToString().PadLeft(6) + " ms] " + s;
            Console.WriteLine(line);
            LogText.AppendLine(line);
            if (LogFile != null) try { File.AppendAllText(LogFile, line + Environment.NewLine); } catch { }
        }

        private readonly string _out;
        private readonly List<Process> _procs = new List<Process>();
        private readonly Vd _vd = new Vd();

        public Experiment(string outDir) { _out = outDir; }

        private sealed class Slot
        {
            public string Name;
            public IntPtr Source;
            public Rectangle Dest;   // in host client coordinates
            public IntPtr Thumb;
        }

        public int Run()
        {
            LogEnvironment();
            string problem;
            if (!_vd.Init(out problem)) { Log("internal desktop API unavailable: " + problem); return 1; }
            Guid first = _vd.CurrentId();
            Log("desktops: " + _vd.Count() + ", current " + first);

            // ---- Desktop 2: start the windows that will live there.
            Chord(VK_LWIN, VK_CONTROL, (byte)'D');
            if (!WaitUntil(() => _vd.CurrentId() != first, 5000)) { Log("Win+Ctrl+D did not create/switch to a desktop"); return 1; }
            Guid second = _vd.CurrentId();
            Log("on new desktop " + second + " (count " + _vd.Count() + ")");
            Pump(1500);

            StartAnimator("B", 40, 40);
            string edge = FindEdge();
            if (edge != null)
            {
                Log("Edge: " + FileVersionInfo.GetVersionInfo(edge).FileVersion);
                StartEdge(edge, "EDGE1", 380, 40, "");
                // Round 3: EDGE2 gets no flags, only the CHROME_HEADLESS environment variable (see StartEdge).
                StartEdge(edge, "EDGE2", 40, 320, "");
            }
            else Log("Edge not found");
            Pump(9000);
            IntPtr hB = FindTitle("WGX-B"), hE1 = FindTitle("WGX-EDGE1"), hE2 = FindTitle("WGX-EDGE2");
            Log("found B=" + hB + " EDGE1=" + hE1 + " EDGE2=" + hE2 + " (titles: " + Title(hE1) + " | " + Title(hE2) + ")");

            // ---- Back to desktop 1.
            Chord(VK_LWIN, VK_CONTROL, VK_LEFT);
            if (!WaitUntil(() => _vd.CurrentId() == first, 5000)) { Log("Win+Ctrl+Left did not return"); return 1; }
            Log("back on first desktop");
            StartAnimator("A", 380, 320);
            Pump(2500);
            IntPtr hA = FindTitle("WGX-A");
            Log("found A=" + hA);

            var normal = new Form { Text = "WGX-NORMAL", StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(700, 300, 200, 150) };
            normal.Show();
            Pump(500);

            foreach (var w in new[] { Tuple.Create("A", hA), Tuple.Create("B", hB), Tuple.Create("EDGE1", hE1), Tuple.Create("EDGE2", hE2) })
                Log("  " + w.Item1 + ": cloaked=" + Cloaked(w.Item2) + " onCurrentDesktop=" + OnCurrent(w.Item2));

            // ---- The overlay with live thumbnails.
            var screen = Screen.PrimaryScreen.Bounds;
            var hostRect = new Rectangle(screen.X, screen.Y, Math.Min(screen.Width, 1000), Math.Min(screen.Height - 40, 700));
            var host = new HostForm(hostRect);
            host.Show();
            Pump(600);
            Log("host " + hostRect + " cloaked=" + Cloaked(host.Handle) + " onCurrentDesktop=" + OnCurrent(host.Handle));

            int w2 = hostRect.Width / 2 - 10, h2 = hostRect.Height / 2 - 10;
            var slots = new List<Slot>
            {
                new Slot { Name = "A(current desktop)", Source = hA, Dest = new Rectangle(0, 0, w2, h2) },
                new Slot { Name = "B(other desktop)", Source = hB, Dest = new Rectangle(w2 + 20, 0, w2, h2) },
                new Slot { Name = "EDGE1(other desktop)", Source = hE1, Dest = new Rectangle(0, h2 + 20, w2, h2) },
                new Slot { Name = "EDGE2(other, CHROME_HEADLESS=1)", Source = hE2, Dest = new Rectangle(w2 + 20, h2 + 20, w2, h2) },
            };
            var sw = new Stopwatch();
            foreach (var s in slots)
            {
                if (s.Source == IntPtr.Zero) continue;
                sw.Restart();
                int hr = DwmRegisterThumbnail(host.Handle, s.Source, out s.Thumb);
                double reg = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                int hr2 = SetThumb(s.Thumb, s.Dest, true);
                double upd = sw.Elapsed.TotalMilliseconds;
                SIZE size;
                DwmQueryThumbnailSourceSize(s.Thumb, out size);
                Log("  thumb " + s.Name + ": register hr=0x" + hr.ToString("X8") + " " + reg.ToString("F3") + " ms, update hr=0x" + hr2.ToString("X8") + " " + upd.ToString("F3") + " ms, source size " + size.cx + "x" + size.cy);
            }
            sw.Restart();
            DwmFlush();
            Log("  first DwmFlush after setup: " + sw.Elapsed.TotalMilliseconds.ToString("F2") + " ms");
            Pump(500);

            Liveness("desktop1", host, slots, "A", "B");

            // ---- PrintWindow of a cloaked window (snapshot fallback).
            foreach (var w in new[] { Tuple.Create("B", hB), Tuple.Create("EDGE1", hE1) })
            {
                if (w.Item2 == IntPtr.Zero) continue;
                RECT r; GetWindowRect(w.Item2, out r);
                using (var bmp = new Bitmap(Math.Max(1, r.Right - r.Left), Math.Max(1, r.Bottom - r.Top)))
                {
                    bool ok;
                    sw.Restart();
                    using (var g = Graphics.FromImage(bmp))
                    {
                        IntPtr dc = g.GetHdc();
                        ok = PrintWindow(w.Item2, dc, 2 /*PW_RENDERFULLCONTENT*/);
                        g.ReleaseHdc(dc);
                    }
                    Log("  PrintWindow(PW_RENDERFULLCONTENT) " + w.Item1 + " (cloaked): ok=" + ok + " " + sw.Elapsed.TotalMilliseconds.ToString("F1") + " ms, distinct colours sampled=" + DistinctColours(bmp));
                    bmp.Save(Path.Combine(_out, "printwindow-" + w.Item1 + ".png"), ImageFormat.Png);
                }
            }

            // ---- Per-frame cost of moving thumbnails.
            MoveCost(host, slots.Where(s => s.Thumb != IntPtr.Zero).ToList(), 120, "4 thumbnails");
            var extra = new List<Slot>();
            if (hA != IntPtr.Zero)
            {
                for (int i = 0; i < 28; i++)
                {
                    var s = new Slot { Name = "extra" + i, Source = i % 2 == 0 ? hA : (hB != IntPtr.Zero ? hB : hA), Dest = new Rectangle((i % 7) * 140, 100 + (i / 7) * 120, 130, 100) };
                    DwmRegisterThumbnail(host.Handle, s.Source, out s.Thumb);
                    SetThumb(s.Thumb, s.Dest, true);
                    extra.Add(s);
                }
                MoveCost(host, slots.Where(s => s.Thumb != IntPtr.Zero).Concat(extra).ToList(), 120, "32 thumbnails");
                foreach (var s in extra) DwmUnregisterThumbnail(s.Thumb);
            }
            foreach (var s in slots) if (s.Thumb != IntPtr.Zero) SetThumb(s.Thumb, s.Dest, true);
            Pump(300);

            // ---- Commit with the non-animated internal switch while the overlay is up.
            Bitmap before = Capture(hostRect);
            sw.Restart();
            int shr = _vd.SwitchTo(second, false);
            double callMs = sw.Elapsed.TotalMilliseconds;
            bool landed = WaitUntil(() => _vd.CurrentId() == second, 2000);
            Log("SwitchDesktop (slot 9, no animation) -> desktop 2: hr=0x" + shr.ToString("X8") + ", call " + callMs.ToString("F1") + " ms, landed=" + landed + " after " + sw.Elapsed.TotalMilliseconds.ToString("F1") + " ms");
            Timeline(hostRect, slots, before, 900);
            Log("host after switch: cloaked=" + Cloaked(host.Handle) + " onCurrentDesktop=" + OnCurrent(host.Handle) + "; WGX-NORMAL cloaked=" + Cloaked(normal.Handle));
            foreach (var w in new[] { Tuple.Create("A", hA), Tuple.Create("B", hB), Tuple.Create("EDGE1", hE1), Tuple.Create("EDGE2", hE2) })
                Log("  " + w.Item1 + ": cloaked=" + Cloaked(w.Item2));
            Liveness("desktop2", host, slots, "A", "B");

            // ---- Back, with the animated call (animations are off on CI, so only its duration is meaningful).
            sw.Restart();
            int ahr = _vd.SwitchTo(first, true);
            Log("SwitchDesktopWithAnimation (slot 22) -> desktop 1: hr=0x" + ahr.ToString("X8") + ", call " + sw.Elapsed.TotalMilliseconds.ToString("F1") + " ms, landed=" + WaitUntil(() => _vd.CurrentId() == first, 2000));
            Pump(800);

            // ---- Exclude the overlay from capture.
            Bitmap shown = Capture(hostRect);
            bool affinity = SetWindowDisplayAffinity(host.Handle, 0x11 /*WDA_EXCLUDEFROMCAPTURE*/);
            Pump(300);
            Bitmap excluded = Capture(hostRect);
            Log("WDA_EXCLUDEFROMCAPTURE set=" + affinity + ", capture changed fraction=" + Diff(shown, excluded, new Rectangle(0, 0, hostRect.Width, hostRect.Height)).ToString("F3") + " (1.0 = overlay invisible to capture)");
            excluded.Save(Path.Combine(_out, "excluded-from-capture.png"), ImageFormat.Png);

            foreach (var s in slots) if (s.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(s.Thumb);
            host.Close();
            normal.Close();
            foreach (var p in _procs) { try { if (!p.HasExited) p.Kill(); } catch { } }
            Log("done");
            return 0;
        }

        private void LogEnvironment()
        {
            var k = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            Log("Windows " + Registry.GetValue(k, "ProductName", "") + " build " + Registry.GetValue(k, "CurrentBuild", "") + "." + Registry.GetValue(k, "UBR", ""));
            int anim = 0;
            SystemParametersInfo(0x1042 /*SPI_GETCLIENTAREAANIMATION*/, 0, ref anim, 0);
            Log("client-area animations: " + anim);
            foreach (var s in Screen.AllScreens) Log("screen " + s.DeviceName + " " + s.Bounds + (s.Primary ? " primary" : ""));
            DWM_TIMING_INFO ti = new DWM_TIMING_INFO { cbSize = Marshal.SizeOf(typeof(DWM_TIMING_INFO)) };
            if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref ti) == 0)
                Log("DWM refresh " + ti.rateRefresh.uiNumerator + "/" + ti.rateRefresh.uiDenominator + " Hz");
        }

        // Sample the host twice, a second apart, and report which thumbnails changed.
        private void Liveness(string label, Form host, List<Slot> slots, params string[] counters)
        {
            var r = host.Bounds;
            string c0 = Counters(counters);
            Bitmap a = Capture(r);
            Pump(1000);
            string c1 = Counters(counters);
            Bitmap b = Capture(r);
            Pump(1000);
            Bitmap c = Capture(r);
            a.Save(Path.Combine(_out, label + "-t0.png"), ImageFormat.Png);
            c.Save(Path.Combine(_out, label + "-t2.png"), ImageFormat.Png);
            Log("liveness on " + label + " (fraction of thumbnail pixels changed over 1 s; app counters " + c0 + " -> " + c1 + "):");
            foreach (var s in slots)
            {
                if (s.Thumb == IntPtr.Zero) continue;
                Log("  " + s.Name.PadRight(30) + " t0->t1 " + Diff(a, b, s.Dest).ToString("F3") + "   t1->t2 " + Diff(b, c, s.Dest).ToString("F3") + "   colours " + DistinctColours(b, s.Dest) + "   cloaked=" + Cloaked(s.Source));
            }
        }

        // After a switch: when does each thumbnail first change?
        private void Timeline(Rectangle hostRect, List<Slot> slots, Bitmap before, int ms)
        {
            var sw = Stopwatch.StartNew();
            var first = new Dictionary<string, double>();
            Bitmap prev = before;
            int samples = 0;
            while (sw.ElapsedMilliseconds < ms)
            {
                Bitmap now = Capture(hostRect);
                samples++;
                foreach (var s in slots)
                {
                    if (s.Thumb == IntPtr.Zero || first.ContainsKey(s.Name)) continue;
                    if (Diff(prev, now, s.Dest) > 0.02) first[s.Name] = sw.Elapsed.TotalMilliseconds;
                }
                if (samples == 1) now.Save(Path.Combine(_out, "after-switch-first-sample.png"), ImageFormat.Png);
                prev = now;
                DwmFlush();
            }
            Log("after the switch (" + samples + " samples in " + ms + " ms), first visible change per thumbnail:");
            foreach (var s in slots)
                if (s.Thumb != IntPtr.Zero)
                    Log("  " + s.Name.PadRight(30) + (first.ContainsKey(s.Name) ? first[s.Name].ToString("F0") + " ms" : "no change"));
        }

        private void MoveCost(Form host, List<Slot> slots, int frames, string label)
        {
            var call = new Stopwatch();
            var frame = Stopwatch.StartNew();
            var intervals = new List<double>();
            double last = 0;
            for (int f = 0; f < frames; f++)
            {
                int dx = (int)(Math.Sin(f / 10.0) * 60);
                call.Start();
                foreach (var s in slots) SetThumb(s.Thumb, new Rectangle(s.Dest.X + dx, s.Dest.Y, s.Dest.Width, s.Dest.Height), true);
                call.Stop();
                DwmFlush();
                double t = frame.Elapsed.TotalMilliseconds;
                intervals.Add(t - last);
                last = t;
            }
            intervals.Sort();
            Log("move " + label + " for " + frames + " frames: DwmUpdateThumbnailProperties total " + call.Elapsed.TotalMilliseconds.ToString("F1") + " ms = "
                + (call.Elapsed.TotalMilliseconds * 1000 / (frames * slots.Count)).ToString("F1") + " us per call, "
                + (call.Elapsed.TotalMilliseconds / frames).ToString("F3") + " ms per frame; frame interval median "
                + intervals[intervals.Count / 2].ToString("F2") + " ms, p95 " + intervals[intervals.Count * 95 / 100].ToString("F2") + " ms");
        }

        private static string Counters(string[] names)
        {
            var sb = new StringBuilder();
            foreach (var n in names)
            {
                string v = "?";
                try { v = File.ReadAllText(Path.Combine(Path.GetTempPath(), "wgx-" + n + ".txt")); } catch { }
                sb.Append(n).Append('=').Append(v).Append(' ');
            }
            return sb.ToString().Trim();
        }

        private void StartAnimator(string name, int x, int y)
        {
            var p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "animator " + name + " " + x + " " + y) { UseShellExecute = false });
            _procs.Add(p);
        }

        private static string FindEdge()
        {
            foreach (var p in new[] { @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Microsoft\Edge\Application\msedge.exe" })
                if (File.Exists(p)) return p;
            return null;
        }

        private void StartEdge(string exe, string name, int x, int y, string extra)
        {
            string page = Path.Combine(Path.GetTempPath(), "wgx-" + name + ".html");
            File.WriteAllText(page, "<!doctype html><title>WGX-" + name + "</title><body style='margin:0'><div id=c style='font:bold 64px sans-serif;padding:20px'></div><script>"
                + "let n=0;function f(t){n++;document.body.style.background='hsl('+(t/8%360)+',80%,55%)';c.textContent='" + name + " '+n;requestAnimationFrame(f)}requestAnimationFrame(f)</script>");
            string profile = Path.Combine(Path.GetTempPath(), "wgx-profile-" + name);
            string args = "--user-data-dir=\"" + profile + "\" --no-first-run --no-default-browser-check --disable-sync --new-window --window-position=" + x + "," + y
                + " --window-size=320,240 " + extra + " \"file:///" + page.Replace('\\', '/') + "\"";
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false };
            if (name == "EDGE2") psi.EnvironmentVariables["CHROME_HEADLESS"] = "1";
            _procs.Add(Process.Start(psi));
        }

        // ---- Helpers

        private static void Pump(int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(5); }
        }

        private static bool WaitUntil(Func<bool> cond, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { if (cond()) return true; Application.DoEvents(); Thread.Sleep(5); }
            return cond();
        }

        private static Bitmap Capture(Rectangle r)
        {
            var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size, CopyPixelOperation.SourceCopy);
            return bmp;
        }

        private static double Diff(Bitmap a, Bitmap b, Rectangle r)
        {
            int changed = 0, total = 0;
            for (int y = r.Top + 2; y < r.Bottom - 2 && y < a.Height; y += 4)
                for (int x = r.Left + 2; x < r.Right - 2 && x < a.Width; x += 4)
                {
                    Color p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                    total++;
                    if (Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) > 30) changed++;
                }
            return total == 0 ? 0 : (double)changed / total;
        }

        private static int DistinctColours(Bitmap b) { return DistinctColours(b, new Rectangle(0, 0, b.Width, b.Height)); }
        private static int DistinctColours(Bitmap b, Rectangle r)
        {
            var set = new HashSet<int>();
            for (int y = r.Top; y < r.Bottom && y < b.Height; y += 7)
                for (int x = r.Left; x < r.Right && x < b.Width; x += 7)
                    set.Add(b.GetPixel(x, y).ToArgb() & 0xF0F0F0);
            return set.Count;
        }

        private static int SetThumb(IntPtr thumb, Rectangle dest, bool visible)
        {
            var p = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = 0x1 /*RECTDESTINATION*/ | 0x8 /*VISIBLE*/ | 0x10 /*SOURCECLIENTAREAONLY*/,
                rcDestination = new RECT { Left = dest.Left, Top = dest.Top, Right = dest.Right, Bottom = dest.Bottom },
                fVisible = visible,
                fSourceClientAreaOnly = false,
            };
            return DwmUpdateThumbnailProperties(thumb, ref p);
        }

        private static string Cloaked(IntPtr h)
        {
            if (h == IntPtr.Zero) return "n/a";
            int v;
            int hr = DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out v, 4);
            return hr == 0 ? v.ToString() : "hr0x" + hr.ToString("X8");
        }

        private static string OnCurrent(IntPtr h)
        {
            if (h == IntPtr.Zero) return "n/a";
            try
            {
                var m = (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")));
                bool on;
                int hr = m.IsWindowOnCurrentVirtualDesktop(h, out on);
                return hr == 0 ? on.ToString() : "hr0x" + hr.ToString("X8");
            }
            catch (Exception ex) { return ex.GetType().Name; }
        }

        private static string Title(IntPtr h)
        {
            if (h == IntPtr.Zero) return "";
            var sb = new StringBuilder(256);
            GetWindowText(h, sb, 256);
            return sb.ToString();
        }

        private static IntPtr FindTitle(string part)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (IsWindowVisible(h) && Title(h).StartsWith(part)) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private const byte VK_LWIN = 0x5B, VK_CONTROL = 0x11, VK_LEFT = 0x25, VK_RIGHT = 0x27;
        private static void Chord(byte a, byte b, byte c)
        {
            keybd_event(a, 0, a == VK_LWIN ? 1u : 0u, UIntPtr.Zero);
            keybd_event(b, 0, 0, UIntPtr.Zero);
            keybd_event(c, 0, c == VK_LEFT || c == VK_RIGHT ? 1u : 0u, UIntPtr.Zero);
            Thread.Sleep(30);
            keybd_event(c, 0, (c == VK_LEFT || c == VK_RIGHT ? 1u : 0u) | 2u, UIntPtr.Zero);
            keybd_event(b, 0, 2u, UIntPtr.Zero);
            keybd_event(a, 0, (a == VK_LWIN ? 1u : 0u) | 2u, UIntPtr.Zero);
        }

        // ================= DirectComposition shared thumbnail visuals (undocumented dwmapi #147) =================

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DcNoArg(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DcOutPtr(IntPtr self, out IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DcTarget(IntPtr self, IntPtr hwnd, int topmost, out IntPtr target);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DcPtr(IntPtr self, IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DcFloat(IntPtr self, float f);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DcAddVisual(IntPtr self, IntPtr visual, int insertAbove, IntPtr reference);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SharedThumbFn(IntPtr dest, IntPtr src, uint flags, ref DWM_THUMBNAIL_PROPERTIES props, IntPtr dcompDevice, out IntPtr visual, out IntPtr thumb);

        private static T VSlot<T>(IntPtr obj, int slot) where T : class
        {
            IntPtr vt = Marshal.ReadIntPtr(obj);
            return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, slot * IntPtr.Size), typeof(T)) as T;
        }

        public int RunDComp()
        {
            LogEnvironment();
            string problem;
            if (!_vd.Init(out problem)) { Log("internal desktop API unavailable: " + problem); return 1; }
            Guid first = _vd.CurrentId();
            Log("desktops: " + _vd.Count());
            Chord(VK_LWIN, VK_CONTROL, VK_RIGHT);
            if (!WaitUntil(() => _vd.CurrentId() != first, 5000)) { Log("could not go to the right-hand desktop"); return 1; }
            Pump(1000);
            StartAnimator("D", 40, 40);
            Pump(2500);
            IntPtr hD = FindTitle("WGX-D");
            Chord(VK_LWIN, VK_CONTROL, VK_LEFT);
            if (!WaitUntil(() => _vd.CurrentId() == first, 5000)) { Log("could not come back"); return 1; }
            Pump(1000);
            StartAnimator("C", 40, 420);
            Pump(2500);
            IntPtr hC = FindTitle("WGX-C");
            Log("C=" + hC + " cloaked=" + Cloaked(hC) + ", D=" + hD + " cloaked=" + Cloaked(hD));

            var rect = new Rectangle(0, 0, 1000, 700);
            var host = new HostForm(rect, true);
            host.Show();
            Pump(500);

            IntPtr d3d;
            int hr = D3D11CreateDevice(IntPtr.Zero, 1 /*HARDWARE*/, IntPtr.Zero, 0x20 /*BGRA*/, IntPtr.Zero, 0, 7, out d3d, IntPtr.Zero, IntPtr.Zero);
            if (hr != 0) hr = D3D11CreateDevice(IntPtr.Zero, 5 /*WARP*/, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out d3d, IntPtr.Zero, IntPtr.Zero);
            Log("D3D11CreateDevice hr=0x" + hr.ToString("X8"));
            Guid iidDxgi = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"), iidDesk = new Guid("5f4633fe-1e08-4cb8-8c75-ce24333f5602");
            IntPtr dxgi, dev, target, root;
            Marshal.QueryInterface(d3d, ref iidDxgi, out dxgi);
            hr = DCompositionCreateDevice3(dxgi, ref iidDesk, out dev);
            Log("DCompositionCreateDevice3 hr=0x" + hr.ToString("X8"));
            hr = VSlot<DcTarget>(dev, 24)(dev, host.Handle, 1, out target);
            Log("CreateTargetForHwnd hr=0x" + hr.ToString("X8"));
            hr = VSlot<DcOutPtr>(dev, 6)(dev, out root);
            hr |= VSlot<DcPtr>(target, 3)(target, root);
            Log("CreateVisual+SetRoot hr=0x" + hr.ToString("X8"));

            IntPtr fn = GetProcAddress(LoadLibrary("dwmapi.dll"), (IntPtr)147);
            Log("dwmapi ordinal 147 = " + fn);
            if (fn == IntPtr.Zero) return 1;
            var create = (SharedThumbFn)Marshal.GetDelegateForFunctionPointer(fn, typeof(SharedThumbFn));
            // D (other desktop) first, then C (current), then C again, then D again with flags 1 and 2.
            var dests = new[] { new Rectangle(510, 0, 490, 340), new Rectangle(0, 0, 490, 340), new Rectangle(0, 350, 490, 340), new Rectangle(510, 350, 240, 170), new Rectangle(760, 350, 240, 170) };
            var srcs = new[] { hD, hC, hC, hD, hD };
            var flagsList = new uint[] { 0, 0, 0, 1, 2 };
            var thumbs = new IntPtr[5];
            for (int i = 0; i < srcs.Length; i++)
            {
                if (srcs[i] == IntPtr.Zero) continue;
                var p = new DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = 0x1 | 0x4 | 0x8 | 0x10,
                    rcDestination = new RECT { Left = dests[i].Left, Top = dests[i].Top, Right = dests[i].Right, Bottom = dests[i].Bottom },
                    opacity = 255,
                    fVisible = true,
                    fSourceClientAreaOnly = false,
                };
                IntPtr visual = IntPtr.Zero;
                var sw0 = Stopwatch.StartNew();
                hr = create(host.Handle, srcs[i], flagsList[i], ref p, dev, out visual, out thumbs[i]);
                Log("DwmpCreateSharedThumbnailVisual(#" + i + " " + (srcs[i] == hC ? "C current" : "D other desktop") + ", flags " + flagsList[i] + ", cloaked=" + Cloaked(srcs[i]) + ") hr=0x" + hr.ToString("X8") + " in " + sw0.Elapsed.TotalMilliseconds.ToString("F2") + " ms, visual=" + visual);
                if (hr == 0 && visual != IntPtr.Zero)
                {
                    int ahr = VSlot<DcAddVisual>(root, 16)(root, visual, 0, IntPtr.Zero);
                    Log("  AddVisual hr=0x" + ahr.ToString("X8"));
                }
            }
            hr = VSlot<DcNoArg>(dev, 3)(dev);
            Log("Commit hr=0x" + hr.ToString("X8"));
            Pump(800);

            Bitmap a = Capture(rect);
            Pump(1000);
            Bitmap b = Capture(rect);
            a.Save(Path.Combine(_out, "dcomp-t0.png"), ImageFormat.Png);
            b.Save(Path.Combine(_out, "dcomp-t1.png"), ImageFormat.Png);
            for (int i = 0; i < dests.Length; i++)
                Log("dcomp liveness #" + i + " (" + (srcs[i] == hC ? "C current" : "D other desktop") + "): changed " + Diff(a, b, dests[i]).ToString("F3") + ", colours " + DistinctColours(b, dests[i]));

            // Move the whole tree: one property and one Commit per frame, however many thumbnails.
            var call = new Stopwatch();
            var frame = Stopwatch.StartNew();
            var intervals = new List<double>();
            double last = 0;
            for (int f = 0; f < 120; f++)
            {
                call.Start();
                VSlot<DcFloat>(root, 4)(root, (float)(Math.Sin(f / 10.0) * 200));
                VSlot<DcNoArg>(dev, 3)(dev);
                call.Stop();
                DwmFlush();
                double t = frame.Elapsed.TotalMilliseconds;
                intervals.Add(t - last);
                last = t;
            }
            intervals.Sort();
            Log("dcomp move root 120 frames: SetOffsetX+Commit " + (call.Elapsed.TotalMilliseconds * 1000 / 120).ToString("F1") + " us per frame; frame interval median "
                + intervals[60].ToString("F2") + " ms, p95 " + intervals[114].ToString("F2") + " ms");
            VSlot<DcFloat>(root, 4)(root, 250f);
            VSlot<DcNoArg>(dev, 3)(dev);
            Pump(400);
            Bitmap moved = Capture(rect);
            moved.Save(Path.Combine(_out, "dcomp-moved-250.png"), ImageFormat.Png);
            Log("after SetOffsetX(250): region 0..250 now background? changed " + Diff(b, moved, new Rectangle(0, 0, 240, 700)).ToString("F3"));

            host.Close();
            foreach (var pr in _procs) { try { if (!pr.HasExited) pr.Kill(); } catch { } }
            Log("dcomp done");
            return 0;
        }

        [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint nLevels, uint sdk, out IntPtr device, IntPtr level, IntPtr context);
        [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice3(IntPtr renderingDevice, ref Guid iid, out IntPtr device);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibrary(string name);
        [DllImport("kernel32.dll")] private static extern IntPtr GetProcAddress(IntPtr module, IntPtr ordinal);

        // ---- P/Invoke

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)]
        private struct DWM_THUMBNAIL_PROPERTIES
        {
            public int dwFlags;
            public RECT rcDestination;
            public RECT rcSource;
            public byte opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
        }
        [StructLayout(LayoutKind.Sequential)] private struct UNSIGNED_RATIO { public uint uiNumerator, uiDenominator; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct DWM_TIMING_INFO
        {
            public int cbSize;
            public UNSIGNED_RATIO rateRefresh;
            public ulong qpcRefreshPeriod;
            public UNSIGNED_RATIO rateCompose;
            public ulong qpcVBlank, cRefresh;
            public uint cDXRefresh;
            public ulong qpcCompose, cFrame;
            public uint cDXPresent;
            public ulong cRefreshFrame, cFrameSubmitted;
            public uint cDXPresentSubmitted;
            public ulong cFrameConfirmed;
            public uint cDXPresentConfirmed;
            public ulong cRefreshConfirmed;
            public uint cDXRefreshConfirmed;
            public ulong cFramesLate;
            public uint cFramesOutstanding;
            public ulong cFrameDisplayed, qpcFrameDisplayed, cRefreshFrameDisplayed, cFrameComplete, qpcFrameComplete, cFramePending, qpcFramePending,
                cFramesDisplayed, cFramesComplete, cFramesPending, cFramesAvailable, cFramesDropped, cFramesMissed, cRefreshNextDisplayed,
                cRefreshNextPresented, cRefreshesDisplayed, cRefreshesPresented, cRefreshStarted, cPixelsReceived, cPixelsDrawn, cBuffersEmpty;
        }

        [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVirtualDesktopManager
        {
            [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] out bool on);
        }

        private delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint aff);
        [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint a, uint p, ref int v, uint w);
        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES p);
        [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE s);
        [DllImport("dwmapi.dll")] private static extern int DwmFlush();
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetCompositionTimingInfo(IntPtr h, ref DWM_TIMING_INFO ti);
    }

    /// <summary>Minimal copy of WinGestures' vtable access to IVirtualDesktopManagerInternal (24H2 layout).</summary>
    internal sealed class Vd
    {
        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider { [PreserveSig] int QueryService(ref Guid s, ref Guid i, out IntPtr o); }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutIntFn(IntPtr self, out int v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutPtrFn(IntPtr self, out IntPtr v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutGuidFn(IntPtr self, out Guid v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AdjacentFn(IntPtr self, IntPtr from, int dir, out IntPtr d);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SwitchFn(IntPtr self, IntPtr d);

        private object _shell;
        private IntPtr _m;

        public bool Init(out string problem)
        {
            problem = null;
            try
            {
                _shell = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239")));
                Guid s = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B"), i = new Guid("53F5CA0B-158F-4124-900C-057158060B27");
                int hr = ((IServiceProvider)_shell).QueryService(ref s, ref i, out _m);
                if (hr != 0) { problem = "QueryService 0x" + hr.ToString("X8"); return false; }
                return true;
            }
            catch (Exception ex) { problem = ex.Message; return false; }
        }

        private static T Fn<T>(IntPtr obj, int slot) where T : class
        {
            IntPtr vt = Marshal.ReadIntPtr(obj);
            return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, slot * IntPtr.Size), typeof(T)) as T;
        }

        public int Count() { int n; Fn<OutIntFn>(_m, 3)(_m, out n); return n; }

        public Guid CurrentId()
        {
            IntPtr d;
            if (Fn<OutPtrFn>(_m, 6)(_m, out d) != 0 || d == IntPtr.Zero) return Guid.Empty;
            Guid id;
            Fn<OutGuidFn>(d, 4)(d, out id);
            Marshal.Release(d);
            return id;
        }

        /// <summary>
        /// Switches to the desktop on the right (to = the second desktop) or left, with SwitchDesktop
        /// (slot 9) or SwitchDesktopWithAnimation (slot 22), the slots WinGestures uses.
        /// </summary>
        public int SwitchTo(Guid id, bool animated)
        {
            IntPtr cur, d;
            int hr = Fn<OutPtrFn>(_m, 6)(_m, out cur);
            if (hr != 0) return hr;
            try
            {
                foreach (int dir in new[] { 4, 3 })
                {
                    if (Fn<AdjacentFn>(_m, 8)(_m, cur, dir, out d) != 0 || d == IntPtr.Zero) continue;
                    try
                    {
                        Guid did;
                        Fn<OutGuidFn>(d, 4)(d, out did);
                        if (did == id) return Fn<SwitchFn>(_m, animated ? 22 : 9)(_m, d);
                    }
                    finally { Marshal.Release(d); }
                }
                return -1;
            }
            finally { Marshal.Release(cur); }
        }
    }
}
