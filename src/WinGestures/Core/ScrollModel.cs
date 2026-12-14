using System;

namespace WinGestures.Core
{
    /// <summary>
    /// Anchor scrolling: tracks the vertical offset of the pointer from the anchor and turns it
    /// into a stream of small wheel deltas over time. The offset is clamped at the full-speed
    /// distance, which means the anchor follows the pointer beyond it, so moving back responds
    /// at once. Pure logic, no Win32.
    /// </summary>
    public sealed class ScrollModel
    {
        /// <summary>One wheel notch.</summary>
        public const int WheelDelta = 120;

        /// <summary>Largest delta sent in a single wheel event; always below one notch.</summary>
        public const int MaxDeltaPerEvent = WheelDelta - 1;

        /// <summary>Longest time step a single tick may account for, so a stalled timer never causes a burst.</summary>
        public const double MaxTickSeconds = 0.05;

        /// <summary>
        /// Notches per second at 1 logical pixel beyond the dead zone (before the exponent), at 100 % speed.
        /// With <see cref="Exponent"/> this gives about 0.4 notches/s at 10 px, 1.8 at 30 px and 4.8 at 60 px.
        /// </summary>
        public const double BaseGain = 0.0154;

        /// <summary>Speed grows with distance to this power: precise near the anchor, but quick to respond.</summary>
        public const double Exponent = 1.4;

        private readonly double _scale;
        private readonly double _deadZone;      // physical pixels
        private readonly double _gain;          // notches/s per logical px^Exponent
        private readonly double _maxSpeed;      // notches/s
        private readonly double _maxDistance;   // physical pixels from the anchor
        private readonly bool _invert;

        private double _offset;     // physical pixels, positive = below the anchor
        private double _remainder;  // fractional wheel units carried between ticks

        public ScrollModel(GestureSettings settings, double dpiScale)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            var s = settings.Clone().Normalize();
            _scale = dpiScale > 0 && !double.IsNaN(dpiScale) ? dpiScale : 1.0;
            _deadZone = s.DeadZone * _scale;
            _gain = BaseGain * s.ScrollSpeedPercent / 100.0;
            _maxSpeed = s.MaxScrollSpeed;
            _invert = s.InvertScroll;
            // Distance (beyond the dead zone) at which the speed reaches the cap.
            double logicalAtMax = Math.Pow(_maxSpeed / _gain, 1.0 / Exponent);
            _maxDistance = _deadZone + logicalAtMax * _scale;
        }

        /// <summary>Current offset from the anchor in physical pixels; positive is below.</summary>
        public double Offset { get { return _offset; } }

        /// <summary>Offset at which maximum speed is reached; the offset is clamped to this.</summary>
        public double MaxDistance { get { return _maxDistance; } }

        public double DeadZonePixels { get { return _deadZone; } }

        public bool InDeadZone { get { return Math.Abs(_offset) <= _deadZone; } }

        /// <summary>True once the pointer has left the dead zone at least once during this press.</summary>
        public bool HasLeftDeadZone { get; private set; }

        /// <summary>Adds pointer movement (physical pixels, positive = down).</summary>
        public void AddMovement(double dy)
        {
            if (double.IsNaN(dy) || double.IsInfinity(dy)) return;
            _offset += dy;
            if (_offset > _maxDistance) _offset = _maxDistance;
            else if (_offset < -_maxDistance) _offset = -_maxDistance;
            if (!InDeadZone) HasLeftDeadZone = true;
        }

        /// <summary>
        /// Signed scroll velocity in wheel units per second. Positive scrolls up (content moves down),
        /// matching the sign of WM_MOUSEWHEEL.
        /// </summary>
        public double Velocity
        {
            get
            {
                double d = Math.Abs(_offset) - _deadZone;
                if (d <= 0) return 0;
                double logical = d / _scale;
                double notches = Math.Min(_maxSpeed, _gain * Math.Pow(logical, Exponent));
                // Pointer below the anchor scrolls down, which is a negative wheel delta.
                double sign = _offset > 0 ? -1 : 1;
                if (_invert) sign = -sign;
                return sign * notches * WheelDelta;
            }
        }

        /// <summary>
        /// Advances time and returns the whole wheel units to send now (|result| &lt; 120), carrying
        /// the fraction to the next tick. Returns 0 inside the dead zone and drops any remainder,
        /// so there is no momentum.
        /// </summary>
        public int Tick(double seconds)
        {
            if (double.IsNaN(seconds) || seconds <= 0) return 0;
            if (seconds > MaxTickSeconds) seconds = MaxTickSeconds;

            double v = Velocity;
            if (v == 0)
            {
                _remainder = 0;
                return 0;
            }

            // Direction reversed: discard what was carried for the old direction.
            if (_remainder != 0 && Math.Sign(_remainder) != Math.Sign(v)) _remainder = 0;

            _remainder += v * seconds;
            int delta = (int)Math.Truncate(_remainder);
            if (delta > MaxDeltaPerEvent) delta = MaxDeltaPerEvent;
            else if (delta < -MaxDeltaPerEvent) delta = -MaxDeltaPerEvent;
            _remainder -= delta;
            // Never let a backlog build up.
            if (_remainder > MaxDeltaPerEvent) _remainder = MaxDeltaPerEvent;
            else if (_remainder < -MaxDeltaPerEvent) _remainder = -MaxDeltaPerEvent;
            return delta;
        }
    }
}
