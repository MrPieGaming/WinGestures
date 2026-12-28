namespace WinGestures.Core
{
    public enum MouseEventKind
    {
        Move,
        XButtonDown,
        XButtonUp,
        /// <summary>Left, right or middle button pressed.</summary>
        OtherButtonDown,
        /// <summary>Vertical or horizontal wheel input.</summary>
        Wheel,
        /// <summary>Anything else, including other button releases.</summary>
        Other,
    }

    /// <summary>What the hook should tell the worker thread about an event.</summary>
    public enum HookNotify
    {
        None,
        ButtonDown,
        ButtonUp,
        Move,
        /// <summary>Another button or wheel input cancelled the active gesture.</summary>
        Cancel,
        /// <summary>One of our own heartbeat moves arrived: the hook is alive.</summary>
        Heartbeat,
    }

    public struct HookDecision
    {
        public HookDecision(bool swallow, HookNotify notify, ushort holdId = 0)
        {
            Swallow = swallow;
            Notify = notify;
            HoldId = holdId;
        }

        /// <summary>True: block the event. False: pass it on untouched.</summary>
        public bool Swallow { get; private set; }

        public HookNotify Notify { get; private set; }

        /// <summary>On Forward down, the ID to tag this hold's wheel batches with.</summary>
        public ushort HoldId { get; private set; }

        public static readonly HookDecision PassThrough = new HookDecision(false, HookNotify.None);
    }

    /// <summary>
    /// The decision the low-level hook callback makes for each event: swallow or pass, and what to
    /// queue for the worker. Deliberately tiny so the callback stays fast. Thread-safe: the hook
    /// thread calls <see cref="Decide"/>, the worker calls <see cref="ReleasePointer"/> and
    /// <see cref="Cancel"/>.
    /// </summary>
    public sealed class HookFilter
    {
        private readonly object _gate = new object();
        private volatile bool _enabled = true;
        private volatile GestureButton _active = GestureButton.None;
        private volatile bool _freezePointer;
        private bool _swallowUpBack, _swallowUpForward;
        // Keep the sequence across cancellation and hook resets. Low words 0..2 are reserved
        // for ordinary injected input, heartbeat and foreground permission.
        private ushort _forwardHoldId = 2;

        public bool Enabled
        {
            get { return _enabled; }
            set { _enabled = value; }
        }

        public GestureButton Active { get { return _active; } }

        /// <summary>True while pointer movement is being held at the anchor.</summary>
        public bool PointerFrozen { get { return _freezePointer; } }

        /// <param name="kind">Event type.</param>
        /// <param name="button">For X button events: which one.</param>
        /// <param name="ownInjected">The event carries our own injection tag.</param>
        /// <param name="heartbeat">The event is one of our heartbeat moves.</param>
        /// <param name="wheelHoldId">For our wheel events, the originating Forward hold.</param>
        public HookDecision Decide(MouseEventKind kind, GestureButton button, bool ownInjected, bool heartbeat, ushort wheelHoldId = 0)
        {
            if (ownInjected)
            {
                // A batch may still be in flight after a release and another Forward press.
                if (kind == MouseEventKind.Wheel)
                {
                    lock (_gate)
                        return new HookDecision(_active != GestureButton.Forward || wheelHoldId != _forwardHoldId, HookNotify.None);
                }
                // Swallow heartbeats so the 1 px they carry never moves the pointer.
                return heartbeat ? new HookDecision(true, HookNotify.Heartbeat) : HookDecision.PassThrough;
            }

            switch (kind)
            {
                case MouseEventKind.Move:
                    if (_active == GestureButton.None) return HookDecision.PassThrough;
                    // Back holds the pointer still; Forward lets it move. Either way the worker
                    // gets the position.
                    return new HookDecision(_freezePointer, HookNotify.Move);

                case MouseEventKind.XButtonDown:
                    if (!_enabled || button == GestureButton.None) return HookDecision.PassThrough;
                    lock (_gate)
                    {
                        // Same button again while active means its release was missed: restart.
                        if (_active == GestureButton.None || _active == button)
                        {
                            _active = button;
                            // Swipes hold the pointer still; anchor scrolling lets it move freely.
                            _freezePointer = button == GestureButton.Back;
                            SetSwallowUp(button, true);
                            if (button == GestureButton.Forward)
                            {
                                _forwardHoldId = (ushort)(_forwardHoldId == ushort.MaxValue ? 3 : _forwardHoldId + 1);
                                return new HookDecision(true, HookNotify.ButtonDown, _forwardHoldId);
                            }
                            return new HookDecision(true, HookNotify.ButtonDown);
                        }
                        // The other thumb button while a gesture runs: leave it alone entirely.
                        SetSwallowUp(button, false);
                        return HookDecision.PassThrough;
                    }

                case MouseEventKind.XButtonUp:
                    if (button == GestureButton.None) return HookDecision.PassThrough;
                    lock (_gate)
                    {
                        if (!GetSwallowUp(button)) return HookDecision.PassThrough;
                        SetSwallowUp(button, false);
                        if (_active == button)
                        {
                            _active = GestureButton.None;
                            _freezePointer = false;
                        }
                        // Swallowed even after a cancel, so no stray release reaches the app.
                        return new HookDecision(true, HookNotify.ButtonUp);
                    }

                case MouseEventKind.Wheel:
                    // A lost Forward release can leave drag scrolling active. The user's
                    // wheel always passes through and takes priority over the drag.
                    if (_active != GestureButton.Forward) return HookDecision.PassThrough;
                    Cancel();
                    return new HookDecision(false, HookNotify.Cancel);

                case MouseEventKind.OtherButtonDown:
                    if (_active == GestureButton.None) return HookDecision.PassThrough;
                    // Probably a missed release: give the pointer back and let the click through.
                    Cancel();
                    return new HookDecision(false, HookNotify.Cancel);

                default:
                    return HookDecision.PassThrough;
            }
        }

        /// <summary>
        /// Ends the active gesture. The pending release of the button is still swallowed when it
        /// arrives, so the application never sees a release without a press.
        /// </summary>
        public void Cancel()
        {
            lock (_gate)
            {
                _active = GestureButton.None;
                _freezePointer = false;
            }
        }

        /// <summary>Forgets everything, including pending releases (used when the hook is (re)installed fresh).</summary>
        public void Reset()
        {
            lock (_gate)
            {
                _active = GestureButton.None;
                _freezePointer = false;
                _swallowUpBack = false;
                _swallowUpForward = false;
            }
        }

        private bool GetSwallowUp(GestureButton b)
        {
            return b == GestureButton.Back ? _swallowUpBack : _swallowUpForward;
        }

        private void SetSwallowUp(GestureButton b, bool value)
        {
            if (b == GestureButton.Back) _swallowUpBack = value;
            else if (b == GestureButton.Forward) _swallowUpForward = value;
        }
    }
}
