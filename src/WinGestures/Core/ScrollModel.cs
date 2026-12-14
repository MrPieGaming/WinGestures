using System;

namespace WinGestures.Core
{
    /// <summary>
    /// Drag scrolling while Forward is held: vertical mouse movement scrolls the page in
    /// proportion, like a finger, and scrolling stops when the mouse stops. Movement is turned
    /// into small wheel deltas that a timer flushes. Pure logic, no Win32.
    /// </summary>
    public sealed class ScrollModel
    {
        /// <summary>One wheel notch.</summary>
        public const int WheelDelta = 120;

        /// <summary>Largest delta sent in a single wheel event; always below one notch.</summary>
        public const int MaxDeltaPerEvent = WheelDelta - 1;

        /// <summary>Longest time step a single tick may account for (limits the per-tick cap after a stall).</summary>
        public const double MaxTickSeconds = 0.05;

        /// <summary>
        /// Wheel units per logical pixel of mouse movement at 100 % speed. 2 units per pixel moves
        /// a typical web page about 1.7 px per pixel of mouse travel.
        /// </summary>
        public const double BaseUnitsPerPixel = 2.0;

        private readonly double _deadZone;        // physical pixels
        private readonly double _unitsPerPixel;   // wheel units per physical pixel
        private readonly double _maxUnitsPerSecond;
        private readonly bool _invert;

        private double _travel;     // vertical distance from the press point, until the dead zone is left
        private double _pending;    // wheel units from movement not yet sent
        private double _remainder;  // fraction carried between wheel events

        public ScrollModel(GestureSettings settings, double dpiScale)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            var s = settings.Clone().Normalize();
            double scale = dpiScale > 0 && !double.IsNaN(dpiScale) ? dpiScale : 1.0;
            _deadZone = s.DeadZone * scale;
            _unitsPerPixel = BaseUnitsPerPixel * s.ScrollSpeedPercent / 100.0 / scale;
            _maxUnitsPerSecond = s.MaxScrollSpeed * WheelDelta;
            _invert = s.InvertScroll;
        }

        public double DeadZonePixels { get { return _deadZone; } }

        /// <summary>Wheel units produced per physical pixel of vertical movement.</summary>
        public double UnitsPerPixel { get { return _unitsPerPixel; } }

        /// <summary>
        /// True once the pointer has moved further than the dead zone from where Forward was
        /// pressed. From then on every movement scrolls; before it, the press is still a click.
        /// </summary>
        public bool HasLeftDeadZone { get; private set; }

        /// <summary>Adds pointer movement (physical pixels, positive = down).</summary>
        public void AddMovement(double dy)
        {
            if (double.IsNaN(dy) || double.IsInfinity(dy) || dy == 0) return;
            if (!HasLeftDeadZone)
            {
                _travel += dy;
                if (Math.Abs(_travel) <= _deadZone) return;
                HasLeftDeadZone = true;
                // Only the part beyond the dead zone scrolls, so scrolling starts without a jump.
                dy = _travel - Math.Sign(_travel) * _deadZone;
            }
            // Mouse down scrolls down, which is a negative wheel delta.
            double units = dy * _unitsPerPixel;
            _pending += _invert ? units : -units;
        }

        /// <summary>
        /// Returns the whole wheel units to send now (|result| &lt; 120) for the movement since
        /// the last tick, carrying fractions. Movement beyond the speed cap is dropped rather than
        /// queued, so the page never keeps moving after the mouse stops.
        /// </summary>
        public int Tick(double seconds)
        {
            if (double.IsNaN(seconds) || seconds <= 0) return 0;
            if (seconds > MaxTickSeconds) seconds = MaxTickSeconds;

            double budget = _maxUnitsPerSecond * seconds;
            double take = Math.Max(-budget, Math.Min(budget, _pending));
            _pending = 0;
            if (take == 0) return 0;

            // Direction reversed: discard the fraction carried for the old direction.
            if (_remainder != 0 && Math.Sign(_remainder) != Math.Sign(take)) _remainder = 0;

            _remainder += take;
            int delta = (int)Math.Truncate(_remainder);
            if (delta > MaxDeltaPerEvent) delta = MaxDeltaPerEvent;
            else if (delta < -MaxDeltaPerEvent) delta = -MaxDeltaPerEvent;
            _remainder -= delta;
            if (_remainder >= 1) _remainder = 0.999;
            else if (_remainder <= -1) _remainder = -0.999;
            return delta;
        }
    }
}
