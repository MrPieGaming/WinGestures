using System;
using System.Collections.Generic;

namespace WinGestures.Core
{
    public enum GestureButton
    {
        None,
        /// <summary>XButton1, the lower thumb button on the Keychron M5.</summary>
        Back,
        /// <summary>XButton2, the upper thumb button on the Keychron M5.</summary>
        Forward,
    }

    public enum GestureActionKind
    {
        /// <summary>Send a normal click (down + up) of <see cref="GestureAction.Button"/>.</summary>
        Click,
        TaskView,
        DesktopLeft,
        DesktopRight,
        /// <summary>The pointer no longer needs to be held at the anchor.</summary>
        ReleasePointer,
    }

    public struct GestureAction
    {
        public GestureAction(GestureActionKind kind, GestureButton button)
        {
            Kind = kind;
            Button = button;
        }

        public GestureActionKind Kind { get; private set; }
        public GestureButton Button { get; private set; }

        public override string ToString()
        {
            return Kind == GestureActionKind.Click ? "Click(" + Button + ")" : Kind.ToString();
        }
    }

    public enum GestureState
    {
        Idle,
        /// <summary>Back held, waiting for the swipe distance.</summary>
        Swiping,
        /// <summary>Back held, the one swipe of this press has been decided.</summary>
        SwipeDone,
        /// <summary>Forward held, anchor scrolling.</summary>
        Scrolling,
    }

    /// <summary>
    /// The gesture state machine. It receives button and movement events (already filtered by
    /// <see cref="HookFilter"/>) and produces actions; wheel output comes from <see cref="Tick"/>.
    /// Pure logic, no Win32, not thread-safe: drive it from one thread.
    /// </summary>
    public sealed class GestureEngine
    {
        private SwipeRecognizer _swipe;
        private ScrollModel _scroll;

        public GestureState State { get; private set; }

        public GestureButton ActiveButton { get; private set; }

        public bool IsActive { get { return State != GestureState.Idle; } }

        /// <summary>The scroll model of the current Forward press, or null.</summary>
        public ScrollModel Scroll { get { return _scroll; } }

        /// <summary>Optional diagnostics sink.</summary>
        public Action<string> Log { get; set; }

        /// <summary>
        /// A gesture button went down. If a gesture was already active (its release was missed),
        /// that gesture is dropped without any action and a new one starts.
        /// </summary>
        public void ButtonDown(GestureButton button, GestureSettings settings, double dpiScale, IList<GestureAction> output)
        {
            if (button == GestureButton.None) return;
            if (IsActive)
            {
                Write("missed release of " + ActiveButton + ", restarting");
                Reset();
            }

            ActiveButton = button;
            if (button == GestureButton.Back)
            {
                _swipe = new SwipeRecognizer(settings, dpiScale);
                State = GestureState.Swiping;
                Write("Back down, swipe distance " + _swipe.ThresholdPixels.ToString("0") + " px");
            }
            else
            {
                _scroll = new ScrollModel(settings, dpiScale);
                State = GestureState.Scrolling;
                Write("Forward down, anchor set, dead zone " + _scroll.DeadZonePixels.ToString("0") + " px");
            }
        }

        /// <summary>Pointer movement relative to the anchor since the last event, in physical pixels.</summary>
        public void Move(double dx, double dy, IList<GestureAction> output)
        {
            switch (State)
            {
                case GestureState.Swiping:
                    var r = _swipe.AddMovement(dx, dy);
                    if (r == SwipeResult.None) return;
                    State = GestureState.SwipeDone;
                    Write("swipe " + r);
                    switch (r)
                    {
                        case SwipeResult.TaskView: output.Add(new GestureAction(GestureActionKind.TaskView, GestureButton.Back)); break;
                        case SwipeResult.DesktopLeft: output.Add(new GestureAction(GestureActionKind.DesktopLeft, GestureButton.Back)); break;
                        case SwipeResult.DesktopRight: output.Add(new GestureAction(GestureActionKind.DesktopRight, GestureButton.Back)); break;
                    }
                    output.Add(new GestureAction(GestureActionKind.ReleasePointer, GestureButton.Back));
                    return;
                case GestureState.Scrolling:
                    bool wasIn = _scroll.InDeadZone;
                    _scroll.AddMovement(dy);
                    if (wasIn != _scroll.InDeadZone) Write(_scroll.InDeadZone ? "entered dead zone" : "left dead zone");
                    return;
            }
        }

        /// <summary>A gesture button was released.</summary>
        public void ButtonUp(GestureButton button, IList<GestureAction> output)
        {
            if (!IsActive || button != ActiveButton) return;

            bool click = false;
            if (State == GestureState.Swiping) click = true;
            else if (State == GestureState.Scrolling && !_scroll.HasLeftDeadZone) click = true;

            Write(button + " up" + (click ? ", no gesture: normal click" : ""));
            if (click) output.Add(new GestureAction(GestureActionKind.Click, button));
            Reset();
        }

        /// <summary>Abandons the current gesture without any action (lock, sleep, disable, lost hook...).</summary>
        public void Cancel(string reason)
        {
            if (!IsActive) return;
            Write("cancel " + ActiveButton + ": " + reason);
            Reset();
        }

        /// <summary>Advances the scroll timer; returns the wheel delta to send now (0 if none).</summary>
        public int Tick(double seconds)
        {
            return State == GestureState.Scrolling ? _scroll.Tick(seconds) : 0;
        }

        private void Reset()
        {
            State = GestureState.Idle;
            ActiveButton = GestureButton.None;
            _swipe = null;
            _scroll = null;
        }

        private void Write(string message)
        {
            var log = Log;
            if (log != null) log(message);
        }
    }
}
