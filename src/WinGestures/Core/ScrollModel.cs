using System;
using System.Collections.Generic;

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

        /// <summary>
        /// Wheel units per logical pixel of mouse movement at 100 % speed. 2 units per pixel moves
        /// a typical web page about 1.7 px per pixel of mouse travel.
        /// </summary>
        public const double BaseUnitsPerPixel = 2.0;

        private readonly double _deadZone;        // physical pixels
        private readonly double _unitsPerPixel;   // wheel units per physical pixel
        private readonly bool _invert;

        private double _travel;     // vertical distance from the press point, until the dead zone is left
        private double _pending;    // wheel units from movement not yet sent, including the carried fraction

        public ScrollModel(GestureSettings settings, double dpiScale)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            var s = settings.Clone().Normalize();
            double scale = dpiScale > 0 && !double.IsNaN(dpiScale) ? dpiScale : 1.0;
            _deadZone = s.DeadZone * scale;
            _unitsPerPixel = BaseUnitsPerPixel * s.ScrollSpeedPercent / 100.0 / scale;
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
            units = _invert ? units : -units;

            // Direction reversed: drop the fraction carried for the old direction.
            if (_pending != 0 && Math.Sign(_pending) != Math.Sign(units) && Math.Abs(_pending) < 1) _pending = 0;
            _pending += units;
        }

        /// <summary>
        /// Returns the whole wheel units to send now for the movement since the last tick and
        /// carries the fraction. Nothing is capped or queued beyond this, so the page moves exactly
        /// as far as the mouse did and never keeps going after it stops.
        /// </summary>
        public int Tick()
        {
            int delta = (int)Math.Truncate(_pending);
            _pending -= delta;
            return delta;
        }

        /// <summary>
        /// Splits a delta into wheel events that are each smaller than one notch, so even a very
        /// fast drag arrives as smooth, high-resolution scrolling.
        /// </summary>
        public static IList<int> SplitIntoEvents(int delta)
        {
            var events = new List<int>();
            if (delta == 0) return events;
            int sign = Math.Sign(delta);
            int remaining = Math.Abs(delta);
            int count = (remaining + MaxDeltaPerEvent - 1) / MaxDeltaPerEvent;
            for (int i = 0; i < count; i++)
            {
                // Spread evenly: e.g. 200 becomes 100 + 100, not 119 + 81.
                int part = remaining / (count - i);
                events.Add(sign * part);
                remaining -= part;
            }
            return events;
        }
    }
}
