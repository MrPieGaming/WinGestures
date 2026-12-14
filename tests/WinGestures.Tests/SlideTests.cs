using System;
using System.Collections.Generic;
using System.Linq;
using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class SlideCurveTests
    {
        private const double Tau = SlideCurve.SettleTimeConstant;

        [Fact]
        public void AFlickGlidesExactlyAsMeasuredOnMacOS()
        {
            // Released at the flick speed (the distance left divided by the time constant), the
            // glide is the measured pure exponential: 0.77 ± 0.03 of the distance kept per 1/30 s.
            double from = 0.4, v = (1 - from) / Tau;
            double prevLeft = 1 - from;
            for (int frame = 1; frame <= 20; frame++)
            {
                double left = 1 - SlideCurve.Settle(from, 1, v, frame / 30.0);
                Assert.InRange(left / prevLeft, 0.74, 0.80);
                Assert.Equal(Math.Exp(-1 / 30.0 / Tau), left / prevLeft, 9);
                prevLeft = left;
            }
        }

        [Fact]
        public void ASlowReleaseStartsGentlyAndSpeedsUp()
        {
            // Let go while holding still: no jump in speed. The first frames move much less than
            // after a flick, and the glide still gets there.
            double still = SlideCurve.Settle(0.5, 1, 0, 1 / 60.0);
            double flick = SlideCurve.Settle(0.5, 1, 0.5 / Tau, 1 / 60.0);
            Assert.True(still - 0.5 < (flick - 0.5) / 4, "starts gently");
            double a = SlideCurve.Settle(0.5, 1, 0, 0.02) - SlideCurve.Settle(0.5, 1, 0, 0.01);
            double b = SlideCurve.Settle(0.5, 1, 0, 0.06) - SlideCurve.Settle(0.5, 1, 0, 0.05);
            Assert.True(b > a, "speeds up");
            Assert.True(SlideCurve.Settle(0.5, 1, 0, 1.0) > 0.995);
        }

        [Fact]
        public void NeverOvershootsEvenAfterAVeryFastFlick()
        {
            for (int ms = 1; ms <= 2000; ms++)
            {
                Assert.True(SlideCurve.Settle(0.2, 1, 50, ms / 1000.0) <= 1);
                Assert.True(SlideCurve.Settle(0.8, 0, -50, ms / 1000.0) >= 0);
            }
        }

        [Fact]
        public void MovingAwayFromTheTargetCarriesOnBrieflyThenTurns()
        {
            double p = SlideCurve.Settle(0.3, 0, 2, 0.05);
            Assert.True(p > 0.3, "carries on");
            Assert.True(SlideCurve.Settle(0.3, 0, 2, 1.5) < 0.01, "comes back");
            Assert.True(SlideCurve.Settle(0.3, 0, 100, 0.2) < 0.3 + SlideCurve.MaxAwaySpeed * 0.2);
        }

        [Fact]
        public void TheGlideIsTimedByTheClockNotByFrames()
        {
            double v = 1.2;
            Assert.Equal(1 + (-0.7 + (v - 0.7 / Tau) * 0.25) * Math.Exp(-0.25 / Tau), SlideCurve.Settle(0.3, 1, v, 0.25), 9);
        }

        [Fact]
        public void RubberBandStartsAtSlopeOneAndNeverPassesItsLimit()
        {
            Assert.Equal(0, SlideCurve.RubberBand(0, 0.12));
            Assert.InRange(SlideCurve.RubberBand(0.001, 0.12), 0.00099, 0.001);
            Assert.True(SlideCurve.RubberBand(10, 0.12) <= 0.12);
            Assert.True(SlideCurve.RubberBand(0.2, 0.12) > SlideCurve.RubberBand(0.1, 0.12));
        }
    }

    public class SlideTrackerTests
    {
        private const double Monitor = 2560;
        private static readonly double Travel = SlideTracker.TravelFor(Monitor);
        private static readonly double MinFlick = 48 / Travel; // 60 px swipe distance - 12 px to decide the direction

        private static SlideTracker Tracker(int direction = 1, bool hasTarget = true, bool invert = false)
        {
            return new SlideTracker(direction, Travel, invert, hasTarget, MinFlick);
        }

        /// <summary>Moves the mouse steadily: <paramref name="pixels"/> over <paramref name="seconds"/>, at 1000 Hz.</summary>
        private static double Drag(SlideTracker t, double start, double pixels, double seconds)
        {
            int steps = Math.Max(1, (int)(seconds * 1000));
            for (int i = 1; i <= steps; i++) t.AddMovement(pixels / steps, start + seconds * i / steps);
            return start + seconds;
        }

        [Fact]
        public void NaturalDirection_MovingLeftGoesToTheDesktopOnTheRight()
        {
            Assert.Equal(1, SlideTracker.DirectionFor(-5, false));
            Assert.Equal(-1, SlideTracker.DirectionFor(5, false));
            Assert.Equal(-1, SlideTracker.DirectionFor(-5, true));
            Assert.Equal(1, SlideTracker.DirectionFor(5, true));
        }

        [Fact]
        public void TheDesktopMovesExactlyAsFarAsThePointer()
        {
            // One desktop of slide = the monitor width plus the gap, so content follows the pointer 1:1.
            Assert.Equal(2560 * (1 + SlideCurve.GapFraction), Travel, 9);
            var t = Tracker();
            double now = Drag(t, 0, -500, 0.5);
            Assert.Equal(500, t.ProgressAt(now) * Travel, 6);
        }

        [Fact]
        public void HoldingStillHoldsTheSlideStill()
        {
            var t = Tracker();
            double now = Drag(t, 0, -Travel / 2, 0.5);
            Assert.Equal(0.5, t.ProgressAt(now), 9);
            Assert.Equal(0.5, t.ProgressAt(now + 3), 9);
            Drag(t, now, Travel / 4, 0.2);
            Assert.Equal(0.25, t.ProgressAt(now + 0.2), 9);
        }

        [Fact]
        public void LeftDirectionUsesRightwardMovement()
        {
            var t = Tracker(direction: -1);
            double now = Drag(t, 0, Travel / 2, 0.5);
            Assert.Equal(0.5, t.ProgressAt(now), 9);
        }

        [Fact]
        public void InvertedSettingReversesTheMovement()
        {
            var t = Tracker(direction: 1, invert: true);
            double now = Drag(t, 0, Travel / 2, 0.5);
            Assert.Equal(0.5, t.ProgressAt(now), 9);
        }

        [Fact]
        public void SlowReleasePastHalfwaySwitches()
        {
            var t = Tracker();
            double now = Drag(t, 0, -0.55 * Travel, 1.0) + 0.3; // hold still, then let go
            Assert.Equal(1, t.Release(now));
        }

        [Fact]
        public void SlowReleaseBeforeHalfwayGoesBack()
        {
            var t = Tracker();
            double now = Drag(t, 0, -0.45 * Travel, 1.0) + 0.3;
            Assert.Equal(0, t.Release(now));
        }

        [Fact]
        public void QuickFlickPastTheSwipeDistanceSwitches()
        {
            var t = Tracker();
            double now = Drag(t, 0, -150, 0.1); // 1500 px/s, about 0.55 desktops/s
            Assert.Equal(1, t.Release(now));
            Assert.True(t.ReleaseVelocity >= SlideCurve.FlickSpeed);
        }

        [Fact]
        public void FlickStillCountsWhenBackIsReleasedJustAfterTheMouseStops()
        {
            // As on CI and with a real hand: moves every 15.6 ms, then Back released 30 ms later.
            var t = new SlideTracker(1, SlideTracker.TravelFor(1024), false, true, 48 / SlideTracker.TravelFor(1024));
            double now = 0;
            for (int i = 0; i < 9; i++)
            {
                now += 0.0156;
                t.AddMovement(-20, now);
            }
            Assert.Equal(1, t.Release(now + 0.03));
            Assert.InRange(t.ReleaseVelocity, 1.1, 1.3); // 20 px per 15.6 ms on a 1082 px slide
        }

        [Fact]
        public void APauseBeforeReleaseIsNotAFlick()
        {
            var t = Tracker();
            double now = Drag(t, 0, -300, 0.1);
            Assert.Equal(0, t.Release(now + 0.2));
            Assert.Equal(0, t.ReleaseVelocity);
        }

        [Fact]
        public void TheGlideStartsSlowerTheLongerTheHandHadStopped()
        {
            var a = Tracker();
            var b = Tracker();
            double end = Drag(a, 0, -0.6 * Travel, 0.3);
            Drag(b, 0, -0.6 * Travel, 0.3);
            a.Release(end);
            b.Release(end + 0.06);
            double va = (a.ProgressAt(end + 0.001) - a.ProgressAt(end)) / 0.001;
            double vb = (b.ProgressAt(end + 0.061) - b.ProgressAt(end + 0.06)) / 0.001;
            Assert.True(vb < va / 2);
        }

        [Fact]
        public void QuickTwitchShorterThanTheSwipeDistanceGoesBack()
        {
            var t = Tracker();
            double now = Drag(t, 0, -40, 0.01);
            Assert.Equal(0, t.Release(now));
        }

        [Fact]
        public void FlickBackCancelsEvenPastHalfway()
        {
            var t = Tracker();
            double now = Drag(t, 0, -0.7 * Travel, 1.0);
            now = Drag(t, now, 150, 0.05);
            Assert.Equal(0, t.Release(now));
        }

        [Fact]
        public void NoDesktopThere_OnlyStretchesAndAlwaysGoesBack()
        {
            var t = Tracker(hasTarget: false);
            double now = Drag(t, 0, -2 * Travel, 0.5);
            Assert.True(t.ProgressAt(now) <= SlideCurve.RubberBandLimit);
            Assert.True(t.ProgressAt(now) > 0.1);
            Assert.Equal(0, t.Release(now));
            Assert.Equal(t.ProgressAt(now), t.ProgressAt(now + 1e-9), 6); // no jump at release
        }

        [Fact]
        public void MovingTheOtherWayOnlyStretches()
        {
            var t = Tracker();
            double now = Drag(t, 0, 2 * Travel, 0.5);
            Assert.True(t.ProgressAt(now) < 0 && t.ProgressAt(now) >= -SlideCurve.RubberBandLimit);
        }

        [Fact]
        public void DraggingPastTheNextDesktopStretchesOnlySlightly()
        {
            var t = Tracker();
            double now = Drag(t, 0, -2 * Travel, 0.5);
            Assert.InRange(t.ProgressAt(now), 1, 1 + SlideCurve.OvershootLimit);
        }

        [Fact]
        public void CancelAlwaysGoesBack()
        {
            var t = Tracker();
            double now = Drag(t, 0, -0.9 * Travel, 0.5);
            Assert.Equal(0, t.Release(now, cancel: true));
        }

        [Fact]
        public void AfterReleaseGlidesFromWhereItWasAtTheHandsSpeed()
        {
            var t = Tracker();
            double now = Drag(t, 0, -0.6 * Travel, 0.6); // 1 desktop/s, still moving at release
            t.Release(now);
            Assert.Equal(0.6, t.ProgressAt(now), 6); // no jump in position
            double v = (t.ProgressAt(now + 0.001) - t.ProgressAt(now)) / 0.001;
            Assert.InRange(v, 0.9, 1.1); // no jump in speed either
            // Movement after release is ignored.
            double before = t.ProgressAt(now + 0.2);
            t.AddMovement(-500, now + 0.15);
            Assert.Equal(before, t.ProgressAt(now + 0.2), 9);
        }

        [Fact]
        public void SettlesWithinAboutOneAndAHalfSeconds()
        {
            var t = Tracker();
            double now = Drag(t, 0, -0.6 * Travel, 1.0) + 0.3;
            t.Release(now);
            Assert.False(t.IsSettledAt(now + 0.5, Travel));
            Assert.True(t.IsSettledAt(now + 1.6, Travel));
            Assert.True(t.ProgressAt(now + 0.8) > 0.99);
        }

        [Fact]
        public void ReleaseIsDecidedOnce()
        {
            var t = Tracker();
            double now = Drag(t, 0, -0.8 * Travel, 0.5);
            Assert.Equal(1, t.Release(now + 0.2));
            Assert.Equal(1, t.Release(now + 0.3, cancel: true));
        }

        [Fact]
        public void BadArgumentsAreRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new SlideTracker(0, Travel, false, true, 0.02));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SlideTracker(1, 0, false, true, 0.02));
            var t = Tracker();
            t.AddMovement(double.NaN, 0.1);
            Assert.Equal(0, t.ProgressAt(0.1));
        }
    }

    public class GestureEngineSlideTests
    {
        private readonly GestureEngine _engine = new GestureEngine();
        private readonly List<GestureAction> _out = new List<GestureAction>();
        private readonly GestureSettings _settings = new GestureSettings();

        [Fact]
        public void SidewaysBackSwipeBecomesASlide()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, true, _out);
            _engine.Move(-5, 0, _out);
            _engine.Move(-5, 1, _out);
            Assert.Empty(_out);
            _engine.Move(-5, 0, _out); // 15 px: past the 12 px lock
            Assert.Equal(GestureState.Sliding, _engine.State);
            Assert.Single(_out);
            Assert.Equal(GestureActionKind.SlideStart, _out[0].Kind);
            Assert.Equal(-15, _out[0].Amount);

            _out.Clear();
            for (int i = 0; i < 20; i++) _engine.Move(-10, 2, _out);
            Assert.Equal(20, _out.Count);
            Assert.All(_out, a => Assert.Equal(GestureActionKind.SlideMove, a.Kind));
            Assert.Equal(-200, _out.Sum(a => a.Amount));

            _out.Clear();
            _engine.ButtonUp(GestureButton.Back, _out);
            Assert.Single(_out);
            Assert.Equal(GestureActionKind.SlideEnd, _out[0].Kind); // and no click
            Assert.False(_engine.IsActive);
        }

        [Fact]
        public void UpwardSwipeStillOpensTaskView()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, true, _out);
            for (int i = 0; i < 10; i++) _engine.Move(1, -10, _out);
            Assert.Single(_out);
            Assert.Equal(GestureActionKind.TaskView, _out[0].Kind);
        }

        [Fact]
        public void WithoutSlideTheOneShotSwitchIsUnchanged()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, false, _out);
            for (int i = 0; i < 10; i++) _engine.Move(-10, 1, _out);
            Assert.Single(_out);
            Assert.Equal(GestureActionKind.DesktopRight, _out[0].Kind);
        }

        [Fact]
        public void TinyMovementIsStillAClick()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, true, _out);
            _engine.Move(-4, 2, _out);
            _engine.ButtonUp(GestureButton.Back, _out);
            Assert.Single(_out);
            Assert.Equal(GestureActionKind.Click, _out[0].Kind);
        }

        [Fact]
        public void LockDistanceScalesWithDpi()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 2.0, true, _out);
            _engine.Move(-20, 0, _out); // 20 physical px = 10 logical: not yet
            Assert.Empty(_out);
            _engine.Move(-5, 0, _out);
            Assert.Equal(GestureActionKind.SlideStart, _out.Single().Kind);
        }

        [Fact]
        public void UnavailableSlideContinuesAsANormalSwipe()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, true, _out);
            _engine.Move(-15, 0, _out);
            Assert.Equal(GestureActionKind.SlideStart, _out.Single().Kind);
            _out.Clear();
            _engine.SlideUnavailable(_out);
            Assert.Empty(_out);
            Assert.Equal(GestureState.Swiping, _engine.State);
            _engine.Move(-30, 0, _out);
            Assert.Empty(_out);
            _engine.Move(-20, 0, _out); // 65 px in total, counting the movement before the lock
            Assert.Equal(GestureActionKind.DesktopRight, _out.Single().Kind);
        }

        [Fact]
        public void UnavailableSlideAfterOneBigMoveSwitchesAtOnce()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, true, _out);
            _engine.Move(-80, 0, _out);
            Assert.Equal(GestureActionKind.SlideStart, _out.Single().Kind);
            _out.Clear();
            _engine.SlideUnavailable(_out);
            Assert.Equal(GestureActionKind.DesktopRight, _out.Single().Kind);
        }

        [Fact]
        public void CancelDuringASlideSendsNothing()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, true, _out);
            _engine.Move(-20, 0, _out);
            _out.Clear();
            _engine.Cancel("test");
            _engine.ButtonUp(GestureButton.Back, _out);
            Assert.Empty(_out);
        }
    }

    public class SlideSettingsTests
    {
        [Fact]
        public void SlideIsOnByDefaultAndRoundTrips()
        {
            Assert.True(new GestureSettings().SlideDesktops);
            var s = new GestureSettings { SlideDesktops = false };
            Assert.False(GestureSettings.FromText(s.ToText()).SlideDesktops);
        }

        [Fact]
        public void OlderFilesGetTheSlide()
        {
            Assert.True(GestureSettings.FromText("SettingsVersion=4\nSwipeDistance=60").SlideDesktops);
        }
    }
}
