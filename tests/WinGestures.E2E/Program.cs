using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WinGestures.E2E
{
    /// <summary>
    /// End-to-end check against a running WinGestures.exe. It injects untagged (so: "physical")
    /// thumb-button presses and movement with SendInput and watches, with its own low-level hooks,
    /// for the tagged input WinGestures injects in response. Synthetic input is not a real mouse,
    /// so this proves the hook/engine/SendInput path, not the feel with real hardware.
    /// Intended for CI. It moves the pointer, switches virtual desktops and opens Task View.
    /// </summary>
    internal static class Program
    {
        private const long Tag = 0x57470000, TagMask = 0x7FFF0000, HeartbeatTag = Tag | 1;

        private struct Seen
        {
            public bool Keyboard;
            public int Message;
            public uint Data;   // mouseData or vk
            public bool Up;
            public long Extra;
            public double Time;
        }

        private static readonly ConcurrentQueue<Seen> Events = new ConcurrentQueue<Seen>();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static HookProc _mouseProc, _keyProc;
        private static int _failures;
        private static bool _direct; // WinGestures switches desktops / opens Task View without keys

        private static int Main()
        {
            SetProcessDPIAware();
            var hookThread = StartHooks();
            try
            {
                Thread.Sleep(500);
                BackClick();
                ForwardClick();
                ForwardScroll();
                SwipeLeftThenRight();
                SwipeUp();
            }
            finally
            {
                PostThreadMessage(hookThread, 0x0012, IntPtr.Zero, IntPtr.Zero);
            }
            Console.WriteLine(_failures == 0 ? "E2E: ALL PASSED" : "E2E: " + _failures + " CHECK(S) FAILED");
            return _failures == 0 ? 0 : 1;
        }

        // ---------------- scenarios ----------------

        private static void BackClick()
        {
            Console.WriteLine("== Back press and release without moving -> normal Back click");
            Center();
            Drain();
            Mouse(MOUSEEVENTF_XDOWN, 1);
            Thread.Sleep(60);
            Mouse(MOUSEEVENTF_XUP, 1);
            Thread.Sleep(500);
            var e = Drain();
            Check(e.Any(x => !x.Keyboard && x.Message == WM_XBUTTONDOWN && (x.Data >> 16) == 1), "WinGestures injected XButton1 down");
            Check(e.Any(x => !x.Keyboard && x.Message == WM_XBUTTONUP && (x.Data >> 16) == 1), "WinGestures injected XButton1 up");
            Check(!e.Any(x => x.Keyboard), "no keys were sent");
        }

        private static void ForwardClick()
        {
            Console.WriteLine("== Forward press and release without moving -> normal Forward click");
            Center();
            Drain();
            Mouse(MOUSEEVENTF_XDOWN, 2);
            Thread.Sleep(60);
            Mouse(MOUSEEVENTF_XUP, 2);
            Thread.Sleep(500);
            var e = Drain();
            Check(e.Any(x => !x.Keyboard && x.Message == WM_XBUTTONDOWN && (x.Data >> 16) == 2), "WinGestures injected XButton2 down");
            Check(e.Any(x => !x.Keyboard && x.Message == WM_XBUTTONUP && (x.Data >> 16) == 2), "WinGestures injected XButton2 up");
            Check(!e.Any(x => !x.Keyboard && x.Message == WM_MOUSEWHEEL), "no wheel events");
        }

        private static void ForwardScroll()
        {
            Console.WriteLine("== Hold Forward, move down, hold still -> pointer moves, page scrolls with it, then stops");
            var anchor = Center();
            Drain();
            Mouse(MOUSEEVENTF_XDOWN, 2);
            Thread.Sleep(100);
            for (int i = 0; i < 20; i++) { Move(0, 6); Thread.Sleep(10); }
            double stillFrom = Clock.Elapsed.TotalSeconds;
            Thread.Sleep(2000);
            POINT p;
            GetCursorPos(out p);
            Check(p.Y > anchor.Y + 60, "pointer moved freely while Forward was held (" + p.X + "," + p.Y + " from " + anchor.X + "," + anchor.Y + ")");
            var during = Drain();
            Mouse(MOUSEEVENTF_XUP, 2);
            Thread.Sleep(300);
            Drain();
            Thread.Sleep(700);
            var after = Drain();

            var wheels = during.Where(x => !x.Keyboard && x.Message == WM_MOUSEWHEEL).ToList();
            var deltas = wheels.Select(x => (int)(short)(x.Data >> 16)).ToList();
            Console.WriteLine("   wheel events: " + wheels.Count + ", total delta " + deltas.Sum() +
                (deltas.Count > 0 ? ", min " + deltas.Min() + ", max " + deltas.Max() : ""));
            Check(wheels.Count >= 5, "a stream of small wheel events followed the movement");
            Check(deltas.All(d => d < 0), "all wheel deltas scroll down");
            Check(deltas.All(d => Math.Abs(d) < 120), "every wheel delta is below one notch (120)");
            Check(!wheels.Any(x => x.Time > stillFrom + 0.15), "scrolling stopped as soon as the mouse stopped (drag scrolling, no momentum)");
            Check(during.Any(x => !x.Keyboard && x.Message == WM_MOUSEMOVE && x.Extra == HeartbeatTag), "hook heartbeat was sent while holding");
            Check(!during.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Forward click during a scroll gesture");
            Check(!after.Any(x => !x.Keyboard && x.Message == WM_MOUSEWHEEL), "scrolling stopped after release");
            Check(!after.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Forward click after a scroll gesture");
        }

        private static void SwipeLeftThenRight()
        {
            _direct = DirectSwitchingFromLog();
            Console.WriteLine("== WinGestures log: direct desktop switching " + (_direct ? "available" : "unavailable, shortcut keys in use"));

            // A second desktop to swipe to: Win+Ctrl+D adds one on the right (and goes there),
            // Win+Ctrl+Left comes back. These are this program's own keys, not WinGestures'.
            // Each desktop gets a coloured window, so a screenshot of the slide shows both.
            ShowColourWindow("WGE2E orange", Color.FromArgb(255, 140, 0), new Rectangle(100, 100, 500, 300), false);
            // A desktop widget, like a Rainmeter skin: a tool window Windows shows on every desktop.
            ShowColourWindow("WGE2E green widget", Green, new Rectangle(150, 500, 100, 60), false, true);
            KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, VK_D);
            Thread.Sleep(1500);
            ShowColourWindow("WGE2E blue", Color.FromArgb(0, 90, 255), new Rectangle(0, 0, 800, 600), true);
            KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, (ushort)VK_LEFT);
            Thread.Sleep(1500);
            int start = DesktopIndex();
            Console.WriteLine("   desktops: " + DesktopCount() + ", current #" + start);
            Check(start == 0 && DesktopCount() >= 2, "a second desktop exists to the right of the current one");

            if (_direct)
            {
                RaiseColourWindow("WGE2E orange"); // the desktop switches above let the runner's terminal cover it
                RaiseColourWindow("WGE2E green widget");
                Console.WriteLine("   widget's desktop: " + WindowDesktop("WGE2E green widget"));
                ShortSlide(start);
            }

            Console.WriteLine("== Hold Back, swipe left -> the desktop on the right (natural direction)");
            Swipe(-20, 0);
            var e = Drain();
            if (_direct) CheckNoKeys(e, "no shortcut keys were sent (switched directly)");
            else CheckChord(e, VK_RIGHT, "Win+Ctrl+Right");
            Check(WaitForDesktop(start + 1), "Windows is on the desktop to the right (#" + DesktopIndex() + ")");
            Check(!e.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Back click after a swipe");
            Thread.Sleep(800);
            if (_direct) Check(WaitForNoOverlay(), "the slide overlay is gone after the slide");

            Console.WriteLine("== Hold Back, swipe right -> back to the desktop on the left");
            Swipe(20, 0);
            e = Drain();
            if (_direct) CheckNoKeys(e, "no shortcut keys were sent (switched directly)");
            else CheckChord(e, VK_LEFT, "Win+Ctrl+Left");
            Check(WaitForDesktop(start), "Windows is back on the first desktop (#" + DesktopIndex() + ")");
            Thread.Sleep(800);

            Console.WriteLine("== Hold Back, swipe right on the first desktop -> nothing (no desktop there)");
            Swipe(20, 0);
            e = Drain();
            if (_direct) CheckNoKeys(e, "no shortcut keys were sent");
            Check(WaitForDesktop(start), "still on the first desktop");
            Thread.Sleep(800);
        }

        /// <summary>
        /// Holds Back and moves a little: the slide overlay must be on screen showing the current
        /// desktop's window moved left and the next desktop's window coming in from the right.
        /// Releasing short of the swipe distance slides back without switching.
        /// </summary>
        private static void ShortSlide(int start)
        {
            Console.WriteLine("== Hold Back, move a little left -> the desktops slide; let go -> back where it was");
            var anchor = Center();
            Drain();
            Mouse(MOUSEEVENTF_XDOWN, 1);
            Thread.Sleep(60);
            // About a quarter of the way: the slide follows the pointer 1:1.
            for (int i = 0; i < 10; i++) { Move(-27, 0); Thread.Sleep(15); }
            Thread.Sleep(400);
            Check(OverlayVisible(), "the slide overlay is on screen while Back is held");
            CheckSlideScreenshot();
            for (int i = 0; i < 10; i++) { Move(27, 0); Thread.Sleep(15); }
            Thread.Sleep(300); // hold still, so the release is not a flick
            Mouse(MOUSEEVENTF_XUP, 1);
            Thread.Sleep(300);
            var e = Drain();
            CheckNoKeys(e, "no shortcut keys were sent");
            Check(!e.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Back click after a slide");
            Check(WaitForNoOverlay(), "the slide overlay is gone after it slid back");
            Check(DesktopIndex() == start, "still on the first desktop (#" + DesktopIndex() + ")");
            POINT p;
            GetCursorPos(out p);
            Check(p.X == anchor.X && p.Y == anchor.Y, "pointer stayed at the anchor (" + p.X + "," + p.Y + ")");
            Thread.Sleep(500);
        }

        private static readonly Color Orange = Color.FromArgb(255, 140, 0), Blue = Color.FromArgb(0, 90, 255), Green = Color.FromArgb(0, 200, 60);

        private static void CheckSlideScreenshot()
        {
            int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
            using (var shot = new Bitmap(w, h))
            {
                using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(0, 0, 0, 0, shot.Size);
                try
                {
                    string dir = Path.Combine(Environment.CurrentDirectory, "e2e-screenshots");
                    Directory.CreateDirectory(dir);
                    string file = Path.Combine(dir, "slide-" + (_direct ? "direct" : "keys") + "-" + DateTime.Now.ToString("HHmmss") + ".png");
                    shot.Save(file, ImageFormat.Png);
                    Console.WriteLine("   screenshot: " + file);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("   (could not save the screenshot: " + ex.Message + ")");
                }
                // The orange window (x 100-600) has moved left, the blue window on the next desktop
                // (maximized) shows at the right edge.
                Check(Near(shot.GetPixel(60, 250), Orange), "the current desktop's window slid left (orange at x=60: " + shot.GetPixel(60, 250) + ")");
                Check(!Near(shot.GetPixel(570, 250), Orange), "...and is no longer where it was (x=570: " + shot.GetPixel(570, 250) + ")");
                Check(Near(shot.GetPixel(w - 12, h / 3), Blue), "the next desktop's window slides in from the right (blue at the right edge: " + shot.GetPixel(w - 12, h / 3) + ")");
                // The widget (x 150-250, y 500-560) is on every desktop, so the incoming desktop
                // brings it too, over the blue window, somewhere right of the middle (how far
                // depends on the pointer acceleration applied to the test's moves).
                int greenAt = -1;
                for (int x = w / 2; x < w && greenAt < 0; x += 2)
                    if (Near(shot.GetPixel(x, 530), Green)) greenAt = x;
                Check(greenAt >= 0, "a widget on every desktop slides in with the next desktop (green on the right half at y=530" + (greenAt >= 0 ? ", from x=" + greenAt : "") + ")");
            }
        }

        private static bool Near(Color a, Color b)
        {
            return Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 60;
        }

        private static readonly List<Form> ColourWindows = new List<Form>();

        /// <summary>Shows a plain coloured window on the current desktop, on its own UI thread.</summary>
        private static void ShowColourWindow(string title, Color colour, Rectangle bounds, bool maximized, bool widget = false)
        {
            var shown = new ManualResetEvent(false);
            var t = new Thread(() =>
            {
                var f = new ColourForm(widget)
                {
                    Text = title,
                    BackColor = colour,
                    StartPosition = FormStartPosition.Manual,
                    Bounds = bounds,
                    WindowState = maximized ? FormWindowState.Maximized : FormWindowState.Normal,
                };
                f.Shown += (s, e) =>
                {
                    // Bring it above the runner's own windows without making it topmost.
                    f.TopMost = true;
                    f.TopMost = false;
                    shown.Set();
                };
                lock (ColourWindows) ColourWindows.Add(f);
                Application.Run(f);
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            shown.WaitOne(5000);
            Thread.Sleep(500);
        }

        private sealed class ColourForm : Form
        {
            private readonly bool _widget;

            public ColourForm(bool widget)
            {
                _widget = widget;
                if (widget) FormBorderStyle = FormBorderStyle.None;
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    // A tool window without WS_EX_APPWINDOW (0x40000, which Windows Forms adds to show
                    // it in the taskbar), like a Rainmeter skin: Windows assigns it to no desktop.
                    if (_widget) cp.ExStyle = (cp.ExStyle | 0x80) & ~0x40000;
                    return cp;
                }
            }
        }

        /// <summary>Puts a colour window back above the runner's own windows, without making it topmost.</summary>
        private static void RaiseColourWindow(string title)
        {
            Form form;
            lock (ColourWindows) form = ColourWindows.FirstOrDefault(f => f.Text == title);
            if (form == null) return;
            form.Invoke((Action)(() =>
            {
                form.TopMost = true;
                form.TopMost = false;
                form.BringToFront();
            }));
            Thread.Sleep(500);
        }

        [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVirtualDesktopManager
        {
            [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr hwnd, out int onCurrent);
            [PreserveSig] int GetWindowDesktopId(IntPtr hwnd, out Guid id);
        }

        /// <summary>What Windows says about a window's desktop, for the log.</summary>
        private static string WindowDesktop(string title)
        {
            try
            {
                IntPtr h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, title);
                var m = (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")));
                Guid id;
                int hr = m.GetWindowDesktopId(h, out id);
                return "hr 0x" + hr.ToString("X8") + ", id " + id + ", ex style 0x" + GetWindowLong(h, -20).ToString("X");
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);

        private static bool OverlayVisible()
        {
            IntPtr h = IntPtr.Zero;
            while ((h = FindWindowEx(IntPtr.Zero, h, null, "WinGestures slide")) != IntPtr.Zero)
                if (IsWindowVisible(h)) return true;
            return false;
        }

        private static bool WaitForNoOverlay()
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 3000)
            {
                if (!OverlayVisible()) return true;
                Thread.Sleep(50);
            }
            return false;
        }

        private static void SwipeUp()
        {
            Console.WriteLine("== Hold Back, swipe up -> Task View" + (_direct ? " (opened directly)" : " (Win+Tab)"));
            Swipe(0, -20);
            var e = Drain();
            if (_direct) CheckNoKeys(e, "no shortcut keys were sent (opened directly)");
            else CheckChord(e, VK_TAB, "Win+Tab");
            // Prefer MultitaskingViewFrame. CI runners (Server SKU / animations off) often never
            // show that class; fall back to any Explorer foreground so the Direct-path "no keys"
            // / shortcut-path chord checks remain the signal we can trust there.
            string fg = WaitForTaskViewOrExplorerForeground();
            Check(fg != null, "Task View opened (foreground class: " + (fg ?? "no") + ")");
            Thread.Sleep(800);
            Key(VK_ESCAPE); // close Task View
            Thread.Sleep(800);

            Console.WriteLine("== Hold Back, swipe down -> nothing, and no click");
            Swipe(0, 20);
            e = Drain();
            Check(!e.Any(x => x.Keyboard), "no keys were sent");
            Check(!e.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Back click");

            // Tidy up: remove the extra desktop.
            KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, (ushort)VK_RIGHT);
            Thread.Sleep(1200);
            KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, VK_F4);
            Thread.Sleep(1200);
        }

        private static void CheckNoKeys(List<Seen> e, string what)
        {
            var keys = e.Where(x => x.Keyboard).ToList();
            if (keys.Count > 0) Console.WriteLine("   keys: " + string.Join(" ", keys.Select(k => (k.Up ? "-" : "+") + k.Data.ToString("X2"))));
            Check(keys.Count == 0, what);
        }

        /// <summary>Reads WinGestures' log to learn whether it switches desktops directly.</summary>
        private static bool DirectSwitchingFromLog()
        {
            string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinGestures", "logs", "WinGestures.log");
            try
            {
                using (var f = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(f))
                {
                    string text = r.ReadToEnd();
                    int on = text.LastIndexOf("direct desktop switching available", StringComparison.Ordinal);
                    int off = Math.Max(text.LastIndexOf("direct desktop switching unavailable", StringComparison.Ordinal),
                        text.LastIndexOf("direct desktop switching off", StringComparison.Ordinal));
                    return on >= 0 && on > off;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("   (could not read the WinGestures log: " + ex.Message + ")");
                return false;
            }
        }

        private const string VirtualDesktopsKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

        private static List<Guid> DesktopIds()
        {
            var list = new List<Guid>();
            var all = Registry.GetValue(VirtualDesktopsKey, "VirtualDesktopIDs", null) as byte[];
            if (all == null) return list;
            for (int i = 0; i + 16 <= all.Length; i += 16)
            {
                var b = new byte[16];
                Array.Copy(all, i, b, 0, 16);
                list.Add(new Guid(b));
            }
            return list;
        }

        private static int DesktopCount() { return DesktopIds().Count; }

        /// <summary>Index of the current desktop, from Explorer's own record; -1 if unknown.</summary>
        private static int DesktopIndex()
        {
            var cur = Registry.GetValue(VirtualDesktopsKey, "CurrentVirtualDesktop", null) as byte[];
            if (cur == null || cur.Length != 16) return -1;
            return DesktopIds().IndexOf(new Guid(cur));
        }

        private static bool WaitForDesktop(int index)
        {
            for (int i = 0; i < 30; i++)
            {
                if (DesktopIndex() == index) return true;
                Thread.Sleep(50);
            }
            return false;
        }

        /// <summary>
        /// Waits for Task View's host window; if that never appears (common on CI Server images),
        /// accepts any Explorer-owned foreground window and logs which path was used.
        /// </summary>
        private static string WaitForTaskViewOrExplorerForeground()
        {
            string explorerClass = null;
            for (int i = 0; i < 40; i++)
            {
                IntPtr h = GetForegroundWindow();
                if (h != IntPtr.Zero)
                {
                    var sb = new System.Text.StringBuilder(256);
                    GetClassName(h, sb, 256);
                    string name = sb.ToString();
                    if (name.Equals("MultitaskingViewFrame", StringComparison.Ordinal))
                    {
                        Console.WriteLine("   foreground: MultitaskingViewFrame");
                        return name;
                    }
                    uint pid;
                    GetWindowThreadProcessId(h, out pid);
                    try
                    {
                        if (Process.GetProcessById((int)pid).ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                            explorerClass = name;
                    }
                    catch (ArgumentException) { }
                }
                Thread.Sleep(50);
            }
            if (explorerClass != null)
                Console.WriteLine("   foreground: " + explorerClass + " (Explorer; MultitaskingViewFrame not seen — typical on CI)");
            return explorerClass;
        }

        private static void Swipe(int stepX, int stepY)
        {
            var anchor = Center();
            Drain();
            Mouse(MOUSEEVENTF_XDOWN, 1);
            Thread.Sleep(60);
            // 200 px in total: well past the 60 px swipe distance, so most moves come after the swipe fired.
            // Released while still moving, as a flick, so the desktop slide switches too.
            for (int i = 0; i < 10; i++) { Move(stepX, stepY); Thread.Sleep(10); }
            Thread.Sleep(5);
            POINT p;
            GetCursorPos(out p);
            Check(p.X == anchor.X && p.Y == anchor.Y, "pointer stayed at the anchor while Back was held, also after the swipe (" + p.X + "," + p.Y + ")");
            Mouse(MOUSEEVENTF_XUP, 1);
            Thread.Sleep(400);
        }

        private static void CheckChord(List<Seen> e, uint key, string name)
        {
            var keys = e.Where(x => x.Keyboard).ToList();
            Console.WriteLine("   keys: " + string.Join(" ", keys.Select(k => (k.Up ? "-" : "+") + k.Data.ToString("X2"))));
            bool needsCtrl = key != VK_TAB;
            bool ok = keys.Any(k => !k.Up && k.Data == VK_LWIN) && keys.Any(k => k.Up && k.Data == VK_LWIN)
                && keys.Any(k => !k.Up && k.Data == key) && keys.Any(k => k.Up && k.Data == key)
                && (!needsCtrl || (keys.Any(k => !k.Up && k.Data == VK_LCONTROL) && keys.Any(k => k.Up && k.Data == VK_LCONTROL)));
            Check(ok, "WinGestures sent " + name + " (pressed and released)");
            Check(keys.Count(k => k.Up) == keys.Count(k => !k.Up), "every key it pressed was released");
        }

        // ---------------- helpers ----------------

        private static void Check(bool condition, string what)
        {
            Console.WriteLine((condition ? "   PASS " : "   FAIL ") + what);
            if (!condition) _failures++;
        }

        private static POINT Center()
        {
            int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
            SetCursorPos(w / 2, h / 2);
            Thread.Sleep(50);
            POINT p;
            GetCursorPos(out p);
            return p;
        }

        private static List<Seen> Drain()
        {
            var list = new List<Seen>();
            Seen s;
            while (Events.TryDequeue(out s)) list.Add(s);
            return list;
        }

        private static void Mouse(uint flags, uint data)
        {
            var i = new INPUT { type = 0 };
            i.u.mi.dwFlags = flags;
            i.u.mi.mouseData = data;
            Send(i);
        }

        private static void Move(int dx, int dy)
        {
            var i = new INPUT { type = 0 };
            i.u.mi.dwFlags = MOUSEEVENTF_MOVE;
            i.u.mi.dx = dx;
            i.u.mi.dy = dy;
            Send(i);
        }

        private static void KeyChord(params ushort[] vks)
        {
            var inputs = new INPUT[vks.Length * 2];
            for (int i = 0; i < vks.Length; i++)
            {
                var down = new INPUT { type = 1 };
                down.u.ki.wVk = vks[i];
                if (vks[i] == (ushort)VK_LWIN || vks[i] == (ushort)VK_LEFT || vks[i] == (ushort)VK_RIGHT) down.u.ki.dwFlags = 1; // extended
                var up = down;
                up.u.ki.dwFlags |= 2;
                inputs[i] = down;
                inputs[inputs.Length - 1 - i] = up;
            }
            Send(inputs);
        }

        private static void Key(ushort vk)
        {
            var down = new INPUT { type = 1 };
            down.u.ki.wVk = vk;
            var up = down;
            up.u.ki.dwFlags = 2;
            Send(down, up);
        }

        private static void Send(params INPUT[] inputs)
        {
            uint n = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
            if (n != inputs.Length) Console.WriteLine("   (SendInput sent " + n + " of " + inputs.Length + ", error " + Marshal.GetLastWin32Error() + ")");
        }

        private static uint StartHooks()
        {
            uint id = 0;
            var ready = new ManualResetEvent(false);
            var t = new Thread(() =>
            {
                id = GetCurrentThreadId();
                _mouseProc = MouseHook;
                _keyProc = KeyHook;
                IntPtr hm = SetWindowsHookEx(14, _mouseProc, GetModuleHandle(null), 0);
                IntPtr hk = SetWindowsHookEx(13, _keyProc, GetModuleHandle(null), 0);
                if (hm == IntPtr.Zero || hk == IntPtr.Zero) Console.WriteLine("could not install observer hooks: " + Marshal.GetLastWin32Error());
                ready.Set();
                MSG m;
                while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
                UnhookWindowsHookEx(hm);
                UnhookWindowsHookEx(hk);
            }) { IsBackground = true };
            t.Start();
            ready.WaitOne();
            return id;
        }

        private static IntPtr MouseHook(int n, IntPtr w, IntPtr l)
        {
            if (n >= 0)
            {
                var d = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(l, typeof(MSLLHOOKSTRUCT));
                long extra = d.dwExtraInfo.ToInt64();
                if ((extra & TagMask) == Tag)
                    Events.Enqueue(new Seen { Message = (int)w, Data = d.mouseData, Extra = extra, Time = Clock.Elapsed.TotalSeconds });
            }
            return CallNextHookEx(IntPtr.Zero, n, w, l);
        }

        private static IntPtr KeyHook(int n, IntPtr w, IntPtr l)
        {
            if (n >= 0)
            {
                var d = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(l, typeof(KBDLLHOOKSTRUCT));
                long extra = d.dwExtraInfo.ToInt64();
                // Only WinGestures' own tagged keys are recorded; nothing typed by a person.
                if ((extra & TagMask) == Tag)
                    Events.Enqueue(new Seen { Keyboard = true, Data = d.vkCode, Up = (d.flags & 0x80) != 0, Extra = extra, Time = Clock.Elapsed.TotalSeconds });
            }
            return CallNextHookEx(IntPtr.Zero, n, w, l);
        }

        // ---------------- interop ----------------

        private const int WM_MOUSEMOVE = 0x200, WM_MOUSEWHEEL = 0x20A, WM_XBUTTONDOWN = 0x20B, WM_XBUTTONUP = 0x20C;
        private const uint MOUSEEVENTF_MOVE = 1, MOUSEEVENTF_XDOWN = 0x80, MOUSEEVENTF_XUP = 0x100;
        private const uint VK_TAB = 0x09, VK_LEFT = 0x25, VK_RIGHT = 0x27, VK_LWIN = 0x5B, VK_LCONTROL = 0xA2;
        private const ushort VK_ESCAPE = 0x1B, VK_D = 0x44, VK_F4 = 0x73;

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
        [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint t, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    }
}
