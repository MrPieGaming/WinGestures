using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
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
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    static void Key(byte vk, bool up) { keybd_event(vk, 0, (up ? 2u : 0u) | (vk == 0x5B || vk >= 0x25 && vk <= 0x28 ? 1u : 0u), UIntPtr.Zero); }
    static void Chord(params byte[] vks) { foreach (var k in vks) Key(k, false); for (int i = vks.Length - 1; i >= 0; i--) Key(vks[i], true); }
    static string Fg() { var c = new StringBuilder(256); GetClassName(GetForegroundWindow(), c, 256); return c.ToString(); }

    static IntPtr M;
    static Guid Id(IntPtr d) { Guid g; Slot<OutGuid>(d, 4)(d, out g); return g; }
    static IntPtr Cur() { IntPtr c; Slot<OutPtr>(M, 6)(M, out c); return c; }
    static int Count() { int n; Slot<OutInt>(M, 3)(M, out n); return n; }

    // Captures the screen every ~25 ms for 900 ms and reports how many distinct frames appeared.
    static void Frames(string label, Action act)
    {
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
        var hashes = new List<long>(); var times = new List<long>();
        var sw = Stopwatch.StartNew();
        act();
        long callMs = sw.ElapsedMilliseconds;
        using (var bmp = new Bitmap(w, h))
        using (var g = Graphics.FromImage(bmp))
        {
            while (sw.ElapsedMilliseconds < 900)
            {
                g.CopyFromScreen(0, 0, 0, 0, new Size(w, h));
                long hash = 17;
                for (int y = 0; y < h; y += 16) for (int x = 0; x < w; x += 16) hash = hash * 31 + bmp.GetPixel(x, y).ToArgb();
                hashes.Add(hash); times.Add(sw.ElapsedMilliseconds);
            }
        }
        int changes = 0; var at = new List<long>();
        for (int i = 1; i < hashes.Count; i++) if (hashes[i] != hashes[i - 1]) { changes++; at.Add(times[i]); }
        Console.WriteLine("== " + label + ": call took " + callMs + " ms; " + hashes.Count + " frames, " + changes + " changes at " + string.Join(",", at) + " ms; fg " + Fg() + "; desktops " + Count() + "; current " + Id(Cur()));
    }

    static void Main()
    {
        SetProcessDPIAware();
        Console.WriteLine("OS build " + Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild", "") + "." + Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", ""));
        try
        {
            var sp = (ISP)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239")));
            var sid = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B"); var iid = new Guid("53F5CA0B-158F-4124-900C-057158060B27");
            int hr = sp.QueryService(ref sid, ref iid, out M); Console.WriteLine("QueryService hr=0x" + hr.ToString("X8"));
            var np = Process.Start("notepad.exe"); Thread.Sleep(3000);
            Chord(0x5B, 0x11, 0x44); Thread.Sleep(1500); Chord(0x5B, 0x11, 0x25); Thread.Sleep(1500);
            IntPtr d0 = Cur(); IntPtr d1; Slot<Adj>(M, 8)(M, d0, 4, out d1);
            Console.WriteLine("desktop 0 " + Id(d0) + ", desktop 1 " + Id(d1) + ", fg " + Fg());
            Frames("keys Win+Ctrl+Right (reference, animated)", () => Chord(0x5B, 0x11, 0x27)); Thread.Sleep(800);
            Frames("keys Win+Ctrl+Left", () => Chord(0x5B, 0x11, 0x25)); Thread.Sleep(800);
            Frames("slot 9 SwitchDesktop -> 1", () => Slot<Sw>(M, 9)(M, d1)); Thread.Sleep(800);
            Frames("slot 9 SwitchDesktop -> 0", () => Slot<Sw>(M, 9)(M, d0)); Thread.Sleep(800);
            foreach (int slot in new[] { 22 })
            {
                int r = -1;
                Frames("slot " + slot + " (SwitchDesktopWithAnimation?) -> 1", () => r = Slot<Sw>(M, slot)(M, d1));
                Console.WriteLine("   hr=0x" + r.ToString("X8") + (Id(Cur()) == Id(d1) ? "  landed on desktop 1" : "  NOT on desktop 1"));
                Thread.Sleep(800);
                Frames("slot " + slot + " -> 0", () => r = Slot<Sw>(M, slot)(M, d0));
                Console.WriteLine("   hr=0x" + r.ToString("X8") + (Id(Cur()) == Id(d0) ? "  landed on desktop 0" : "  NOT on desktop 0"));
                Thread.Sleep(800);
            }
            Chord(0x5B, 0x11, 0x27); Thread.Sleep(1200); Chord(0x5B, 0x11, 0x73); Thread.Sleep(1200);
            Console.WriteLine("cleanup: desktops " + Count());
            try { np.Kill(); } catch { }
        }
        catch (Exception e) { Console.WriteLine("error: " + e); }
    }
}
