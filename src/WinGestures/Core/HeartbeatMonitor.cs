namespace WinGestures.Core
{
    public enum HeartbeatStatus
    {
        Ok,
        /// <summary>Time to inject another heartbeat.</summary>
        SendNow,
        /// <summary>A heartbeat was not seen by the hook in time: the hook is gone or blind.</summary>
        Lost,
    }

    /// <summary>
    /// While a gesture is held, the worker injects a tagged heartbeat move every
    /// <see cref="Interval"/> seconds and the hook counts the ones it sees. If one is not seen
    /// within <see cref="Timeout"/>, Windows has dropped the hook (or input is going to a
    /// desktop or window we cannot see, like the lock screen), so the gesture must stop.
    /// Pure logic; times are in seconds from any monotonic clock.
    /// </summary>
    public sealed class HeartbeatMonitor
    {
        private long _sent;
        private long _lastAck;
        private double _lastSend;
        private double _pendingSince = -1;

        public HeartbeatMonitor(double interval = 0.5, double timeout = 1.5)
        {
            Interval = interval;
            Timeout = timeout;
        }

        public double Interval { get; private set; }
        public double Timeout { get; private set; }

        /// <summary>Call when a gesture starts.</summary>
        public void Start(double now, long acknowledged)
        {
            _sent = acknowledged;
            _lastAck = acknowledged;
            _lastSend = now;
            _pendingSince = -1;
        }

        /// <param name="now">Current time.</param>
        /// <param name="acknowledged">Total heartbeats the hook has seen so far.</param>
        public HeartbeatStatus Update(double now, long acknowledged)
        {
            if (acknowledged != _lastAck)
            {
                _lastAck = acknowledged;
                _pendingSince = acknowledged >= _sent ? -1 : _lastSend;
            }
            if (_pendingSince >= 0 && now - _pendingSince > Timeout) return HeartbeatStatus.Lost;
            return now - _lastSend >= Interval ? HeartbeatStatus.SendNow : HeartbeatStatus.Ok;
        }

        public void MarkSent(double now)
        {
            _sent++;
            _lastSend = now;
            if (_pendingSince < 0) _pendingSince = now;
        }
    }
}
