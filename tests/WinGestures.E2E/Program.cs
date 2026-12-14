using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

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
            Console.WriteLine("== Hold Back, swipe left -> Win+Ctrl+Right (natural direction)");
            Swipe(-20, 0);
            var e = Drain();
            CheckChord(e, VK_RIGHT, "Win+Ctrl+Right");
            Check(!e.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Back click after a swipe");
            Thread.Sleep(800);

            Console.WriteLine("== Hold Back, swipe right -> Win+Ctrl+Left");
            Swipe(20, 0);
            e = Drain();
            CheckChord(e, VK_LEFT, "Win+Ctrl+Left");
            Thread.Sleep(800);
        }

        private static void SwipeUp()
        {
            Console.WriteLine("== Hold Back, swipe up -> Win+Tab (Task View)");
            Swipe(0, -20);
            var e = Drain();
            CheckChord(e, VK_TAB, "Win+Tab");
            Thread.Sleep(1200);
            Key(VK_ESCAPE); // close Task View
            Thread.Sleep(500);

            Console.WriteLine("== Hold Back, swipe down -> nothing, and no click");
            Swipe(0, 20);
            e = Drain();
            Check(!e.Any(x => x.Keyboard), "no keys were sent");
            Check(!e.Any(x => !x.Keyboard && (x.Message == WM_XBUTTONDOWN || x.Message == WM_XBUTTONUP)), "no Back click");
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
        private const ushort VK_ESCAPE = 0x1B;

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
    }
}
