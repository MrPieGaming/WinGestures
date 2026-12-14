using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

static class Experiment
{
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISP { [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr obj); }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int OutInt(IntPtr self, out int v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int OutPtr(IntPtr self, out IntPtr v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int OutGuid(IntPtr self, out Guid v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Adj(IntPtr self, IntPtr from, int dir, out IntPtr v);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Sw(IntPtr self, IntPtr d);
    static T Slot<T>(IntPtr o, int i) where T : class { return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), i * IntPtr.Size), typeof(T)); }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr ShellExecute(IntPtr h, string op, string file, string args, string dir, int show);

    static string Describe(IntPtr h) { var c = new StringBuilder(256); var t = new StringBuilder(256); GetClassName(h, c, 256); GetWindowText(h, t, 256); return c + " \"" + t + "\""; }
    static HashSet<string> Windows() { var s = new HashSet<string>(); EnumWindows((h, l) => { if (IsWindowVisible(h)) s.Add(h.ToInt64().ToString("X") + " " + Describe(h)); return true; }, IntPtr.Zero); return s; }
    static void Key(byte vk, bool up) { keybd_event(vk, 0, (up ? 2u : 0u) | (vk == 0x5B || vk >= 0x25 && vk <= 0x28 ? 1u : 0u), UIntPtr.Zero); }
    static void Chord(params byte[] vks) { foreach (var k in vks) Key(k, false); for (int i = vks.Length - 1; i >= 0; i--) Key(vks[i], true); }

    static void Watch(string label, Action act)
    {
        var before = Windows(); var fgBefore = GetForegroundWindow();
        var sw = Stopwatch.StartNew(); act();
        string first = null; long firstMs = -1;
        while (sw.ElapsedMilliseconds < 3000)
        {
            var fg = GetForegroundWindow();
            if (fg != fgBefore && first == null) { first = Describe(fg); firstMs = sw.ElapsedMilliseconds; }
            Thread.Sleep(10);
        }
        Console.WriteLine("== " + label + ": foreground changed after " + firstMs + " ms to " + first);
        foreach (var w in Windows()) if (!before.Contains(w)) Console.WriteLine("   new window: " + w);
        Chord(0x1B); Thread.Sleep(1500);
        Console.WriteLine("   after Esc foreground: " + Describe(GetForegroundWindow()));
    }

    static Guid Id(IntPtr d) { Guid g; Slot<OutGuid>(d, 4)(d, out g); return g; }

    static void Main()
    {
        Console.WriteLine("OS build " + Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild", "") + "." + Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", ""));
        Console.WriteLine("explorer running: " + (Process.GetProcessesByName("explorer").Length > 0));
        Console.WriteLine("foreground: " + Describe(GetForegroundWindow()));
        try
        {
            var sp = (ISP)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239")));
            var sid = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
            foreach (var s in new[] { "F31574D6-B682-4CDC-BD56-1827860ABEC6", "094AFE11-44F2-4BA0-976F-29A97E263EE0", "B2F925B9-5A0F-4D2E-9F4D-2B1507593C10", "A3175F2D-239C-4BD2-8AA0-EEBA8B0B138E", "53F5CA0B-158F-4124-900C-057158060B27" })
            {
                var iid = new Guid(s); IntPtr p; int hr = sp.QueryService(ref sid, ref iid, out p);
                Console.WriteLine("QueryService " + s + " -> 0x" + hr.ToString("X8"));
                if (hr != 0 || !(s.StartsWith("53F5") || s.StartsWith("A317"))) continue;
                int n; Slot<OutInt>(p, 3)(p, out n); Console.WriteLine("  desktops: " + n);
                var np = Process.Start("notepad.exe"); Thread.Sleep(3000);
                Console.WriteLine("  [focus] after starting notepad: " + Describe(GetForegroundWindow()));
                Chord(0x5B, 0x11, 0x44); Thread.Sleep(1500);
                Console.WriteLine("  [focus] keys Win+Ctrl+D (new empty desktop): " + Describe(GetForegroundWindow()));
                Chord(0x5B, 0x11, 0x25); Thread.Sleep(1500);
                Console.WriteLine("  [focus] keys Win+Ctrl+Left (back to notepad): " + Describe(GetForegroundWindow()));
                IntPtr c0; Slot<OutPtr>(p, 6)(p, out c0); IntPtr r0; Slot<Adj>(p, 8)(p, c0, 4, out r0);
                Slot<Sw>(p, 9)(p, r0); Thread.Sleep(1500);
                Console.WriteLine("  [focus] API switch right (empty desktop): " + Describe(GetForegroundWindow()));
                Slot<Sw>(p, 9)(p, c0); Thread.Sleep(1500);
                Console.WriteLine("  [focus] API switch left (notepad desktop): " + Describe(GetForegroundWindow()));
                Chord(0x5B, 0x11, 0x27); Thread.Sleep(1500);
                Console.WriteLine("  [focus] keys Win+Ctrl+Right (empty desktop): " + Describe(GetForegroundWindow()));
                Slot<Sw>(p, 9)(p, c0); Thread.Sleep(1500);
                Console.WriteLine("  [focus] API switch left from keys-desktop: " + Describe(GetForegroundWindow()));
                Chord(0x5B, 0x11, 0x73); Thread.Sleep(1500);
                try { np.Kill(); } catch { }
                Slot<OutInt>(p, 3)(p, out n); Console.WriteLine("  desktops: " + n);
                Chord(0x5B, 0x11, 0x44); Thread.Sleep(1500); // Win+Ctrl+D: new desktop, switches to it
                Slot<OutInt>(p, 3)(p, out n); IntPtr cur; Slot<OutPtr>(p, 6)(p, out cur);
                Console.WriteLine("  after Win+Ctrl+D: desktops " + n + ", current " + Id(cur));
                IntPtr left; int ha = Slot<Adj>(p, 8)(p, cur, 3, out left);
                Console.WriteLine("  adjacent left hr=0x" + ha.ToString("X8") + " " + (left != IntPtr.Zero ? Id(left).ToString() : ""));
                var sw = Stopwatch.StartNew(); int hs = Slot<Sw>(p, 9)(p, left); long ms = sw.ElapsedMilliseconds;
                IntPtr now; Slot<OutPtr>(p, 6)(p, out now);
                Console.WriteLine("  SwitchDesktop(left) hr=0x" + hs.ToString("X8") + " in " + ms + " ms; current now " + Id(now) + (Id(now) == Id(left) ? "  OK" : "  MISMATCH"));
                Thread.Sleep(800);
                Slot<Sw>(p, 9)(p, cur); IntPtr back; Slot<OutPtr>(p, 6)(p, out back);
                Console.WriteLine("  SwitchDesktop(back) current " + Id(back) + (Id(back) == Id(cur) ? "  OK" : "  MISMATCH"));
                Thread.Sleep(800);
                Chord(0x5B, 0x11, 0x73); Thread.Sleep(1500); // Win+Ctrl+F4: close it
                Slot<OutInt>(p, 3)(p, out n); Console.WriteLine("  after Win+Ctrl+F4: desktops " + n);
            }
        }
        catch (Exception e) { Console.WriteLine("desktop API error: " + e); }
    }
}
