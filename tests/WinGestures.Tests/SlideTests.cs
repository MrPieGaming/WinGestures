using System;
using System.Collections.Generic;
using System.Linq;
using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class SlideCurveTests
    {
        [Fact]
        public void SettleKeepsTheMeasuredShareOfTheDistanceEachMacFrame()
        {
            // Measured on macOS at 30 fps: 0.77 ± 0.03 of the remaining distance is kept per frame.
            double kept = (1 - SlideCurve.Settle(0, 1, 1 / 30.0)) / 1.0;
            Assert.InRange(kept, 0.74, 0.80);
        }

        [Fact]
        public void SettleIsPureExponentialWithNoOvershoot()
        {
            double prevLeft = 1;
            for (int frame = 1; frame <= 60; frame++)
            {
                double p = SlideCurve.Settle(0, 1, frame / 120.0);
                Assert.True(p <= 1, "no overshoot");
                double left = 1 - p;
                Assert.True(left < prevLeft);
                // The same ratio every frame (exponential), at 120 Hz too.
                if (frame > 1) Assert.Equal(Math.Exp(-1 / 120.0 / SlideCurve.SettleTimeConstant), left / prevLeft, 9);
                prevLeft = left;
            }
        }

        [Fact]
        public void SettleIsTheSameAtAnyFrameRate()
        {
            // Time-based: the position at 0.25 s does not depend on how many frames were drawn.
            Assert.Equal(SlideCurve.Settle(0.3, 1, 0.25), SlideCurve.Settle(0.3, 1, 0.25));
            Assert.Equal(0.3 + 0.7 * (1 - Math.Exp(-0.25 / 0.127)), SlideCurve.Settle(0.3, 1, 0.25), 9);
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
        private const double Travel = 180; // 3 x the default 60 px swipe distance

        private static SlideTracker Tracker(int direction = 1, bool hasTarget = true, bool invert = false)
        {
            return new SlideTracker(direction, Travel, invert, hasTarget, SlideTracker.CommitProgressFor(60, 12, Travel));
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
        public void FollowsTheMouseOneToOneWhileHeld()
        {
            var t = Tracker();
            double now = Drag(t, 0, -90, 0.5); // left, half the travel
            Assert.Equal(0.5, t.ProgressAt(now), 9);
            // Holding still holds the slide still, at any later time.
            Assert.Equal(0.5, t.ProgressAt(now + 3), 9);
            Drag(t, now, 45, 0.2); // back a bit
            Assert.Equal(0.25, t.ProgressAt(now + 0.2), 9);
        }

        [Fact]
        public void LeftDirectionUsesRightwardMovement()
        {
            var t = Tracker(direction: -1);
            double now = Drag(t, 0, 90, 0.5);
            Assert.Equal(0.5, t.ProgressAt(now), 9);
        }

        [Fact]
        public void InvertedSettingReversesTheMovement()
        {
            var t = Tracker(direction: 1, invert: true);
            double now = Drag(t, 0, 90, 0.5);
            Assert.Equal(0.5, t.ProgressAt(now), 9);
        }

        [Fact]
        public void CommitPointKeepsTheTotalAtTheSwipeDistance()
        {
            // 12 px to decide the direction + 48 px of slide = the 60 px swipe distance.
            Assert.Equal(48 / Travel, SlideTracker.CommitProgressFor(60, 12, Travel), 9);
        }

        [Fact]
        public void SlowReleasePastTheSwipeDistanceSwitches()
        {
            var t = Tracker();
            double now = Drag(t, 0, -50, 1.0);
            now += 0.3; // hold still, then let go
            Assert.Equal(1, t.Release(now));
        }

        [Fact]
        public void SlowReleaseShortOfTheSwipeDistanceGoesBack()
        {
            var t = Tracker();
            double now = Drag(t, 0, -40, 1.0);
            now += 0.3;
            Assert.Equal(0, t.Release(now));
        }

        [Fact]
        public void QuickFlickSwitchesEvenWhenShort()
        {
            var t = Tracker();
            double now = Drag(t, 0, -20, 0.03); // about 3.7 desktops/s
            Assert.Equal(1, t.Release(now));
            Assert.True(t.ReleaseVelocity > SlideCurve.FlickSpeed);
        }

        [Fact]
        public void FlickBackCancelsEvenPastTheSwipeDistance()
        {
            var t = Tracker();
            double now = Drag(t, 0, -120, 1.0);
            now = Drag(t, now, 30, 0.03); // quick move back
            Assert.Equal(0, t.Release(now));
        }

        [Fact]
        public void NoDesktopThere_OnlyStretchesAndAlwaysGoesBack()
        {
            var t = Tracker(hasTarget: false);
            double now = Drag(t, 0, -360, 0.5); // two full desktops of movement
            Assert.True(t.ProgressAt(now) < SlideCurve.RubberBandLimit);
            Assert.True(t.ProgressAt(now) > 0.1);
            Assert.Equal(0, t.Release(now));
        }

        [Fact]
        public void MovingTheOtherWayOnlyStretches()
        {
            var t = Tracker();
            double now = Drag(t, 0, 360, 0.5);
            Assert.True(t.ProgressAt(now) < 0 && t.ProgressAt(now) > -SlideCurve.RubberBandLimit);
        }

        [Fact]
        public void DraggingPastTheNextDesktopStretchesOnlySlightly()
        {
            var t = Tracker();
            double now = Drag(t, 0, -400, 0.5);
            Assert.InRange(t.ProgressAt(now), 1, 1 + SlideCurve.OvershootLimit);
        }

        [Fact]
        public void CancelAlwaysGoesBack()
        {
            var t = Tracker();
            double now = Drag(t, 0, -170, 0.5);
            Assert.Equal(0, t.Release(now, cancel: true));
        }

        [Fact]
        public void AfterReleaseSettlesExponentiallyFromWhereItWas()
        {
            var t = Tracker();
            double now = Drag(t, 0, -60, 1.0);
            now += 0.2;
            t.Release(now);
            double p0 = 60 / Travel;
            Assert.Equal(p0, t.ProgressAt(now), 9); // no jump at release
            Assert.Equal(SlideCurve.Settle(p0, 1, 0.1), t.ProgressAt(now + 0.1), 9);
            // Movement after release is ignored.
            t.AddMovement(-500, now + 0.15);
            Assert.Equal(SlideCurve.Settle(p0, 1, 0.2), t.ProgressAt(now + 0.2), 9);
        }

        [Fact]
        public void SettlesWithinAboutASecondOnAWideMonitor()
        {
            var t = Tracker();
            double now = Drag(t, 0, -60, 1.0);
            t.Release(now);
            double pixels = 2560 * (1 + SlideCurve.GapFraction);
            Assert.False(t.IsSettledAt(now + 0.5, pixels));
            Assert.True(t.IsSettledAt(now + 1.1, pixels));
            // Visually done (99%) well before that, as on macOS (533–633 ms measured).
            Assert.True(t.ProgressAt(now + 0.6) > 0.99);
        }

        [Fact]
        public void ReleaseIsDecidedOnce()
        {
            var t = Tracker();
            double now = Drag(t, 0, -100, 0.5);
            Assert.Equal(1, t.Release(now + 0.2));
            Assert.Equal(1, t.Release(now + 0.3, cancel: true));
        }

        [Fact]
        public void BadArgumentsAreRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new SlideTracker(0, Travel, false, true, 0.3));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SlideTracker(1, 0, false, true, 0.3));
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
