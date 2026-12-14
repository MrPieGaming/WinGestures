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
        /// <summary>A sideways Back swipe became a slide; <see cref="GestureAction.Amount"/> is the x movement so far.</summary>
        SlideStart,
        /// <summary>The slide moved; <see cref="GestureAction.Amount"/> is the x movement in physical pixels.</summary>
        SlideMove,
        /// <summary>Back was released during a slide.</summary>
        SlideEnd,
    }

    public struct GestureAction
    {
        public GestureAction(GestureActionKind kind, GestureButton button, double amount = 0)
        {
            Kind = kind;
            Button = button;
            Amount = amount;
        }

        public GestureActionKind Kind { get; private set; }
        public GestureButton Button { get; private set; }

        /// <summary>Horizontal movement for <see cref="GestureActionKind.SlideStart"/> and <see cref="GestureActionKind.SlideMove"/>.</summary>
        public double Amount { get; private set; }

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
        /// <summary>Back held and moved sideways: the desktops slide with the mouse until release.</summary>
        Sliding,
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
        private bool _slideAllowed;
        private double _lockDistance, _lockDx, _lockDy;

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
            ButtonDown(button, settings, dpiScale, false, output);
        }

        /// <summary>
        /// A gesture button went down. With <paramref name="allowSlide"/>, a Back swipe that is
        /// mostly sideways after <see cref="SlideCurve.LockDistance"/> becomes a slide
        /// (<see cref="GestureState.Sliding"/>) instead of a one-shot switch.
        /// </summary>
        public void ButtonDown(GestureButton button, GestureSettings settings, double dpiScale, bool allowSlide, IList<GestureAction> output)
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
                double scale = dpiScale > 0 && !double.IsNaN(dpiScale) ? dpiScale : 1.0;
                _slideAllowed = allowSlide;
                _lockDistance = Math.Min(SlideCurve.LockDistance * scale, _swipe.ThresholdPixels);
                _lockDx = _lockDy = 0;
                Write("Back down, swipe distance " + _swipe.ThresholdPixels.ToString("0") + " px" + (allowSlide ? ", slide on" : ""));
            }
            else
            {
                _scroll = new ScrollModel(settings, dpiScale);
                State = GestureState.Scrolling;
                Write("Forward down, dead zone " + _scroll.DeadZonePixels.ToString("0") + " px");
            }
        }

        /// <summary>Pointer movement relative to the anchor since the last event, in physical pixels.</summary>
        public void Move(double dx, double dy, IList<GestureAction> output)
        {
            switch (State)
            {
                case GestureState.Swiping:
                    // The recognizer always sees the movement, so a slide that cannot be shown
                    // continues as a normal swipe (see SlideUnavailable).
                    var r = _swipe.AddMovement(dx, dy);
                    if (_slideAllowed)
                    {
                        _lockDx += dx;
                        _lockDy += dy;
                        if (_lockDx * _lockDx + _lockDy * _lockDy >= _lockDistance * _lockDistance)
                        {
                            _slideAllowed = false; // decided: a slide now, or a normal swipe for the rest of the press
                            if (Math.Abs(_lockDx) > Math.Abs(_lockDy))
                            {
                                State = GestureState.Sliding;
                                Write("sideways: slide");
                                output.Add(new GestureAction(GestureActionKind.SlideStart, GestureButton.Back, _lockDx));
                                return;
                            }
                        }
                    }
                    if (r != SwipeResult.None) Decide(r, output);
                    return;
                case GestureState.Sliding:
                    if (dx != 0) output.Add(new GestureAction(GestureActionKind.SlideMove, GestureButton.Back, dx));
                    return;
                case GestureState.Scrolling:
                    bool wasScrolling = _scroll.HasLeftDeadZone;
                    _scroll.AddMovement(dy);
                    if (!wasScrolling && _scroll.HasLeftDeadZone) Write("left dead zone: drag scrolling");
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
            if (State == GestureState.Sliding) output.Add(new GestureAction(GestureActionKind.SlideEnd, button));
            Reset();
        }

        /// <summary>
        /// The slide could not be shown (no overlay, desktop interface unavailable): the press
        /// continues as a normal swipe, which already has all the movement so far.
        /// </summary>
        public void SlideUnavailable(IList<GestureAction> output)
        {
            if (State != GestureState.Sliding) return;
            Write("slide unavailable, normal swipe");
            State = GestureState.Swiping;
            _slideAllowed = false;
            // One large movement can already have reached the swipe distance.
            if (_swipe.Result != SwipeResult.None) Decide(_swipe.Result, output);
        }

        private void Decide(SwipeResult r, IList<GestureAction> output)
        {
            State = GestureState.SwipeDone;
            Write("swipe " + r);
            switch (r)
            {
                case SwipeResult.TaskView: output.Add(new GestureAction(GestureActionKind.TaskView, GestureButton.Back)); break;
                case SwipeResult.DesktopLeft: output.Add(new GestureAction(GestureActionKind.DesktopLeft, GestureButton.Back)); break;
                case SwipeResult.DesktopRight: output.Add(new GestureAction(GestureActionKind.DesktopRight, GestureButton.Back)); break;
            }
            // The pointer stays held at the anchor until Back is released.
        }

        /// <summary>Abandons the current gesture without any action (lock, sleep, disable, lost hook...).</summary>
        public void Cancel(string reason)
        {
            if (!IsActive) return;
            Write("cancel " + ActiveButton + ": " + reason);
            Reset();
        }

        /// <summary>Called by the scroll timer; returns the wheel delta to send now (0 if none).</summary>
        public int Tick()
        {
            return State == GestureState.Scrolling ? _scroll.Tick() : 0;
        }

        private void Reset()
        {
            State = GestureState.Idle;
            ActiveButton = GestureButton.None;
            _swipe = null;
            _scroll = null;
            _slideAllowed = false;
        }

        private void Write(string message)
        {
            var log = Log;
            if (log != null) log(message);
        }
    }
}
