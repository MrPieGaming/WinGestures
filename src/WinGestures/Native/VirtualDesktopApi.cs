using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using Microsoft.Win32;
using WinGestures.Core;

namespace WinGestures.Native
{
    internal enum DesktopSwitchResult
    {
        /// <summary>Windows is now on the neighbouring desktop.</summary>
        Switched,

        /// <summary>There is no desktop in that direction; nothing happened (as with the keys).</summary>
        NoDesktopThere,

        /// <summary>The interface failed; the caller should fall back to the keys.</summary>
        Failed,
    }

    /// <summary>
    /// Switches virtual desktops through Explorer's internal IVirtualDesktopManagerInternal
    /// interface, so no keys are sent and an app that captures the keyboard (Parsec, Remote
    /// Desktop) cannot intercept it.
    ///
    /// The interface is undocumented and Microsoft changes its ID whenever its layout changes.
    /// Only IDs whose layout is known are accepted, and the result is checked against Windows'
    /// own record before it is trusted; anything else reports a failure and WinGestures uses the
    /// shortcut keys. Calls go through the vtable directly, so no interface definitions per
    /// Windows version are needed. Used from one thread only.
    /// </summary>
    internal sealed class VirtualDesktopApi : IDisposable
    {
        private static readonly Guid ClsidImmersiveShell = new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239");
        private static readonly Guid SidVirtualDesktopManagerInternal = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");

        /// <summary>
        /// Interface IDs that share one layout: GetCount (slot 3), GetCurrentDesktop (6),
        /// GetAdjacentDesktop (8), SwitchDesktop (9); IVirtualDesktop.GetId is slot 4.
        /// Where known, the last value is the slot of SwitchDesktopWithAnimation, which plays
        /// the same slide animation as Win+Ctrl+Arrow (plain SwitchDesktop has none); -1 if not.
        /// Windows 11 21H2 and Server 2022 use a different layout and fall back to the keys.
        /// </summary>
        private static readonly Tuple<Guid, string, int>[] KnownInterfaces =
        {
            Tuple.Create(new Guid("53F5CA0B-158F-4124-900C-057158060B27"), "Windows 11 24H2 and later", 22),
            Tuple.Create(new Guid("A3175F2D-239C-4BD2-8AA0-EEBA8B0B138E"), "Windows 11 22H2/23H2", -1),
            Tuple.Create(new Guid("F31574D6-B682-4CDC-BD56-1827860ABEC6"), "Windows 10", -1),
        };

        private const int SlotGetCount = 3, SlotGetCurrentDesktop = 6, SlotGetAdjacentDesktop = 8, SlotSwitchDesktop = 9;
        private const int SlotDesktopGetId = 4;
        private const int DirectionLeft = 3, DirectionRight = 4;
        private const int TYPE_E_OUTOFBOUNDS = unchecked((int)0x80028CA1);

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            [PreserveSig]
            int QueryService(ref Guid service, ref Guid riid, out IntPtr obj);
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutIntFn(IntPtr self, out int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutPtrFn(IntPtr self, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutGuidFn(IntPtr self, out Guid value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AdjacentFn(IntPtr self, IntPtr from, int direction, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SwitchFn(IntPtr self, IntPtr desktop);

        private object _shell;      // keeps Explorer's shell object alive
        private IntPtr _manager;    // IVirtualDesktopManagerInternal*
        private int _animatedSwitchSlot = -1;

        /// <summary>Which Windows interface is in use, for the log.</summary>
        public string Version { get; private set; }

        /// <summary>True when switches play Windows' slide animation.</summary>
        public bool IsAnimated { get { return _animatedSwitchSlot > 0; } }

        public bool IsReady { get { return _manager != IntPtr.Zero; } }

        /// <summary>Connects to Explorer and checks the interface against Windows' own record.</summary>
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
        public bool TryInitialize(out string problem)
        {
            Release();
            try
            {
                var type = Type.GetTypeFromCLSID(ClsidImmersiveShell, true);
                _shell = Activator.CreateInstance(type);
                var provider = (IServiceProvider)_shell;
                foreach (var known in KnownInterfaces)
                {
                    Guid service = SidVirtualDesktopManagerInternal, iid = known.Item1;
                    IntPtr p;
                    if (provider.QueryService(ref service, ref iid, out p) == 0 && p != IntPtr.Zero)
                    {
                        _manager = p;
                        Version = known.Item2;
                        _animatedSwitchSlot = known.Item3;
                        break;
                    }
                }
                if (_manager == IntPtr.Zero)
                {
                    problem = "this Windows version (build " + WindowsBuild() + ") is not supported yet";
                    Release();
                    return false;
                }

                // Sanity checks: a sensible desktop count, and the current desktop matches the
                // one Windows records in the registry (when it does).
                int count;
                int hr = Call<OutIntFn>(_manager, SlotGetCount)(_manager, out count);
                if (hr != 0 || count < 1 || count > 1000)
                {
                    problem = "the desktop count did not make sense (" + count + ", 0x" + hr.ToString("X8") + ")";
                    Release();
                    return false;
                }
                Guid current;
                if (!TryGetCurrentId(out current))
                {
                    problem = "could not read the current desktop";
                    Release();
                    return false;
                }
                Guid recorded;
                if (TryGetRecordedCurrentDesktop(out recorded) && recorded != current)
                {
                    problem = "the current desktop did not match Windows' record";
                    Release();
                    return false;
                }
                problem = null;
                return true;
            }
            catch (Exception ex)
            {
                problem = ex.GetType().Name + ": " + ex.Message;
                Release();
                return false;
            }
        }

        /// <summary>
        /// Switches to the desktop on the left or right and confirms that Windows got there.
        /// If Explorer restarted since the last call, reconnects once and tries again.
        /// </summary>
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
        public DesktopSwitchResult Switch(bool right, out string problem)
        {
            return Switch(right, true, out problem);
        }

        /// <summary>
        /// As <see cref="Switch(bool, out string)"/>; with <paramref name="animate"/> false, Windows'
        /// own slide is skipped and the call returns in a few tens of milliseconds (used under
        /// WinGestures' own slide).
        /// </summary>
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
        public DesktopSwitchResult Switch(bool right, bool animate, out string problem)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!IsReady && !TryInitialize(out problem)) return DesktopSwitchResult.Failed;
                try
                {
                    var result = SwitchOnce(right, animate, out problem);
                    if (result != DesktopSwitchResult.Failed || attempt == 1) return result;
                }
                catch (Exception ex)
                {
                    problem = ex.GetType().Name + ": " + ex.Message;
                    if (attempt == 1) return DesktopSwitchResult.Failed;
                }
                // Explorer may have restarted, leaving a dead connection: connect again once.
                Release();
            }
            problem = "unknown";
            return DesktopSwitchResult.Failed;
        }

        /// <summary>
        /// Finds the desktop on the left or right without switching. Returns false when the
        /// interface failed; otherwise <paramref name="exists"/> says whether there is one.
        /// </summary>
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
        public bool TryGetNeighbour(bool right, out bool exists, out Guid id, out string problem)
        {
            exists = false;
            id = Guid.Empty;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!IsReady && !TryInitialize(out problem)) return false;
                IntPtr current = IntPtr.Zero, target = IntPtr.Zero;
                try
                {
                    int hr = Call<OutPtrFn>(_manager, SlotGetCurrentDesktop)(_manager, out current);
                    if (hr == 0 && current != IntPtr.Zero)
                    {
                        hr = Call<AdjacentFn>(_manager, SlotGetAdjacentDesktop)(_manager, current, right ? DirectionRight : DirectionLeft, out target);
                        if (hr == TYPE_E_OUTOFBOUNDS || hr == 0 && target == IntPtr.Zero)
                        {
                            problem = null;
                            return true;
                        }
                        if (hr == 0 && TryGetId(target, out id))
                        {
                            exists = true;
                            problem = null;
                            return true;
                        }
                    }
                    problem = "could not find the next desktop (0x" + hr.ToString("X8") + ")";
                }
                catch (Exception ex)
                {
                    problem = ex.GetType().Name + ": " + ex.Message;
                }
                finally
                {
                    if (current != IntPtr.Zero) Marshal.Release(current);
                    if (target != IntPtr.Zero) Marshal.Release(target);
                }
                if (attempt == 1) return false;
                Release(); // Explorer may have restarted: connect again once
            }
            problem = "unknown";
            return false;
        }

        private DesktopSwitchResult SwitchOnce(bool right, bool animate, out string problem)
        {
            IntPtr current = IntPtr.Zero, target = IntPtr.Zero;
            try
            {
                int hr = Call<OutPtrFn>(_manager, SlotGetCurrentDesktop)(_manager, out current);
                if (hr != 0 || current == IntPtr.Zero)
                {
                    problem = "could not read the current desktop (0x" + hr.ToString("X8") + ")";
                    return DesktopSwitchResult.Failed;
                }
                hr = Call<AdjacentFn>(_manager, SlotGetAdjacentDesktop)(_manager, current, right ? DirectionRight : DirectionLeft, out target);
                if (hr == TYPE_E_OUTOFBOUNDS || hr == 0 && target == IntPtr.Zero)
                {
                    problem = null;
                    return DesktopSwitchResult.NoDesktopThere;
                }
                if (hr != 0)
                {
                    problem = "could not find the next desktop (0x" + hr.ToString("X8") + ")";
                    return DesktopSwitchResult.Failed;
                }
                Guid targetId;
                if (!TryGetId(target, out targetId))
                {
                    problem = "could not read the next desktop";
                    return DesktopSwitchResult.Failed;
                }
                hr = -1;
                if (animate && _animatedSwitchSlot > 0)
                {
                    // Returns when the slide animation (about a quarter of a second) is done.
                    hr = Call<SwitchFn>(_manager, _animatedSwitchSlot)(_manager, target);
                    if (hr != 0) _animatedSwitchSlot = -1; // not available after all: switch without animation
                }
                if (hr != 0) hr = Call<SwitchFn>(_manager, SlotSwitchDesktop)(_manager, target);
                if (hr != 0)
                {
                    problem = "Windows refused the switch (0x" + hr.ToString("X8") + ")";
                    return DesktopSwitchResult.Failed;
                }

                // Confirm the switch landed (immediately in practice; allow a moment).
                var clock = Stopwatch.StartNew();
                while (true)
                {
                    Guid now;
                    if (TryGetCurrentId(out now) && now == targetId)
                    {
                        problem = null;
                        return DesktopSwitchResult.Switched;
                    }
                    if (clock.ElapsedMilliseconds > 1000)
                    {
                        problem = "Windows did not end up on the next desktop";
                        return DesktopSwitchResult.Failed;
                    }
                    Thread.Sleep(10);
                }
            }
            finally
            {
                if (current != IntPtr.Zero) Marshal.Release(current);
                if (target != IntPtr.Zero) Marshal.Release(target);
            }
        }

        private bool TryGetCurrentId(out Guid id)
        {
            id = Guid.Empty;
            IntPtr desktop;
            if (Call<OutPtrFn>(_manager, SlotGetCurrentDesktop)(_manager, out desktop) != 0 || desktop == IntPtr.Zero) return false;
            try
            {
                return TryGetId(desktop, out id);
            }
            finally
            {
                Marshal.Release(desktop);
            }
        }

        private static bool TryGetId(IntPtr desktop, out Guid id)
        {
            return Call<OutGuidFn>(desktop, SlotDesktopGetId)(desktop, out id) == 0 && id != Guid.Empty;
        }

        /// <summary>The current desktop as Explorer records it in the registry (Windows 11; not always present).</summary>
        private static bool TryGetRecordedCurrentDesktop(out Guid id)
        {
            id = Guid.Empty;
            try
            {
                var bytes = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops",
                    "CurrentVirtualDesktop", null) as byte[];
                if (bytes == null || bytes.Length != 16) return false;
                id = new Guid(bytes);
                return id != Guid.Empty;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string WindowsBuild()
        {
            try
            {
                return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild", "?") as string ?? "?";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private static T Call<T>(IntPtr comObject, int slot) where T : class
        {
            IntPtr vtable = Marshal.ReadIntPtr(comObject);
            IntPtr fn = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
        }

        private void Release()
        {
            if (_manager != IntPtr.Zero)
            {
                try { Marshal.Release(_manager); } catch (Exception) { }
                _manager = IntPtr.Zero;
            }
            if (_shell != null)
            {
                try { Marshal.FinalReleaseComObject(_shell); } catch (Exception) { }
                _shell = null;
            }
            Version = null;
            _animatedSwitchSlot = -1;
        }

        public void Dispose()
        {
            Release();
        }
    }

    /// <summary>
    /// Opens Task View without keys via the shell folder behind the taskbar button.
    /// ShellExecute of that folder must run on an STA thread (MSDN): the gesture worker is MTA
    /// for the desktop COM API, so a short-lived STA thread does the launch.
    /// </summary>
    internal static class TaskViewLauncher
    {
        public static bool TryOpen(out string problem)
        {
            string threadProblem = null;
            bool ok = false;
            var done = new ManualResetEvent(false);
            var thread = new Thread(() =>
            {
                try
                {
                    long code = NativeMethods.ShellExecute(
                        IntPtr.Zero,
                        "open",
                        TaskViewLaunch.ShellFolder,
                        null,
                        null,
                        NativeMethods.SW_SHOWNORMAL).ToInt64();
                    if (code > 32)
                    {
                        ok = true;
                        threadProblem = null;
                    }
                    else
                    {
                        threadProblem = "the Task View command failed (code " + code + ")";
                    }
                }
                catch (Exception ex)
                {
                    threadProblem = ex.GetType().Name + ": " + ex.Message;
                }
                finally
                {
                    done.Set();
                }
            });
            thread.Name = "WinGestures Task View";
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!done.WaitOne(5000))
            {
                problem = "opening Task View timed out";
                return false;
            }
            problem = threadProblem;
            return ok;
        }
    }
}
