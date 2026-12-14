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
        /// Time constant of the glide after release, in seconds. Measured on macOS: after a flick
        /// the distance left shrinks to 0.77 of itself every 1/30 s (0.124–0.129 s per switch),
        /// with no overshoot.
        /// </summary>
        public const double SettleTimeConstant = 0.127;

        /// <summary>The dark gap between two desktops, as a fraction of the monitor width (measured: 5.7%).</summary>
        public const double GapFraction = 0.057;

        /// <summary>Logical pixels of movement before the direction is decided (sideways = slide, up = Task View).</summary>
        public const double LockDistance = 12;

        /// <summary>How far, as a fraction of the screen, the slide stretches where there is no desktop to go to.</summary>
        public const double RubberBandLimit = 0.12;

        /// <summary>How far, as a fraction of the screen, the slide stretches past the next desktop.</summary>
        public const double OvershootLimit = 0.04;

        /// <summary>A slow release past this much of the slide goes to the next desktop.</summary>
        public const double CommitProgress = 0.5;

        /// <summary>
        /// A release at least this fast (desktops per second) towards the next desktop switches,
        /// once the mouse has moved the Swipe distance; this fast the other way goes back.
        /// </summary>
        public const double FlickSpeed = 0.5;

        /// <summary>Speed away from the target (desktops per second) that the glide still carries on with briefly.</summary>
        public const double MaxAwaySpeed = 3.0;

        /// <summary>Seconds of movement used to measure the speed at release.</summary>
        public const double VelocityWindow = 0.05;

        /// <summary>
        /// A pause this long (seconds) between the last movement and letting go of Back means the
        /// hand had stopped. Shorter pauses are normal: a flick often stops just before the button
        /// is released, so the speed of the last movement still counts.
        /// </summary>
        public const double StillAfter = 0.08;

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

        /// <summary>
        /// Position <paramref name="elapsed"/> seconds after release, gliding from
        /// <paramref name="from"/> to <paramref name="to"/>, starting at <paramref name="velocity"/>
        /// (per second): a critically damped spring with the measured time constant.
        ///
        /// Released at the speed of a macOS flick, this is exactly the measured exponential
        /// (0.77 of the distance kept per 1/30 s). Released slower, it starts at the hand's speed and
        /// speeds up smoothly instead of jumping. The start speed is capped at the flick speed, so
        /// it never overshoots.
        /// </summary>
        public static double Settle(double from, double to, double velocity, double elapsed)
        {
            if (elapsed <= 0) return from;
            double d0 = from - to;
            double v = ClampStartVelocity(d0, velocity);
            double tau = SettleTimeConstant;
            return to + (d0 + (v + d0 / tau) * elapsed) * Math.Exp(-elapsed / tau);
        }

        private static double ClampStartVelocity(double d0, double velocity)
        {
            if (double.IsNaN(velocity) || double.IsInfinity(velocity)) return 0;
            if (d0 == 0) return Math.Max(-MaxAwaySpeed, Math.Min(MaxAwaySpeed, velocity));
            double toward = d0 < 0 ? 1 : -1;             // sign of a movement towards the target
            double speedToward = velocity * toward;
            double fastest = Math.Abs(d0) / SettleTimeConstant; // the measured exponential's start speed
            if (speedToward > fastest) speedToward = fastest;
            if (speedToward < -MaxAwaySpeed) speedToward = -MaxAwaySpeed;
            return speedToward * toward;
        }
    }

    /// <summary>
    /// Follows one horizontal Back swipe as a slide between desktops: the desktops move exactly as
    /// far as the pointer would while Back is held, and glide to the next desktop or back after
    /// release. Progress is measured towards <see cref="Direction"/>: 0 = the current desktop fills
    /// the screen, 1 = the next one does. Time is in seconds on any monotonic clock. Pure logic,
    /// not thread-safe.
    /// </summary>
    public sealed class SlideTracker
    {
        private const int MaxSamples = 256; // about 0.25 s at a 1000 Hz mouse

        private readonly double _travel;
        private readonly double _sign; // converts mouse x movement into progress towards Direction
        private readonly double _minFlickProgress;
        private readonly double[] _sampleTime = new double[MaxSamples];
        private readonly double[] _sampleRaw = new double[MaxSamples];
        private int _sampleCount, _sampleNext;
        private double _sum;
        private double _releaseTime, _releaseProgress, _releaseGlideVelocity;

        /// <param name="direction">+1 to slide towards the desktop on the right, -1 towards the one on the left.</param>
        /// <param name="travelPixels">Mouse movement, in physical pixels, for one full desktop (the monitor width plus the gap: 1:1 with the pointer).</param>
        /// <param name="invert">The Invert desktop direction setting.</param>
        /// <param name="hasTarget">False when there is no desktop in that direction: the slide only stretches.</param>
        /// <param name="minFlickProgress">Progress a quick flick needs before it switches (the Swipe distance).</param>
        public SlideTracker(int direction, double travelPixels, bool invert, bool hasTarget, double minFlickProgress)
        {
            if (direction != 1 && direction != -1) throw new ArgumentOutOfRangeException("direction");
            if (!(travelPixels > 0)) throw new ArgumentOutOfRangeException("travelPixels");
            Direction = direction;
            HasTarget = hasTarget;
            _travel = travelPixels;
            // Natural direction: moving the mouse left (negative x) brings in the desktop on the right.
            _sign = (invert ? 1.0 : -1.0) * direction;
            _minFlickProgress = Math.Max(0, Math.Min(SlideCurve.CommitProgress, minFlickProgress));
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

        /// <summary>The mouse travel for one full desktop: a monitor of this width plus the gap, so the slide follows the pointer 1:1.</summary>
        public static double TravelFor(double monitorWidthPixels)
        {
            return monitorWidthPixels * (1 + SlideCurve.GapFraction);
        }

        public int Direction { get; private set; }

        public bool HasTarget { get; private set; }

        public bool IsReleased { get; private set; }

        /// <summary>Where the slide goes after release: 1 = the next desktop, 0 = back.</summary>
        public double Target { get; private set; }

        public double ReleaseTime { get { return _releaseTime; } }

        /// <summary>The speed at release, in desktops per second towards <see cref="Direction"/>.</summary>
        public double ReleaseVelocity { get; private set; }

        public double MinFlickProgress { get { return _minFlickProgress; } }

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
        /// glide. <paramref name="cancel"/> forces a return to the current desktop.
        /// Returns the target (1 = switch, 0 = back).
        /// </summary>
        public double Release(double time, bool cancel = false)
        {
            if (IsReleased) return Target;
            double raw = RawProgress;
            double pause;
            double v = EstimateVelocity(time, out pause);
            ReleaseVelocity = v;
            bool flickForward = v >= SlideCurve.FlickSpeed && raw >= _minFlickProgress;
            bool flickBack = v <= -SlideCurve.FlickSpeed;
            bool commit = !cancel && HasTarget && (flickForward || (raw >= SlideCurve.CommitProgress && !flickBack));
            _releaseProgress = Shape(raw);
            // The glide carries on at the hand's speed (less if it had slowed to a stop just
            // before release), except where the slide was stretching.
            _releaseGlideVelocity = HasTarget && raw >= 0 && raw <= 1 ? v * Math.Max(0, 1 - pause / SlideCurve.StillAfter) : 0;
            _releaseTime = time;
            Target = commit ? 1 : 0;
            IsReleased = true;
            return Target;
        }

        /// <summary>The displayed progress at <paramref name="time"/>.</summary>
        public double ProgressAt(double time)
        {
            if (!IsReleased) return Shape(RawProgress);
            return SlideCurve.Settle(_releaseProgress, Target, _releaseGlideVelocity, time - _releaseTime);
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

        /// <summary>
        /// The speed of the last movement: the least-squares slope of progress over the last
        /// <see cref="SlideCurve.VelocityWindow"/> seconds of movement (at least two samples).
        /// Zero if the hand had been still for <see cref="SlideCurve.StillAfter"/> before release.
        /// </summary>
        private double EstimateVelocity(double releaseTime, out double pause)
        {
            pause = 0;
            if (_sampleCount < 2) return 0;
            int newest = (_sampleNext - 1 + MaxSamples) % MaxSamples;
            double last = _sampleTime[newest];
            pause = Math.Max(0, releaseTime - last);
            if (pause > SlideCurve.StillAfter) return 0;
            double n = 0, st = 0, sp = 0, stt = 0, stp = 0;
            for (int i = 0; i < _sampleCount; i++)
            {
                int k = (_sampleNext - 1 - i + MaxSamples) % MaxSamples;
                double t = _sampleTime[k] - last;
                if (t < -SlideCurve.VelocityWindow && n >= 2) break;
                if (t < -SlideCurve.StillAfter) break;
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
