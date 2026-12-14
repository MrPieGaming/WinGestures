namespace WinGestures.Core
{
    public enum MouseEventKind
    {
        Move,
        XButtonDown,
        XButtonUp,
        /// <summary>Left, right or middle button pressed.</summary>
        OtherButtonDown,
        /// <summary>Anything else: other button releases, wheel...</summary>
        Other,
    }

    /// <summary>What the hook should tell the worker thread about an event.</summary>
    public enum HookNotify
    {
        None,
        ButtonDown,
        ButtonUp,
        Move,
        /// <summary>The active gesture was cancelled by another button press.</summary>
        Cancel,
        /// <summary>One of our own heartbeat moves arrived: the hook is alive.</summary>
        Heartbeat,
    }

    public struct HookDecision
    {
        public HookDecision(bool swallow, HookNotify notify)
        {
            Swallow = swallow;
            Notify = notify;
        }

        /// <summary>True: block the event. False: pass it on untouched.</summary>
        public bool Swallow { get; private set; }

        public HookNotify Notify { get; private set; }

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
        public HookDecision Decide(MouseEventKind kind, GestureButton button, bool ownInjected, bool heartbeat)
        {
            if (ownInjected)
            {
                // Our own synthetic input is never interpreted. Heartbeats are swallowed so the
                // 1 px they carry never moves the pointer.
                return heartbeat ? new HookDecision(true, HookNotify.Heartbeat) : HookDecision.PassThrough;
            }

            switch (kind)
            {
                case MouseEventKind.Move:
                    if (_freezePointer && _active != GestureButton.None) return new HookDecision(true, HookNotify.Move);
                    return HookDecision.PassThrough;

                case MouseEventKind.XButtonDown:
                    if (!_enabled || button == GestureButton.None) return HookDecision.PassThrough;
                    lock (_gate)
                    {
                        // Same button again while active means its release was missed: restart.
                        if (_active == GestureButton.None || _active == button)
                        {
                            _active = button;
                            _freezePointer = true;
                            SetSwallowUp(button, true);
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

                case MouseEventKind.OtherButtonDown:
                    if (_active == GestureButton.None) return HookDecision.PassThrough;
                    // Probably a missed release: give the pointer back and let the click through.
                    Cancel();
                    return new HookDecision(false, HookNotify.Cancel);

                default:
                    return HookDecision.PassThrough;
            }
        }

        /// <summary>Stops holding the pointer for the given gesture (after a swipe has fired).</summary>
        public void ReleasePointer(GestureButton button)
        {
            lock (_gate)
            {
                if (_active == button) _freezePointer = false;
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
