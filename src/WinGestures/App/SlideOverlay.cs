using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using WinGestures.Core;
using WinGestures.Native;
using static WinGestures.Native.SlideNative;

namespace WinGestures.App
{
    /// <summary>
    /// One slide, shared between the gesture worker (movement, release, the real desktop switch)
    /// and the overlay thread (drawing). The tracker is guarded by a lock; the flags are volatile.
    /// </summary>
    internal sealed class SlideSession
    {
        private readonly object _gate = new object();
        private readonly SlideTracker _tracker;
        private volatile bool _wantSwitched, _switched, _switchFailed, _ended;

        public SlideSession(SlideTracker tracker, Guid targetId)
        {
            _tracker = tracker;
            TargetId = targetId;
        }

        public int Direction { get { return _tracker.Direction; } }

        public bool HasTarget { get { return _tracker.HasTarget; } }

        public Guid TargetId { get; private set; }

        /// <summary>Set by the overlay: whether Windows should be on the target desktop now.</summary>
        public bool WantSwitched { get { return _wantSwitched; } set { _wantSwitched = value; } }

        /// <summary>Set by the worker: whether Windows is on the target desktop.</summary>
        public bool Switched { get { return _switched; } set { _switched = value; } }

        /// <summary>Set by the worker when a switch failed; the overlay then stops at once.</summary>
        public bool SwitchFailed { get { return _switchFailed; } set { _switchFailed = value; } }

        /// <summary>Set by the overlay when it is gone.</summary>
        public bool Ended { get { return _ended; } set { _ended = value; } }

        public void AddMovement(double dx, double time)
        {
            lock (_gate) _tracker.AddMovement(dx, time);
        }

        public double Release(double time, bool cancel)
        {
            lock (_gate) return _tracker.Release(time, cancel);
        }

        public bool IsReleased
        {
            get { lock (_gate) return _tracker.IsReleased; }
        }

        public double Target
        {
            get { lock (_gate) return _tracker.Target; }
        }

        public double ReleaseTime
        {
            get { lock (_gate) return _tracker.ReleaseTime; }
        }

        public double ReleaseVelocity
        {
            get { lock (_gate) return _tracker.ReleaseVelocity; }
        }

        public double ProgressAt(double time)
        {
            lock (_gate) return _tracker.ProgressAt(time);
        }

        public bool IsSettledAt(double time, double pixelsPerDesktop)
        {
            lock (_gate) return _tracker.IsSettledAt(time, pixelsPerDesktop);
        }
    }

    /// <summary>
    /// The macOS-style slide: one click-through, topmost tool window per monitor, just below the
    /// taskbar, showing live DWM thumbnails of the current desktop's windows and of the next
    /// desktop's windows (cloaked, but DWM still draws them), moved every frame. The real switch
    /// happens under it (<see cref="SlideSession.WantSwitched"/>), without Windows' own animation.
    ///
    /// Runs on its own STA thread with a message pump; frames are paced by DwmFlush and only run
    /// while a slide is on screen. Nothing runs between slides.
    /// </summary>
    internal sealed class SlideOverlay : IDisposable
    {
        /// <summary>Title of the overlay windows (the E2E test looks for it).</summary>
        public const string WindowTitle = "WinGestures slide";

        private const double SettleWaitSeconds = 1.5;   // after settling, wait this long for the real switch
        private const double WatchdogSeconds = 4.0;     // never stay on screen longer than this after release

        private readonly Func<double> _now;
        private readonly Action _reconcile;
        private readonly ConcurrentQueue<Action> _commands = new ConcurrentQueue<Action>();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private Thread _thread;
        private volatile bool _stopping;

        // Overlay thread only.
        private SlideSession _session;
        private readonly List<MonitorLayer> _monitors = new List<MonitorLayer>();
        private double _pixelsPerDesktop = 1920, _frameLead = 1 / 60.0, _settledAt = -1;
        private IVirtualDesktopManager _desktops;
        private int _frames;

        /// <param name="now">The clock the worker uses for movement times, in seconds.</param>
        /// <param name="reconcile">Asks the worker to make the real desktop match <see cref="SlideSession.WantSwitched"/>.</param>
        public SlideOverlay(Func<double> now, Action reconcile)
        {
            _now = now;
            _reconcile = reconcile;
        }

        public void Start()
        {
            _stopping = false;
            _thread = new Thread(Run) { Name = "WinGestures slide", IsBackground = true, Priority = ThreadPriority.AboveNormal };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        /// <summary>
        /// Shows the overlay for a new slide (worker thread; waits for the overlay thread). A slide
        /// still settling is finished first: call <see cref="FinishNow"/> before, so the worker can
        /// complete its switch.
        /// </summary>
        public bool Begin(SlideSession session, out string problem)
        {
            string p = "the overlay did not respond";
            bool ok = Invoke(() =>
            {
                End(false);
                _session = session;
                try
                {
                    if (Setup(out p)) return true;
                }
                catch (Exception ex)
                {
                    p = ex.GetType().Name + ": " + ex.Message;
                }
                End(false);
                return false;
            });
            problem = ok ? null : p;
            return ok;
        }

        /// <summary>
        /// Ends the slide on screen now, at its target (worker thread). Afterwards the session's
        /// <see cref="SlideSession.WantSwitched"/> says where Windows should end up.
        /// </summary>
        public void FinishNow()
        {
            Invoke(() =>
            {
                var s = _session;
                if (s != null) s.WantSwitched = s.HasTarget && (s.IsReleased ? s.Target >= 1 : s.WantSwitched);
                End(false);
                return true;
            });
        }

        /// <summary>Removes the overlay at once, wherever the slide is (lock, sleep, exit, a failed switch).</summary>
        public void Abort()
        {
            Invoke(() =>
            {
                End(false);
                return true;
            });
        }

        public void Dispose()
        {
            if (_thread == null) return;
            _stopping = true;
            _wake.Set();
            if (!_thread.Join(2000)) Logger.Error("slide thread did not stop in time");
            _thread = null;
        }

        // ---- Overlay thread. ----

        private bool Invoke(Func<bool> action)
        {
            if (_thread == null) return false;
            if (Thread.CurrentThread == _thread) return action();
            var call = new Call { Action = action };
            _commands.Enqueue(call.Run);
            _wake.Set();
            if (call.Done.Wait(2000)) return call.Result;
            call.Cancelled = true;
            Logger.Error("the slide overlay did not respond in time");
            return false;
        }

        private sealed class Call
        {
            public Func<bool> Action;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
            public volatile bool Cancelled;
            public bool Result;

            public void Run()
            {
                try
                {
                    if (!Cancelled) Result = Action();
                }
                catch (Exception ex)
                {
                    Logger.Error("slide overlay error", ex);
                    Result = false;
                }
                finally
                {
                    Done.Set();
                }
            }
        }

        private void Run()
        {
            var handles = new[] { _wake.SafeWaitHandle.DangerousGetHandle() };
            while (!_stopping)
            {
                if (_session == null) MsgWaitForMultipleObjectsEx(1, handles, INFINITE, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
                if (_stopping) break;
                Pump();
                Action command;
                while (_commands.TryDequeue(out command)) command();
                if (_session == null) continue;
                try
                {
                    Frame();
                }
                catch (Exception ex)
                {
                    Logger.Error("slide frame failed, removing the overlay", ex);
                    End(false);
                }
                if (_session == null) continue;
                // Wait for the next composition. If DWM had nothing to compose and returned at
                // once, rest briefly instead of spinning.
                double before = _now();
                if (DwmFlush() != 0 || _now() - before < 0.001) Thread.Sleep(2);
            }
            End(false);
            if (_desktops != null)
            {
                try { Marshal.FinalReleaseComObject(_desktops); } catch (Exception) { }
                _desktops = null;
            }
        }

        private static void Pump()
        {
            NativeMethods.MSG msg;
            while (PeekMessage(out msg, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }

        private void Frame()
        {
            var s = _session;
            if (s.SwitchFailed)
            {
                End(false);
                return;
            }
            double now = _now();
            double p = s.ProgressAt(now + _frameLead);
            bool released = s.IsReleased;
            if (s.HasTarget)
            {
                // The real switch follows the slide past the halfway point, so live content is on
                // the larger part of the screen; after release only towards where it is going.
                bool goingForward = !released || s.Target >= 1;
                bool goingBack = !released || s.Target < 1;
                if (!s.WantSwitched && goingForward && p >= SlideCurve.SwitchForwardAt) Want(s, true);
                else if (s.WantSwitched && goingBack && p <= SlideCurve.SwitchBackAt) Want(s, false);
            }
            Layout(p, false);
            _frames++;

            if (!released) return;
            if (now - s.ReleaseTime > WatchdogSeconds)
            {
                Logger.Info("slide watchdog: the overlay stayed too long, removing it");
                End(true);
                return;
            }
            if (!s.IsSettledAt(now, _pixelsPerDesktop)) return;
            bool final = s.HasTarget && s.Target >= 1;
            if (s.WantSwitched != final) Want(s, final);
            if (_settledAt < 0) _settledAt = now;
            if (s.Switched == final || now - _settledAt > SettleWaitSeconds) End(true);
        }

        private void Want(SlideSession s, bool switched)
        {
            s.WantSwitched = switched;
            _reconcile();
        }

        /// <summary>Removes the overlay and forgets the session.</summary>
        private void End(bool log)
        {
            var s = _session;
            if (s == null && _monitors.Count == 0) return;
            if (log && s != null && Logger.DebugEnabled)
                Logger.Debug("slide finished: " + _frames + " frames, " + (s.Target >= 1 ? "switched" : "stayed") + ", " + ((_now() - s.ReleaseTime) * 1000).ToString("0") + " ms after release");
            foreach (var m in _monitors) m.Dispose();
            _monitors.Clear();
            if (s != null) s.Ended = true;
            _session = null;
            _settledAt = -1;
            _frames = 0;
        }

        private bool Setup(out string problem)
        {
            var clock = Stopwatch.StartNew();
            var s = _session;
            var monitors = Monitors();
            if (monitors.Count == 0)
            {
                problem = "no monitors found";
                return false;
            }
            IntPtr insertAfter = LowestTaskbar();
            var windows = CollectWindows(s, insertAfter);
            ReadRefreshRate();

            _pixelsPerDesktop = 1;
            foreach (var m in monitors)
            {
                var layer = new MonitorLayer(m.Bounds, m.Work);
                _monitors.Add(layer);
                layer.Window.Create(m.Bounds);
                layer.AddThumbnails(windows, SourceLayer.Out, true);
                if (s.HasTarget) layer.AddThumbnails(windows, SourceLayer.In, false);
                _pixelsPerDesktop = Math.Max(_pixelsPerDesktop, layer.Span);
            }
            Layout(s.ProgressAt(_now()), true);
            foreach (var layer in _monitors) layer.Window.Show(insertAfter);
            DwmFlush();
            foreach (var layer in _monitors) layer.Window.SetOpaque();
            if (Logger.DebugEnabled)
            {
                int thumbs = 0;
                foreach (var layer in _monitors) thumbs += layer.ThumbnailCount;
                Logger.Debug("slide " + (s.Direction > 0 ? "right" : "left") + (s.HasTarget ? "" : " (no desktop there)") + ": "
                    + windows.Count + " windows (" + windows.FindAll(x => x.Layer == SourceLayer.Both).Count + " on every desktop), "
                    + thumbs + " thumbnails on " + _monitors.Count + " monitor(s), "
                    + (1 / _frameLead).ToString("0") + " Hz, set up in " + clock.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
            }
            problem = null;
            return true;
        }

        private void Layout(double p, bool force)
        {
            int dir = _session.Direction;
            foreach (var m in _monitors)
            {
                double span = m.Span;
                m.Place((int)Math.Round(-dir * p * span), (int)Math.Round(dir * (1 - p) * span), force);
            }
        }

        private void ReadRefreshRate()
        {
            try
            {
                var info = new DWM_TIMING_INFO { cbSize = Marshal.SizeOf(typeof(DWM_TIMING_INFO)) };
                if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) == 0 && info.rateRefresh.uiDenominator > 0 && info.rateRefresh.uiNumerator > 0)
                {
                    double hz = (double)info.rateRefresh.uiNumerator / info.rateRefresh.uiDenominator;
                    if (hz >= 20 && hz <= 1000)
                    {
                        _frameLead = 1 / hz;
                        return;
                    }
                }
            }
            catch (Exception)
            {
                // keep the previous value
            }
        }

        // ---- What to show. ----

        private struct MonitorInfo
        {
            public RECT Bounds, Work;
        }

        private static List<MonitorInfo> Monitors()
        {
            var list = new List<MonitorInfo>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (GetMonitorInfo(monitor, ref info) && !info.rcMonitor.IsEmpty)
                    list.Add(new MonitorInfo { Bounds = info.rcMonitor, Work = info.rcWork });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        /// <summary>
        /// The overlay goes just below the lowest topmost taskbar, so the taskbars stay on top,
        /// fixed and live. A taskbar Windows has moved down among ordinary windows (it does this
        /// when a full-screen app is on its monitor) is ignored: inserting the overlay there would
        /// leave the windows above that taskbar out of the slide, and they would vanish under it.
        /// </summary>
        private static IntPtr LowestTaskbar()
        {
            IntPtr lowest = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (IsWindowVisible(h) && (GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0)
                {
                    string cls = ClassName(h);
                    if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") lowest = h;
                }
                return true;
            }, IntPtr.Zero);
            return lowest;
        }

        internal enum SourceLayer { Out, In, Both }

        internal struct SourceWindow
        {
            public IntPtr Handle;
            public RECT Rect;
            public SourceLayer Layer;
            public bool Opaque;
            public bool PerMonitorAware;
        }

        /// <summary>
        /// Visible windows, top to bottom: those of the current desktop below the overlay (Out),
        /// those of the target desktop (In, cloaked by Windows), and those on every desktop (Both):
        /// the wallpaper and icons, so live wallpapers look right, and windows Windows assigns to no
        /// desktop, such as Rainmeter widgets, so they do not vanish from the incoming desktop.
        /// </summary>
        private List<SourceWindow> CollectWindows(SlideSession s, IntPtr insertAfter)
        {
            var list = new List<SourceWindow>();
            bool belowOverlay = insertAfter == IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                if (h == insertAfter)
                {
                    belowOverlay = true;
                    return true;
                }
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                RECT r;
                if (!GetWindowRect(h, out r) || r.IsEmpty) return true;
                string cls = ClassName(h);
                if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return true;
                bool desktop = cls == "Progman" || cls == "WorkerW";
                int cloaked = Cloaked(h);
                SourceLayer layer;
                if (cloaked == 0)
                {
                    if (!belowOverlay) return true; // above the overlay: stays on screen as it is
                    layer = desktop || OnEveryDesktop(h) ? SourceLayer.Both : SourceLayer.Out;
                }
                else if (s.HasTarget && !desktop && (cloaked & DWM_CLOAKED_SHELL) != 0 && IsOnDesktop(h, s.TargetId))
                {
                    layer = SourceLayer.In;
                }
                else
                {
                    return true;
                }
                int ex = GetWindowLong(h, GWL_EXSTYLE);
                list.Add(new SourceWindow
                {
                    Handle = h,
                    Rect = r,
                    Layer = layer,
                    Opaque = !desktop && (ex & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) == 0,
                    PerMonitorAware = desktop || IsPerMonitorAware(h),
                });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        /// <summary>
        /// True for a window Windows shows on every desktop: it belongs to none (Rainmeter widgets,
        /// other desktop gadgets) or is pinned. Measured: GetWindowDesktopId fails with
        /// TYPE_E_ELEMENTNOTFOUND for such windows, or returns an empty id.
        /// </summary>
        private bool OnEveryDesktop(IntPtr hwnd)
        {
            try
            {
                if (_desktops == null)
                    _desktops = (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidVirtualDesktopManager, true));
                Guid id;
                int hr = _desktops.GetWindowDesktopId(hwnd, out id);
                return hr == TYPE_E_ELEMENTNOTFOUND || (hr == 0 && id == Guid.Empty);
            }
            catch (Exception ex)
            {
                Logger.Debug("could not read a window's desktop: " + ex.Message);
                return false;
            }
        }

        private bool IsOnDesktop(IntPtr hwnd, Guid desktop)
        {
            try
            {
                if (_desktops == null)
                    _desktops = (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidVirtualDesktopManager, true));
                Guid id;
                return _desktops.GetWindowDesktopId(hwnd, out id) == 0 && id == desktop;
            }
            catch (Exception ex)
            {
                Logger.Debug("could not read a window's desktop: " + ex.Message);
                return false;
            }
        }

        // ---- Drawing. ----

        /// <summary>The overlay window and thumbnails of one monitor.</summary>
        private sealed class MonitorLayer : IDisposable
        {
            private readonly RECT _bounds, _work;
            private readonly List<Thumb> _out = new List<Thumb>(), _in = new List<Thumb>();
            private int _outX = int.MinValue, _inX = int.MinValue;

            public MonitorLayer(RECT bounds, RECT work)
            {
                _bounds = bounds;
                _work = work;
                Window = new OverlayWindow();
                Span = bounds.Width + (int)Math.Round(bounds.Width * SlideCurve.GapFraction);
            }

            public OverlayWindow Window { get; private set; }

            /// <summary>Monitor width plus the gap: how far a desktop moves for a full slide.</summary>
            public int Span { get; private set; }

            public int ThumbnailCount { get { return _out.Count + _in.Count; } }

            /// <summary>Adds the windows of one layer on this monitor, skipping those hidden under a full-screen one.</summary>
            public void AddThumbnails(List<SourceWindow> windows, SourceLayer layer, bool outgoing)
            {
                var chosen = new List<SourceWindow>();
                foreach (var w in windows)
                {
                    if (w.Layer != layer && w.Layer != SourceLayer.Both) continue;
                    if (RECT.Intersect(w.Rect, _bounds).IsEmpty) continue;
                    chosen.Add(w);
                    if (w.Opaque && w.Rect.Contains(_work)) break; // nothing below is visible
                }
                var target = outgoing ? _out : _in;
                // DWM draws thumbnails in the order they are registered: bottom window first.
                for (int i = chosen.Count - 1; i >= 0; i--)
                {
                    var t = Thumb.Create(Window.Handle, chosen[i], _bounds);
                    if (t != null) target.Add(t);
                }
            }

            public void Place(int outX, int inX, bool force)
            {
                int w = _bounds.Width, h = _bounds.Height;
                if (force || outX != _outX)
                {
                    foreach (var t in _out) t.Place(outX, w, h);
                    _outX = outX;
                }
                if (force || inX != _inX)
                {
                    foreach (var t in _in) t.Place(inX, w, h);
                    _inX = inX;
                }
            }

            public void Dispose()
            {
                Window.Hide();
                foreach (var t in _out) t.Dispose();
                foreach (var t in _in) t.Dispose();
                _out.Clear();
                _in.Clear();
                Window.DestroyHandle();
            }
        }

        /// <summary>A thumbnail of the part of one window that is on one monitor.</summary>
        private sealed class Thumb : IDisposable
        {
            private IntPtr _handle;
            private RECT _dest;    // overlay client coordinates when the slide is at 0
            private RECT _source;  // source window coordinates
            private double _scaleX = 1;
            private bool _visible;

            public static Thumb Create(IntPtr overlay, SourceWindow w, RECT monitor)
            {
                var part = RECT.Intersect(w.Rect, monitor);
                if (part.IsEmpty) return null;
                IntPtr handle;
                if (DwmRegisterThumbnail(overlay, w.Handle, out handle) != 0 || handle == IntPtr.Zero) return null;
                double sx = 1, sy = 1;
                SIZE size;
                if (!w.PerMonitorAware && DwmQueryThumbnailSourceSize(handle, out size) == 0)
                    ThumbnailScale.For(false, w.Rect.Width, w.Rect.Height, size.cx, size.cy, out sx, out sy);
                return new Thumb
                {
                    _handle = handle,
                    _dest = new RECT(part.Left - monitor.Left, part.Top - monitor.Top, part.Right - monitor.Left, part.Bottom - monitor.Top),
                    _source = new RECT(
                        (int)Math.Round((part.Left - w.Rect.Left) * sx), (int)Math.Round((part.Top - w.Rect.Top) * sy),
                        (int)Math.Round((part.Right - w.Rect.Left) * sx), (int)Math.Round((part.Bottom - w.Rect.Top) * sy)),
                    _scaleX = sx,
                };
            }

            /// <summary>Moves the thumbnail by <paramref name="offsetX"/> and clips it to the overlay.</summary>
            public void Place(int offsetX, int width, int height)
            {
                int left = _dest.Left + offsetX, right = _dest.Right + offsetX;
                int clipLeft = Math.Max(left, 0), clipRight = Math.Min(right, width);
                var props = new DWM_THUMBNAIL_PROPERTIES { dwFlags = DWM_TNP_VISIBLE };
                if (clipRight <= clipLeft)
                {
                    if (!_visible) return;
                    props.fVisible = false;
                    _visible = false;
                }
                else
                {
                    props.dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY;
                    props.rcDestination = new RECT(clipLeft, _dest.Top, clipRight, _dest.Bottom);
                    props.rcSource = new RECT(
                        _source.Left + (int)Math.Round((clipLeft - left) * _scaleX), _source.Top,
                        _source.Right - (int)Math.Round((right - clipRight) * _scaleX), _source.Bottom);
                    props.opacity = 255;
                    props.fVisible = true;
                    props.fSourceClientAreaOnly = false;
                    _visible = true;
                }
                DwmUpdateThumbnailProperties(_handle, ref props);
            }

            public void Dispose()
            {
                if (_handle != IntPtr.Zero) DwmUnregisterThumbnail(_handle);
                _handle = IntPtr.Zero;
            }
        }

        /// <summary>A black, click-through, never-activated topmost window covering one monitor.</summary>
        private sealed class OverlayWindow : NativeWindow
        {
            private RECT _bounds;

            public void Create(RECT bounds)
            {
                _bounds = bounds;
                var cp = new CreateParams
                {
                    Caption = WindowTitle,
                    X = bounds.Left,
                    Y = bounds.Top,
                    Width = bounds.Width,
                    Height = bounds.Height,
                    Style = WS_POPUP,
                    ExStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_LAYERED,
                };
                CreateHandle(cp);
                // Invisible until the thumbnails are in place, so the first frame never shows black.
                SetLayeredWindowAttributes(Handle, 0, 0, LWA_ALPHA);
            }

            public void Show(IntPtr insertAfter)
            {
                SetWindowPos(Handle, insertAfter != IntPtr.Zero ? insertAfter : HWND_TOPMOST,
                    _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                UpdateWindow(Handle);
            }

            public void SetOpaque()
            {
                SetLayeredWindowAttributes(Handle, 0, 255, LWA_ALPHA);
            }

            public void Hide()
            {
                if (Handle != IntPtr.Zero) SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_HIDEWINDOW);
            }

            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case WM_NCHITTEST:
                        m.Result = new IntPtr(HTTRANSPARENT);
                        return;
                    case WM_ERASEBKGND:
                        m.Result = new IntPtr(1);
                        return;
                    case WM_PAINT:
                        PAINTSTRUCT ps;
                        IntPtr dc = BeginPaint(m.HWnd, out ps);
                        RECT client;
                        GetClientRect(m.HWnd, out client);
                        FillRect(dc, ref client, GetStockObject(BLACK_BRUSH));
                        EndPaint(m.HWnd, ref ps);
                        m.Result = IntPtr.Zero;
                        return;
                }
                base.WndProc(ref m);
            }
        }
    }
}
