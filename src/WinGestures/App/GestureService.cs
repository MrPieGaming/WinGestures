using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using WinGestures.Core;
using WinGestures.Native;

namespace WinGestures.App
{
    /// <summary>
    /// Wires the low-level hook to the gesture engine.
    ///
    /// Hook thread: <see cref="OnHook"/> asks <see cref="HookFilter"/> whether to swallow the
    /// event, queues a small record and returns. Nothing else happens in the callback.
    ///
    /// Worker thread: drains the queue into <see cref="GestureEngine"/>, sends the resulting
    /// input with SendInput, sends drag-scroll wheel deltas from a timer and checks the hook heartbeat.
    /// </summary>
    internal sealed class GestureService : IDisposable
    {
        private const int ScrollTickMs = 8;
        private const int ActiveCheckMs = 100;

        private enum EventKind { ButtonDown, ButtonUp, Move, HookCancel, CancelAll, CheckDirectSwitching, TaskViewFailed }

        private struct QueuedEvent
        {
            public EventKind Kind;
            public GestureButton Button;
            public ushort HoldId;
            public int X, Y;
            public bool Blocked; // the hook swallowed the event
            public string Reason;
        }

        private readonly HookFilter _filter = new HookFilter();
        private readonly GestureEngine _engine = new GestureEngine();
        private readonly HeartbeatMonitor _heartbeat = new HeartbeatMonitor();
        private readonly ConcurrentQueue<QueuedEvent> _queue = new ConcurrentQueue<QueuedEvent>();
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly MouseHook _hook;
        private readonly object _hookGate = new object();
        private Thread _worker;
        private volatile bool _stopping;
        private volatile GestureSettings _settings;
        private long _heartbeatsSeen;
        private bool _highResTimer;
        private int _pointerX, _pointerY; // where the pointer really is during a gesture
        private ushort _workerHoldId; // from the queued down, not the hook's possibly newer hold

        // Direct desktop switching and Task View (worker thread only, apart from the status).
        private readonly DirectSwitchPolicy _direct = new DirectSwitchPolicy();
        private readonly VirtualDesktopApi _desktopApi = new VirtualDesktopApi();
        private volatile DirectSwitchStatus _directStatus = new DirectSwitchStatus(DirectSwitchMode.Fallback, "not checked yet");
        private readonly TaskViewOpener _taskViewOpener;

        /// <summary>
        /// Raised on the worker thread when the way desktops and Task View are sent changes.
        /// The flag is true the first time in this run that WinGestures falls back to the keys.
        /// </summary>
        public event Action<DirectSwitchStatus, bool> DirectSwitchingChanged;

        public DirectSwitchStatus DirectSwitching { get { return _directStatus; } }

        public GestureService(GestureSettings settings)
        {
            _settings = settings.Clone().Normalize();
            _engine.Log = Logger.Debug;
            _hook = new MouseHook(OnHook, Logger.Info);
            // A real failure of the direct Task View launch is handled on the worker thread.
            _taskViewOpener = new TaskViewOpener(problem =>
            {
                _queue.Enqueue(new QueuedEvent { Kind = EventKind.TaskViewFailed, Reason = problem });
                _signal.Set();
            });
        }

        public bool IsHookInstalled { get { return _hook.IsInstalled; } }

        /// <summary>True while a thumb button is held for a gesture.</summary>
        public bool IsGestureActive { get { return _filter.Active != GestureButton.None; } }

        public void Start()
        {
            _stopping = false;
            _worker = new Thread(WorkerLoop)
            {
                Name = "WinGestures worker",
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
            };
            _worker.SetApartmentState(ApartmentState.MTA);
            _worker.Start();
            TaskViewOpener.LogForegroundLockTimeout("at start-up");
            RecheckDirectSwitching();
            if (_settings.Enabled) EnableHook();
        }

        public void UpdateSettings(GestureSettings settings)
        {
            var s = settings.Clone().Normalize();
            bool directChanged = s.DirectSwitching != _settings.DirectSwitching;
            _settings = s; // read by the worker at the start of each gesture
            if (directChanged) RecheckDirectSwitching();
            if (s.Enabled) EnableHook();
            else DisableHook("disabled");
        }

        /// <summary>Stops any gesture right away (session lock, sleep...).</summary>
        public void CancelAll(string reason)
        {
            _filter.Cancel();
            _queue.Enqueue(new QueuedEvent { Kind = EventKind.CancelAll, Reason = reason });
            _signal.Set();
        }

        /// <summary>Checks again whether desktops and Task View can go straight to Windows.</summary>
        public void RecheckDirectSwitching()
        {
            _queue.Enqueue(new QueuedEvent { Kind = EventKind.CheckDirectSwitching });
            _signal.Set();
        }

        /// <summary>Cancels any gesture and installs the hook again (resume, unlock).</summary>
        public void Refresh(string reason)
        {
            CancelAll(reason);
            RecheckDirectSwitching(); // Explorer may have restarted
            if (!_settings.Enabled) return;
            lock (_hookGate)
            {
                if (_hook.IsInstalled)
                {
                    _filter.Reset();
                    _hook.Reinstall();
                    Logger.Info("reinstalling mouse hook: " + reason);
                }
                else
                {
                    EnableHook();
                }
            }
        }

        public void Dispose()
        {
            // Hook first, so nothing new is swallowed; then the worker, which stops any scrolling.
            DisableHook("exit");
            _stopping = true;
            _signal.Set();
            if (_worker != null && !_worker.Join(3000)) Logger.Error("worker thread did not stop in time");
            SetHighResTimer(false);
        }

        private void EnableHook()
        {
            lock (_hookGate)
            {
                if (_hook.IsInstalled) return;
                _filter.Reset();
                _filter.Enabled = true;
                _hook.Stop();
                _hook.Start(); // throws if SetWindowsHookEx fails
                Logger.Info("mouse hook installed");
            }
        }

        private void DisableHook(string reason)
        {
            lock (_hookGate)
            {
                _filter.Enabled = false;
                CancelAll(reason);
                if (!_hook.IsInstalled) return;
                _hook.Stop();
                Logger.Info("mouse hook removed (" + reason + ")");
            }
        }

        // ---- Hook thread: keep this minimal. ----

        private bool OnHook(int message, ref NativeMethods.MSLLHOOKSTRUCT data)
        {
            MouseEventKind kind;
            GestureButton button = GestureButton.None;
            switch (message)
            {
                case NativeMethods.WM_MOUSEMOVE:
                    kind = MouseEventKind.Move;
                    break;
                case NativeMethods.WM_MOUSEWHEEL:
                case NativeMethods.WM_MOUSEHWHEEL:
                    kind = MouseEventKind.Wheel;
                    break;
                case NativeMethods.WM_XBUTTONDOWN:
                case NativeMethods.WM_XBUTTONUP:
                    kind = message == NativeMethods.WM_XBUTTONDOWN ? MouseEventKind.XButtonDown : MouseEventKind.XButtonUp;
                    int x = (int)(data.mouseData >> 16);
                    button = x == NativeMethods.XBUTTON1 ? GestureButton.Back : x == NativeMethods.XBUTTON2 ? GestureButton.Forward : GestureButton.None;
                    break;
                case NativeMethods.WM_LBUTTONDOWN:
                case NativeMethods.WM_RBUTTONDOWN:
                case NativeMethods.WM_MBUTTONDOWN:
                    kind = MouseEventKind.OtherButtonDown;
                    break;
                default:
                    kind = MouseEventKind.Other;
                    break;
            }

            bool own = (data.flags & NativeMethods.LLMHF_INJECTED) != 0 && InputSender.IsOwnTag(data.dwExtraInfo);
            var decision = _filter.Decide(kind, button, own, own && InputSender.IsHeartbeat(data.dwExtraInfo),
                own && kind == MouseEventKind.Wheel ? InputSender.WheelHoldId(data.dwExtraInfo) : (ushort)0);

            switch (decision.Notify)
            {
                case HookNotify.None:
                    break;
                case HookNotify.Heartbeat:
                    Interlocked.Increment(ref _heartbeatsSeen);
                    break;
                default:
                    EventKind k = decision.Notify == HookNotify.ButtonDown ? EventKind.ButtonDown
                        : decision.Notify == HookNotify.ButtonUp ? EventKind.ButtonUp
                        : decision.Notify == HookNotify.Move ? EventKind.Move
                        : EventKind.HookCancel;
                    _queue.Enqueue(new QueuedEvent
                    {
                        Kind = k, Button = button, X = data.pt.X, Y = data.pt.Y, Blocked = decision.Swallow,
                        HoldId = decision.HoldId,
                        Reason = kind == MouseEventKind.Wheel ? "wheel took over drag scrolling" : null,
                    });
                    _signal.Set();
                    break;
            }
            return decision.Swallow;
        }

        // ---- Worker thread. ----

        private void WorkerLoop()
        {
            var actions = new List<GestureAction>();
            double lastTick = Now;
            while (!_stopping)
            {
                int untilTick = ScrollTickMs - (int)((Now - lastTick) * 1000);
                int wait = _engine.State == GestureState.Scrolling ? Math.Max(1, Math.Min(ScrollTickMs, untilTick))
                    : _engine.IsActive ? ActiveCheckMs
                    : Timeout.Infinite;
                _signal.WaitOne(wait);
                if (_stopping) break;

                try
                {
                    QueuedEvent e;
                    while (_queue.TryDequeue(out e))
                    {
                        Handle(e, actions);
                        Execute(actions);
                    }

                    double now = Now;
                    if (_engine.IsActive) CheckHeartbeat(now);

                    if (_engine.State != GestureState.Scrolling)
                    {
                        lastTick = now;
                    }
                    else if (now - lastTick >= (ScrollTickMs - 1) / 1000.0)
                    {
                        // Wheel output at a steady ~125 Hz, however fast mouse events arrive.
                        int delta = _engine.Tick();
                        if (delta != 0 && !InputSender.Wheel(ScrollModel.SplitIntoEvents(delta), _workerHoldId))
                            Logger.Debug("wheel input was blocked");
                        lastTick = now;
                    }
                    SetHighResTimer(_engine.State == GestureState.Scrolling);
                }
                catch (Exception ex)
                {
                    Logger.Error("worker error, cancelling gesture", ex);
                    _engine.Cancel("error");
                    _filter.Cancel();
                    actions.Clear();
                }
            }

            _engine.Cancel("stopping");
            _filter.Cancel();
            SetHighResTimer(false);
            _desktopApi.Dispose();
        }

        private double Now { get { return _clock.Elapsed.TotalSeconds; } }

        private void Handle(QueuedEvent e, List<GestureAction> actions)
        {
            switch (e.Kind)
            {
                case EventKind.ButtonDown:
                    _workerHoldId = e.HoldId;
                    _pointerX = e.X;
                    _pointerY = e.Y;
                    _engine.ButtonDown(e.Button, _settings, DpiScaleAt(e.X, e.Y), actions);
                    _heartbeat.Start(Now, Interlocked.Read(ref _heartbeatsSeen));
                    break;
                case EventKind.Move:
                    // Movement since the previous event: the event's position minus where the
                    // pointer actually is. A blocked move (Back) leaves the pointer where it was;
                    // a passed move (Forward) puts it at the event's position.
                    if (_engine.IsActive) _engine.Move(e.X - _pointerX, e.Y - _pointerY, actions);
                    if (!e.Blocked)
                    {
                        _pointerX = e.X;
                        _pointerY = e.Y;
                    }
                    break;
                case EventKind.ButtonUp:
                    _engine.ButtonUp(e.Button, actions);
                    break;
                case EventKind.HookCancel:
                    _engine.Cancel(e.Reason ?? "another mouse button was pressed");
                    break;
                case EventKind.CancelAll:
                    _engine.Cancel(e.Reason ?? "cancelled");
                    _filter.Cancel();
                    break;
                case EventKind.CheckDirectSwitching:
                    CheckDirectSwitching();
                    break;
                case EventKind.TaskViewFailed:
                    if (_direct.UseDirectTaskView)
                    {
                        _direct.TaskViewFailed(e.Reason);
                        PublishDirectStatus();
                    }
                    break;
            }
        }

        private void CheckDirectSwitching()
        {
            _direct.Enabled = _settings.DirectSwitching;
            if (_direct.Enabled)
            {
                string problem;
                bool ok = _desktopApi.TryInitialize(out problem);
                _direct.DesktopsChecked(ok, problem);
                _direct.TaskViewChecked(true, null); // nothing to check in advance; a failed launch falls back
                if (ok) Logger.Info("direct desktop switching available (" + _desktopApi.Version + (_desktopApi.IsAnimated ? ", animated" : ", without animation") + ")");
                else Logger.Info("direct desktop switching unavailable, using shortcut keys: " + problem);
            }
            else
            {
                Logger.Info("direct desktop switching off in Settings, using shortcut keys");
            }
            PublishDirectStatus(true);
        }

        private void PublishDirectStatus(bool always = false)
        {
            var status = _direct.Status;
            bool notify = _direct.TakeFallbackNotification();
            bool changed = !status.Equals(_directStatus);
            _directStatus = status;
            if (changed) Logger.Info("desktop switching and Task View: " + status);
            var handler = DirectSwitchingChanged;
            if ((always || changed || notify) && handler != null) handler(status, notify);
        }

        private bool SwitchDesktop(bool right)
        {
            if (_direct.UseDirectDesktops)
            {
                string problem;
                var result = _desktopApi.Switch(right, out problem);
                if (result != DesktopSwitchResult.Failed)
                {
                    Logger.Debug("direct desktop switch: " + result);
                    return true;
                }
                Logger.Info("direct desktop switch failed, falling back to shortcut keys: " + problem);
                _direct.DesktopSwitchFailed(problem);
                PublishDirectStatus();
            }
            return InputSender.SwitchDesktop(right);
        }

        private bool OpenTaskView()
        {
            if (_direct.UseDirectTaskView)
            {
                // Runs on its own thread (it waits to see Task View come to the front, and may
                // retry or fall back to Win+Tab), so this thread never waits for it.
                if (!_taskViewOpener.TryStart()) Logger.Debug("Task View is still being opened from the previous swipe; ignored");
                return true;
            }
            return InputSender.TaskView();
        }

        private void Execute(List<GestureAction> actions)
        {
            foreach (var a in actions)
            {
                bool ok = true;
                switch (a.Kind)
                {
                    case GestureActionKind.Click: ok = InputSender.Click(a.Button); break;
                    case GestureActionKind.TaskView: ok = OpenTaskView(); break;
                    case GestureActionKind.DesktopLeft: ok = SwitchDesktop(false); break;
                    case GestureActionKind.DesktopRight: ok = SwitchDesktop(true); break;
                }
                if (!ok) Logger.Info(a + " was blocked by Windows (an elevated window may have focus)");
                else Logger.Debug("sent " + a);
            }
            actions.Clear();
        }

        private void CheckHeartbeat(double now)
        {
            switch (_heartbeat.Update(now, Interlocked.Read(ref _heartbeatsSeen)))
            {
                case HeartbeatStatus.SendNow:
                    InputSender.Heartbeat();
                    _heartbeat.MarkSent(now);
                    break;
                case HeartbeatStatus.Lost:
                    Logger.Info("the mouse hook stopped receiving input during a gesture; cancelling and reinstalling it");
                    _engine.Cancel("hook heartbeat lost");
                    _filter.Cancel();
                    lock (_hookGate)
                    {
                        if (_hook.IsInstalled) _hook.Reinstall();
                    }
                    break;
            }
        }

        private void SetHighResTimer(bool on)
        {
            if (on == _highResTimer) return;
            if (on) NativeMethods.timeBeginPeriod(1);
            else NativeMethods.timeEndPeriod(1);
            _highResTimer = on;
        }

        /// <summary>Scale factor (1.0 = 96 DPI) of the monitor containing the given physical point.</summary>
        private static double DpiScaleAt(int x, int y)
        {
            try
            {
                var monitor = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = x, Y = y }, NativeMethods.MONITOR_DEFAULTTONEAREST);
                uint dpiX, dpiY;
                if (monitor != IntPtr.Zero && NativeMethods.GetDpiForMonitor(monitor, NativeMethods.MDT_EFFECTIVE_DPI, out dpiX, out dpiY) == 0 && dpiX > 0)
                    return dpiX / 96.0;
            }
            catch (Exception)
            {
                // shcore.dll missing (pre-Windows 8.1): fall through.
            }
            return 1.0;
        }
    }
}
