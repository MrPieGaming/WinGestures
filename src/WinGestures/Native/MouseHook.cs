using System;
using System.ComponentModel;
using System.Threading;

namespace WinGestures.Native
{
    /// <summary>
    /// Owns a WH_MOUSE_LL hook on a dedicated high-priority thread with its own message loop, so
    /// the callback is never delayed by the UI. The callback only calls <see cref="Handler"/>,
    /// which must be fast and must not block.
    /// </summary>
    internal sealed class MouseHook : IDisposable
    {
        /// <summary>Return true to swallow the event.</summary>
        public delegate bool Handler(int message, ref NativeMethods.MSLLHOOKSTRUCT data);

        private const uint WM_REINSTALL = NativeMethods.WM_APP + 1;

        private readonly Handler _handler;
        private readonly Action<string> _log;
        private readonly NativeMethods.LowLevelMouseProc _proc; // kept alive for the GC
        private readonly ManualResetEvent _started = new ManualResetEvent(false);
        private Thread _thread;
        private volatile uint _threadId;
        private IntPtr _hook = IntPtr.Zero;
        private volatile bool _installed;
        private int _lastError;

        public MouseHook(Handler handler, Action<string> log)
        {
            _handler = handler;
            _log = log ?? (s => { });
            _proc = HookProc;
        }

        public bool IsInstalled { get { return _installed; } }

        /// <summary>Starts the hook thread and installs the hook. Throws if the hook cannot be installed.</summary>
        public void Start()
        {
            if (_thread != null) return;
            _started.Reset();
            _thread = new Thread(Run)
            {
                Name = "WinGestures mouse hook",
                IsBackground = true,
                Priority = ThreadPriority.Highest,
            };
            _thread.Start();
            if (!_started.WaitOne(5000)) throw new TimeoutException("The mouse hook thread did not start.");
            if (!_installed)
            {
                Stop();
                throw new Win32Exception(_lastError, "SetWindowsHookEx(WH_MOUSE_LL) failed");
            }
        }

        /// <summary>Removes and installs the hook again, on the hook thread.</summary>
        public void Reinstall()
        {
            uint id = _threadId;
            if (_thread != null && id != 0) NativeMethods.PostThreadMessage(id, WM_REINSTALL, IntPtr.Zero, IntPtr.Zero);
        }

        public void Stop()
        {
            var t = _thread;
            if (t == null) return;
            uint id = _threadId;
            if (id != 0) NativeMethods.PostThreadMessage(id, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (!t.Join(3000)) _log("mouse hook thread did not stop in time");
            _thread = null;
            _threadId = 0;
        }

        public void Dispose()
        {
            Stop();
        }

        private void Run()
        {
            NativeMethods.MSG msg;
            // Create the thread's message queue before anyone posts to it.
            NativeMethods.PeekMessage(out msg, IntPtr.Zero, 0, 0, 0);
            _threadId = NativeMethods.GetCurrentThreadId();
            Install();
            _started.Set();
            if (!_installed) return;

            while (NativeMethods.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WM_REINSTALL && msg.hwnd == IntPtr.Zero)
                {
                    Uninstall();
                    Install();
                    _log(_installed ? "mouse hook reinstalled" : "mouse hook reinstall FAILED, error " + _lastError);
                }
            }
            Uninstall();
        }

        private void Install()
        {
            _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _proc, NativeMethods.GetModuleHandle(null), 0);
            _lastError = _hook == IntPtr.Zero ? System.Runtime.InteropServices.Marshal.GetLastWin32Error() : 0;
            _installed = _hook != IntPtr.Zero;
        }

        private void Uninstall()
        {
            if (_hook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            _installed = false;
        }

        private unsafe IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    if (_handler((int)wParam, ref *(NativeMethods.MSLLHOOKSTRUCT*)lParam)) return new IntPtr(1);
                }
                catch
                {
                    // Never let an exception escape into the input system; pass the event on.
                }
            }
            return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }
    }
}
