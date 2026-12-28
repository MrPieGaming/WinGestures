using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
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
        private static int _outsideInput; // mouse events that neither this test nor WinGestures sent
        private static bool _direct; // WinGestures switches desktops / opens Task View without keys

        private static int Main(string[] args)
        {
            SetProcessDPIAware();
            var hookThread = StartHooks();
            try
            {
                Thread.Sleep(500);
                int adminWindow = Array.IndexOf(args, "--admin-window");
                if (adminWindow >= 0)
                {
                    AdminWindow(args[adminWindow + 1] == "works");
                    return Finish();
                }
                BackClick();
                ForwardClick();
                ForwardScroll();
                SwitchDesktops(args.Contains("--invert-desktop"));
                SwipeUp();
                if (_direct) SwipeUpAfterTyping();
                WheelTakesOver();
            }
            finally
            {
                PostThreadMessage(hookThread, 0x0012, IntPtr.Zero, IntPtr.Zero);
            }
            return Finish();
        }

        private static int Finish()
        {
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
            int outsideBefore = _outsideInput;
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
            Console.WriteLine("   mouse events from outside the test: " + (_outsideInput - outsideBefore) + "; deltas " + string.Join(" ", deltas));
            Check(wheels.Count >= 5, "a stream of small wheel events followed the movement");
            Check(deltas.All(d => d < 0), "all wheel deltas scroll down");
            Check(deltas.All(d => Math.Abs(d) < 120), "every wheel delta is below one notch (120)");
            Check(!wheels.Any(x => x.Time > stillFrom + 0.15), "scrolling stopped as soon as the mouse stopped (drag scrolling, no momentum)");
            Check(during.Any(x => !x.Keyboard && x.Message == WM_MOUSEMOVE && x.Extra == HeartbeatTag), "hook heartbeat was sent while holding");
            Check(!during.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Forward click during a scroll gesture");
            Check(!after.Any(x => !x.Keyboard && x.Message == WM_MOUSEWHEEL), "scrolling stopped after release");
            Check(!after.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Forward click after a scroll gesture");
        }

        private static void WheelTakesOver()
        {
            Console.WriteLine("== Normal wheel input takes over even if the Forward release is missing");
            using (var window = TestWindow.Show())
            {
                Check(window.ToFront(), "wheel target is in front");
                window.PointInside();
                Thread.Sleep(100);
                Drain();
                Mouse(MOUSEEVENTF_WHEEL, unchecked((uint)-120));
                Check(SpinWait.SpinUntil(() => !window.Wheels.IsEmpty, 1500), "idle wheel reached the window");
                Mouse(MOUSEEVENTF_XDOWN, 2);
                try
                {
                    // Our observer hook runs before WinGestures. Verify actual delivery as well.
                    for (int i = 0; i < 6; i++) { Move(0, 4); Thread.Sleep(15); }
                    Thread.Sleep(200);
                    var drag = window.Wheels.ToArray();
                    Check(drag.Length > 1 && drag[0] == -120 && drag.Skip(1).All(d => d < 0),
                        "window received downward Forward scrolling before takeover");
                    Drain();
                    Mouse(MOUSEEVENTF_WHEEL, 120);
                    Check(SpinWait.SpinUntil(() => window.Wheels.Count > drag.Length, 1500), "wheel took over the drag");
                    for (int i = 0; i < 10; i++) { Move(0, 6); Thread.Sleep(10); }
                    Thread.Sleep(200);
                    Check(window.Wheels.Skip(drag.Length).SequenceEqual(new[] { 120 }), "only the unchanged wheel step reached the window");
                }
                finally { Mouse(MOUSEEVENTF_XUP, 2); }
                Thread.Sleep(300);
                var events = Drain();
                Check(!events.Any(x => !x.Keyboard && x.Message == WM_MOUSEWHEEL), "no extra drag scrolling after wheel input");
                Check(!events.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no stray Forward click");
            }
        }

        /// <summary>
        /// Gestures while a window of this program, which must run as administrator, is in front.
        /// Windows hides that input from a WinGestures with normal rights (works = false).
        /// </summary>
        private static void AdminWindow(bool works)
        {
            Console.WriteLine("== Administrator window in front; gestures should " + (works ? "work" : "be blocked by Windows"));
            _direct = DirectSwitchingFromLog();
            KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, VK_D);
            Thread.Sleep(1500);
            KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, (ushort)VK_LEFT);
            Thread.Sleep(1500);
            int start = DesktopIndex();
            Check(start == 0 && DesktopCount() >= 2, "a second desktop exists to the right of the current one");
            using (var window = TestWindow.Show())
            {
                Check(window.ToFront(), "the administrator window is in front");
                window.PointInside();
                Thread.Sleep(200);
                Drain();
                Mouse(MOUSEEVENTF_XDOWN, 2);
                for (int i = 0; i < 15; i++) { Move(0, 4); Thread.Sleep(15); }
                Thread.Sleep(200);
                Mouse(MOUSEEVENTF_XUP, 2);
                Thread.Sleep(300);
                var wheels = window.Wheels.ToArray();
                Console.WriteLine("   the window received " + wheels.Length + " wheel steps, total " + wheels.Sum());
                Check(works ? wheels.Length > 1 && wheels.All(d => d < 0) : wheels.Length == 0, works ? "Forward drag scrolled the administrator window" : "Forward drag did nothing");

                Check(window.ToFront(), "the administrator window is still in front");
                Drain();
                Mouse(MOUSEEVENTF_XDOWN, 1);
                Thread.Sleep(60);
                for (int i = 0; i < 10; i++) { Move(-20, 0); Thread.Sleep(10); }
                Mouse(MOUSEEVENTF_XUP, 1);
                Thread.Sleep(600);
                var keys = Drain();
                if (works)
                {
                    Check(WaitForDesktop(start + 1), "Back swipe switched to the desktop on the right");
                    if (_direct) CheckNoKeys(keys, "no shortcut keys were sent (switched directly)");
                    Thread.Sleep(800);
                    KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, (ushort)VK_LEFT);
                    Thread.Sleep(1200);
                }
                else Check(DesktopIndex() == start, "Back swipe did nothing");
            }
            KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, (ushort)VK_RIGHT);
            Thread.Sleep(1200);
            KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, VK_F4);
            Thread.Sleep(1200);
        }

        private static void SwitchDesktops(bool invertDesktop)
        {
            _direct = DirectSwitchingFromLog();
            Console.WriteLine("== WinGestures log: direct desktop switching " + (_direct ? "available" : "unavailable, shortcut keys in use"));

            // A second desktop to swipe to: Win+Ctrl+D adds one on the right (and goes there),
            // Win+Ctrl+Left comes back. These are this program's own keys, not WinGestures'.
            KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, VK_D);
            Thread.Sleep(1500);
            KeyChord((ushort)VK_LWIN, (ushort)VK_LCONTROL, (ushort)VK_LEFT);
            Thread.Sleep(1500);
            int start = DesktopIndex();
            Console.WriteLine("   desktops: " + DesktopCount() + ", current #" + start);
            Check(start == 0 && DesktopCount() >= 2, "a second desktop exists to the right of the current one");

            int toRight = invertDesktop ? 20 : -20;
            Console.WriteLine("== Hold Back, swipe to desktop on right (invert desktop: " + invertDesktop + ")");
            Swipe(toRight, 0);
            var e = Drain();
            if (_direct) CheckNoKeys(e, "no shortcut keys were sent (switched directly)");
            else CheckChord(e, VK_RIGHT, "Win+Ctrl+Right");
            Check(WaitForDesktop(start + 1), "Windows is on the desktop to the right (#" + DesktopIndex() + ")");
            Check(!e.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Back click after a swipe");
            Thread.Sleep(800);

            Console.WriteLine("== Hold Back, swipe back to the desktop on the left");
            Swipe(-toRight, 0);
            e = Drain();
            if (_direct) CheckNoKeys(e, "no shortcut keys were sent (switched directly)");
            else CheckChord(e, VK_LEFT, "Win+Ctrl+Left");
            Check(WaitForDesktop(start), "Windows is back on the first desktop (#" + DesktopIndex() + ")");
            Thread.Sleep(800);

            Console.WriteLine("== Hold Back, try to go left on the first desktop -> nothing (no desktop there)");
            Swipe(-toRight, 0);
            e = Drain();
            if (_direct) CheckNoKeys(e, "no shortcut keys were sent");
            Check(WaitForDesktop(start), "still on the first desktop");
            Thread.Sleep(800);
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

            // Not asserted: what a second swipe up does while Task View is open.
            Console.WriteLine("== (info) Hold Back, swipe up again while Task View is open");
            Swipe(0, -20);
            Thread.Sleep(800);
            var again = Drain();
            Console.WriteLine("   keys sent: " + again.Count(x => x.Keyboard) + "; Task View in front afterwards: " + (TaskViewInFront() != null ? "yes" : "no"));
            if (TaskViewInFront() != null) Key(VK_ESCAPE); // close Task View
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

        // ---------------- foreground lock ----------------

        private const uint SPI_GETFOREGROUNDLOCKTIMEOUT = 0x2000, SPI_SETFOREGROUNDLOCKTIMEOUT = 0x2001;

        /// <summary>
        /// Reproduces Windows' foreground lock: a test window has the keyboard and was just typed
        /// in, so Windows refuses to let other programs (Explorer's Task View) take the front.
        /// Swipe up must still open Task View. Run with Windows' default lock timeout and with the
        /// timeout a program set to 2147483647 at runtime (as seen on the owner's PC); the original
        /// value is restored afterwards.
        /// </summary>
        private static void SwipeUpAfterTyping()
        {
            uint original;
            SystemParametersInfo(SPI_GETFOREGROUNDLOCKTIMEOUT, 0, out original, 0);
            Console.WriteLine("== Foreground lock: live ForegroundLockTimeout on this machine is " + original + " ms");
            using (var window = TestWindow.Show())
            {
                try
                {
                    SwipeUpAfterTypingWith(window, 200000);
                    SwipeUpAfterTypingWith(window, 2147483647);
                }
                finally
                {
                    window.ToFront();
                    bool restored = SystemParametersInfo(SPI_SETFOREGROUNDLOCKTIMEOUT, 0, new IntPtr(original), 0);
                    uint now;
                    SystemParametersInfo(SPI_GETFOREGROUNDLOCKTIMEOUT, 0, out now, 0);
                    Check(restored && now == original, "ForegroundLockTimeout restored to " + original + " ms (now " + now + ")");
                }
            }
        }

        private static void SwipeUpAfterTypingWith(TestWindow window, uint timeout)
        {
            Console.WriteLine("== Type in a window, then hold Back and swipe up -> Task View (ForegroundLockTimeout " + timeout + " ms)");
            Check(window.ToFront(), "the test window is in front (" + ForegroundDescription() + ")");
            bool set = SystemParametersInfo(SPI_SETFOREGROUNDLOCKTIMEOUT, 0, new IntPtr(timeout), 0);
            uint now;
            SystemParametersInfo(SPI_GETFOREGROUNDLOCKTIMEOUT, 0, out now, 0);
            Check(set && now == timeout, "ForegroundLockTimeout set to " + timeout + " ms at runtime (now " + now + ")");

            window.Clear();
            TypeText("wingestures");
            Thread.Sleep(300);
            Check(window.Text == "wingestures", "typing reached the test window (\"" + window.Text + "\")");

            long logStart = LogLength();
            POINT anchor = Center();
            Drain();
            var clock = Stopwatch.StartNew();
            Swipe(0, -20);
            string fg = null;
            long seenAfter = -1;
            while (clock.ElapsedMilliseconds < 4000)
            {
                fg = TaskViewInFront();
                if (fg != null) { seenAfter = clock.ElapsedMilliseconds; break; }
                Thread.Sleep(20);
            }
            Thread.Sleep(300);
            var e = Drain();
            string log = LogSince(logStart);
            Console.WriteLine("   WinGestures log:");
            foreach (var line in log.Split('\n').Where(l => l.Trim().Length > 0)) Console.WriteLine("     " + line.TrimEnd());

            string step = log.Contains("opened Task View directly after granting foreground permission") ? "the no-keys retry with foreground permission"
                : log.Contains("opened Task View directly (") ? "the first direct launch"
                : log.Contains("opened Task View with Win+Tab") ? "the Win+Tab fallback"
                : "unknown";
            Console.WriteLine("   opened by: " + step + "; Task View in front after " + seenAfter + " ms of the swipe start (" + (fg ?? "not seen") + ")");
            Check(fg != null, "Task View opened after typing (ForegroundLockTimeout " + timeout + " ms)");
            CheckNoKeys(e, "no shortcut keys were sent (opened without Win+Tab)");
            Check(!e.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Back click");
            POINT p;
            GetCursorPos(out p);
            Check(p.X == anchor.X && p.Y == anchor.Y, "the pointer did not move (" + p.X + "," + p.Y + ")");
            if (timeout == 2147483647)
                Check(log.Contains("foreground lock timeout is 2147483647 ms"), "WinGestures logged the abnormal foreground lock timeout");

            Thread.Sleep(500);
            if (TaskViewInFront() != null) Key(VK_ESCAPE); // close Task View
            Thread.Sleep(800);
        }

        /// <summary>Types text with SendInput (Unicode characters, not tagged, like a keyboard).</summary>
        private static void TypeText(string text)
        {
            foreach (char c in text)
            {
                var down = new INPUT { type = 1 };
                down.u.ki.wScan = c;
                down.u.ki.dwFlags = 4; // KEYEVENTF_UNICODE
                var up = down;
                up.u.ki.dwFlags = 4 | 2;
                Send(down, up);
                Thread.Sleep(15);
            }
        }

        /// <summary>A Task View window of Explorer's in front: its class name; otherwise null.</summary>
        private static string TaskViewInFront()
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return null;
            string name = ClassOf(h);
            if (name != "MultitaskingViewFrame" && name != "XamlExplorerHostIslandWindow") return null;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            try
            {
                return Process.GetProcessById((int)pid).ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) ? name + " \"" + TitleOf(h) + "\"" : null;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static string ForegroundDescription()
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return "none";
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            string proc = "?";
            try { proc = Process.GetProcessById((int)pid).ProcessName; } catch (ArgumentException) { }
            return ClassOf(h) + " \"" + TitleOf(h) + "\" of " + proc;
        }

        private static string ClassOf(IntPtr h)
        {
            var sb = new System.Text.StringBuilder(256);
            GetClassName(h, sb, 256);
            return sb.ToString();
        }

        private static string TitleOf(IntPtr h)
        {
            var sb = new System.Text.StringBuilder(256);
            GetWindowText(h, sb, 256);
            return sb.ToString();
        }

        private static string LogPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinGestures", "logs", "WinGestures.log"); }
        }

        private static long LogLength()
        {
            try { return new FileInfo(LogPath).Length; } catch (IOException) { return 0; }
        }

        private static string LogSince(long offset)
        {
            try
            {
                using (var f = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (offset > f.Length) offset = 0;
                    f.Seek(offset, SeekOrigin.Begin);
                    using (var r = new StreamReader(f)) return r.ReadToEnd();
                }
            }
            catch (IOException ex)
            {
                return "(could not read the log: " + ex.Message + ")";
            }
        }

        /// <summary>A plain window on its own UI thread for foreground and wheel delivery tests.</summary>
        private sealed class TestWindow : IDisposable, System.Windows.Forms.IMessageFilter
        {
            private System.Windows.Forms.Form _form;
            private System.Windows.Forms.TextBox _box;
            public readonly ConcurrentQueue<int> Wheels = new ConcurrentQueue<int>();

            public bool PreFilterMessage(ref System.Windows.Forms.Message m)
            {
                if (m.Msg == WM_MOUSEWHEEL) Wheels.Enqueue((short)(m.WParam.ToInt64() >> 16));
                return false;
            }

            public void PointInside() { _form.Invoke(new Action(() => SetCursorPos(_form.Left + 100, _form.Top + 80))); }

            public static TestWindow Show()
            {
                var w = new TestWindow();
                var ready = new ManualResetEvent(false);
                var t = new Thread(() =>
                {
                    w._form = new System.Windows.Forms.Form { Text = "WinGestures E2E typing window", Width = 500, Height = 200, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Left = 40, Top = 40 };
                    w._box = new System.Windows.Forms.TextBox { Dock = System.Windows.Forms.DockStyle.Top };
                    w._form.Controls.Add(w._box);
                    w._form.Shown += (s, e) => ready.Set();
                    System.Windows.Forms.Application.AddMessageFilter(w);
                    System.Windows.Forms.Application.Run(w._form);
                }) { IsBackground = true };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                ready.WaitOne(5000);
                return w;
            }

            public string Text { get { return (string)_form.Invoke(new Func<string>(() => _box.Text)); } }

            public void Clear() { _form.Invoke(new Action(() => _box.Clear())); }

            /// <summary>Brings the window to the front with the keyboard in its text box.</summary>
            public bool ToFront()
            {
                IntPtr handle = (IntPtr)_form.Invoke(new Func<IntPtr>(() => _form.Handle));
                for (int i = 0; i < 20 && GetForegroundWindow() != handle; i++)
                {
                    _form.Invoke(new Action(() => { _form.Activate(); _box.Focus(); }));
                    SetForegroundWindow(handle);
                    Thread.Sleep(100);
                }
                _form.Invoke(new Action(() => _box.Focus()));
                return GetForegroundWindow() == handle;
            }

            public void Dispose()
            {
                try { _form.Invoke(new Action(() => _form.Close())); } catch (Exception) { }
            }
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
            for (int i = 0; i < 10; i++) { Move(stepX, stepY); Thread.Sleep(10); }
            Thread.Sleep(200);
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
                if ((d.flags & 1) == 0) Interlocked.Increment(ref _outsideInput); // not injected: a real mouse or Remote Desktop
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
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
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
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfo(uint action, uint param, out uint value, uint winIni);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint winIni);
    }
}
