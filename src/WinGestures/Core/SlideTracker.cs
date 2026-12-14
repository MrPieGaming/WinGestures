using System;

namespace WinGestures.Core
{
    /// <summary>
    /// The constants of the macOS-style desktop slide. The timing comes from a 30 fps recording of
    /// macOS trackpad Space switches (see docs/research/macos-space-swipe.md, section 9.4); the
    /// rest are starting values to tune by feel.
    /// </summary>
    public static class SlideCurve
    {
        /// <summary>
        /// After release, the distance left shrinks exponentially with this time constant, in
        /// seconds: measured on macOS as 0.77 of the remaining distance kept every 1/30 s
        /// (0.124–0.129 s per switch), with no overshoot.
        /// </summary>
        public const double SettleTimeConstant = 0.127;

        /// <summary>The dark gap between two desktops, as a fraction of the monitor width (measured: 5.7%).</summary>
        public const double GapFraction = 0.057;

        /// <summary>One full desktop of slide takes this many times the Swipe distance of mouse travel.</summary>
        public const double TravelPerSwipeDistance = 3.0;

        /// <summary>Logical pixels of movement before the direction is decided (sideways = slide, up = Task View).</summary>
        public const double LockDistance = 12;

        /// <summary>How far, as a fraction of the screen, the slide stretches where there is no desktop to go to.</summary>
        public const double RubberBandLimit = 0.12;

        /// <summary>How far, as a fraction of the screen, the slide stretches past the next desktop.</summary>
        public const double OvershootLimit = 0.04;

        /// <summary>A release at least this fast (desktops per second) towards the next desktop commits the switch.</summary>
        public const double FlickSpeed = 2.0;

        /// <summary>A flick commits only after at least this much progress.</summary>
        public const double MinFlickProgress = 0.03;

        /// <summary>Seconds of movement used to measure the speed at release.</summary>
        public const double VelocityWindow = 0.05;

        /// <summary>
        /// The real desktop switch happens under the overlay when the slide passes this point, and
        /// is undone below <see cref="SwitchBackAt"/>, so Chromium-based apps stop being frozen on
        /// the larger part of the screen.
        /// </summary>
        public const double SwitchForwardAt = 0.55, SwitchBackAt = 0.45;

        /// <summary>The slide is finished when less than this many physical pixels are left.</summary>
        public const double SettledPixels = 1.0;

        /// <summary>Stretch with a soft limit: slope 1 at 0, approaching <paramref name="limit"/>.</summary>
        public static double RubberBand(double x, double limit)
        {
            if (x <= 0 || limit <= 0) return 0;
            return limit * (1 - Math.Exp(-x / limit));
        }

        /// <summary>Position <paramref name="elapsed"/> seconds after release on the way from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public static double Settle(double from, double to, double elapsed)
        {
            if (elapsed <= 0) return from;
            return to + (from - to) * Math.Exp(-elapsed / SettleTimeConstant);
        }
    }

    /// <summary>
    /// Follows one horizontal Back swipe as a slide between desktops: progress follows the mouse
    /// 1:1 while Back is held, and settles exponentially to the next desktop or back after release.
    /// Progress is measured towards <see cref="Direction"/>: 0 = the current desktop fills the
    /// screen, 1 = the next one does. Time is in seconds on any monotonic clock. Pure logic, not
    /// thread-safe.
    /// </summary>
    public sealed class SlideTracker
    {
        private const int MaxSamples = 256; // about 0.25 s at a 1000 Hz mouse

        private readonly double _travel;
        private readonly double _sign; // converts mouse x movement into progress towards Direction
        private readonly double _commitProgress;
        private readonly double[] _sampleTime = new double[MaxSamples];
        private readonly double[] _sampleRaw = new double[MaxSamples];
        private int _sampleCount, _sampleNext;
        private double _sum;
        private double _releaseTime, _releaseProgress;

        /// <param name="direction">+1 to slide towards the desktop on the right, -1 towards the one on the left.</param>
        /// <param name="travelPixels">Mouse movement, in physical pixels, for one full desktop.</param>
        /// <param name="invert">The Invert desktop direction setting.</param>
        /// <param name="hasTarget">False when there is no desktop in that direction: the slide only stretches.</param>
        /// <param name="commitProgress">Progress at release from which the switch is made.</param>
        public SlideTracker(int direction, double travelPixels, bool invert, bool hasTarget, double commitProgress)
        {
            if (direction != 1 && direction != -1) throw new ArgumentOutOfRangeException("direction");
            if (!(travelPixels > 0)) throw new ArgumentOutOfRangeException("travelPixels");
            Direction = direction;
            HasTarget = hasTarget;
            _travel = travelPixels;
            // Natural direction: moving the mouse left (negative x) brings in the desktop on the right.
            _sign = (invert ? 1.0 : -1.0) * direction;
            _commitProgress = Math.Max(0.05, Math.Min(0.95, commitProgress));
        }

        /// <summary>
        /// The direction a horizontal movement asks for: +1 = the desktop on the right, -1 = the one
        /// on the left (natural by default: moving left brings in the desktop on the right).
        /// </summary>
        public static int DirectionFor(double dx, bool invert)
        {
            bool towardsRight = (dx < 0) != invert;
            return towardsRight ? 1 : -1;
        }

        /// <summary>The commit point that makes the total movement for a switch equal the Swipe distance.</summary>
        public static double CommitProgressFor(double swipeDistancePixels, double lockDistancePixels, double travelPixels)
        {
            if (!(travelPixels > 0)) return 0.3;
            return (swipeDistancePixels - lockDistancePixels) / travelPixels;
        }

        public int Direction { get; private set; }

        public bool HasTarget { get; private set; }

        public bool IsReleased { get; private set; }

        /// <summary>Where the slide goes after release: 1 = the next desktop, 0 = back.</summary>
        public double Target { get; private set; }

        public double ReleaseTime { get { return _releaseTime; } }

        /// <summary>The speed at release, in desktops per second towards <see cref="Direction"/>.</summary>
        public double ReleaseVelocity { get; private set; }

        public double CommitProgress { get { return _commitProgress; } }

        /// <summary>Progress from the mouse alone, before any stretch is applied.</summary>
        public double RawProgress { get { return _sign * _sum / _travel; } }

        /// <summary>Adds horizontal mouse movement (physical pixels) at time <paramref name="time"/>. Ignored after release.</summary>
        public void AddMovement(double dx, double time)
        {
            if (IsReleased || double.IsNaN(dx) || double.IsInfinity(dx)) return;
            _sum += dx;
            AddSample(time, RawProgress);
        }

        /// <summary>The displayed progress for a given raw progress while Back is held.</summary>
        public double Shape(double raw)
        {
            if (raw < 0) return -SlideCurve.RubberBand(-raw, SlideCurve.RubberBandLimit); // the other side is not prepared
            if (!HasTarget) return SlideCurve.RubberBand(raw, SlideCurve.RubberBandLimit);
            if (raw > 1) return 1 + SlideCurve.RubberBand(raw - 1, SlideCurve.OvershootLimit);
            return raw;
        }

        /// <summary>
        /// Back was released at <paramref name="time"/>: decides whether to switch and starts the
        /// settle. <paramref name="cancel"/> forces a return to the current desktop.
        /// Returns the target (1 = switch, 0 = back).
        /// </summary>
        public double Release(double time, bool cancel = false)
        {
            if (IsReleased) return Target;
            AddSample(time, RawProgress);
            double raw = RawProgress;
            double v = EstimateVelocity(time);
            ReleaseVelocity = v;
            bool commit = !cancel && HasTarget
                && ((raw >= _commitProgress && v > -SlideCurve.FlickSpeed)
                    || (v >= SlideCurve.FlickSpeed && raw >= SlideCurve.MinFlickProgress));
            _releaseProgress = Shape(raw);
            _releaseTime = time;
            Target = commit ? 1 : 0;
            IsReleased = true;
            return Target;
        }

        /// <summary>The displayed progress at <paramref name="time"/>.</summary>
        public double ProgressAt(double time)
        {
            if (!IsReleased) return Shape(RawProgress);
            return SlideCurve.Settle(_releaseProgress, Target, time - _releaseTime);
        }

        /// <summary>True when the slide has been released and is within <see cref="SlideCurve.SettledPixels"/> of its target.</summary>
        public bool IsSettledAt(double time, double pixelsPerDesktop)
        {
            if (!IsReleased) return false;
            double left = Math.Abs(ProgressAt(time) - Target) * Math.Max(1, pixelsPerDesktop);
            return left < SlideCurve.SettledPixels;
        }

        private void AddSample(double time, double raw)
        {
            _sampleTime[_sampleNext] = time;
            _sampleRaw[_sampleNext] = raw;
            _sampleNext = (_sampleNext + 1) % MaxSamples;
            if (_sampleCount < MaxSamples) _sampleCount++;
        }

        /// <summary>Least-squares slope of progress over the last <see cref="SlideCurve.VelocityWindow"/> seconds.</summary>
        private double EstimateVelocity(double now)
        {
            double n = 0, st = 0, sp = 0, stt = 0, stp = 0;
            for (int i = 0; i < _sampleCount; i++)
            {
                int k = (_sampleNext - 1 - i + MaxSamples) % MaxSamples;
                double t = _sampleTime[k] - now;
                if (t < -SlideCurve.VelocityWindow) break;
                double p = _sampleRaw[k];
                n++;
                st += t;
                sp += p;
                stt += t * t;
                stp += t * p;
            }
            if (n < 2) return 0;
            double den = n * stt - st * st;
            if (den <= 1e-12) return 0;
            double slope = (n * stp - st * sp) / den;
            return double.IsNaN(slope) || double.IsInfinity(slope) ? 0 : slope;
        }
    }
}
