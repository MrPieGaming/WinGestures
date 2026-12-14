using System;

namespace WinGestures.Core
{
    public enum SwipeResult
    {
        /// <summary>Not decided yet.</summary>
        None,
        /// <summary>Swipe up: open Task View.</summary>
        TaskView,
        /// <summary>Go to the virtual desktop on the left.</summary>
        DesktopLeft,
        /// <summary>Go to the virtual desktop on the right.</summary>
        DesktopRight,
        /// <summary>Swipe down: recognised, but does nothing.</summary>
        Down,
    }

    /// <summary>
    /// Recognises one swipe per press from accumulated pointer movement. Pure logic, no Win32.
    /// </summary>
    public sealed class SwipeRecognizer
    {
        private readonly double _threshold;
        private readonly bool _invertDesktop;
        private double _dx, _dy;

        public SwipeRecognizer(GestureSettings settings, double dpiScale)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            var s = settings.Clone().Normalize();
            double scale = dpiScale > 0 && !double.IsNaN(dpiScale) ? dpiScale : 1.0;
            _threshold = s.SwipeDistance * scale;
            _invertDesktop = s.InvertDesktopDirection;
        }

        public double ThresholdPixels { get { return _threshold; } }

        public SwipeResult Result { get; private set; }

        /// <summary>
        /// Adds movement in physical pixels (positive x = right, positive y = down) and returns
        /// the result as soon as the swipe distance is reached. After that it keeps returning
        /// <see cref="SwipeResult.None"/>: one action per press.
        /// </summary>
        public SwipeResult AddMovement(double dx, double dy)
        {
            if (Result != SwipeResult.None) return SwipeResult.None;
            if (double.IsNaN(dx) || double.IsNaN(dy) || double.IsInfinity(dx) || double.IsInfinity(dy)) return SwipeResult.None;
            _dx += dx;
            _dy += dy;
            if (_dx * _dx + _dy * _dy < _threshold * _threshold) return SwipeResult.None;

            if (Math.Abs(_dx) > Math.Abs(_dy))
            {
                bool swipedLeft = _dx < 0;
                // Natural (default): swiping left pulls in the desktop on the right.
                bool goRight = swipedLeft != _invertDesktop;
                Result = goRight ? SwipeResult.DesktopRight : SwipeResult.DesktopLeft;
            }
            else
            {
                Result = _dy < 0 ? SwipeResult.TaskView : SwipeResult.Down;
            }
            return Result;
        }
    }
}
