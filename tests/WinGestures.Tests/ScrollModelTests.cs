using System;
using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class ScrollModelTests
    {
        private static int Run(ScrollModel m, double seconds, double tick = 0.008)
        {
            int total = 0;
            for (double t = 0; t < seconds - 1e-9; t += tick)
            {
                int d = m.Tick(tick);
                Assert.InRange(Math.Abs(d), 0, ScrollModel.MaxDeltaPerEvent);
                total += d;
            }
            return total;
        }

        [Fact]
        public void NoScrollInsideDeadZone()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            m.AddMovement(10); // dead zone is 10
            Assert.True(m.InDeadZone);
            Assert.Equal(0, Run(m, 1.0));
            Assert.False(m.HasLeftDeadZone);
        }

        [Fact]
        public void BelowAnchorScrollsDown_AboveScrollsUp()
        {
            var down = new ScrollModel(new GestureSettings(), 1.0);
            down.AddMovement(80);
            Assert.True(Run(down, 1.0) < 0, "below the anchor must produce negative (down) wheel deltas");

            var up = new ScrollModel(new GestureSettings(), 1.0);
            up.AddMovement(-80);
            Assert.True(Run(up, 1.0) > 0);
        }

        [Fact]
        public void InvertFlipsDirection()
        {
            var m = new ScrollModel(new GestureSettings { InvertScroll = true }, 1.0);
            m.AddMovement(80);
            Assert.True(Run(m, 1.0) > 0);
        }

        [Fact]
        public void KeepsScrollingWithoutMovement()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            m.AddMovement(60);
            int first = Run(m, 1.0);
            int second = Run(m, 1.0);
            Assert.NotEqual(0, first);
            Assert.InRange(second, first - 2, first + 2); // steady speed, no decay
        }

        [Fact]
        public void SpeedIncreasesWithDistance()
        {
            var near = new ScrollModel(new GestureSettings(), 1.0);
            near.AddMovement(30);
            var far = new ScrollModel(new GestureSettings(), 1.0);
            far.AddMovement(100);
            Assert.True(Math.Abs(far.Velocity) > Math.Abs(near.Velocity));
        }

        [Fact]
        public void SpeedIsCappedAtMaximum()
        {
            var s = new GestureSettings { MaxScrollSpeed = 4 };
            var m = new ScrollModel(s, 1.0);
            m.AddMovement(100000);
            Assert.Equal(4 * 120, Math.Abs(m.Velocity), 6);
            int total = Run(m, 2.0);
            Assert.InRange(Math.Abs(total), 2 * 4 * 120 - 120, 2 * 4 * 120 + 10);
        }

        [Fact]
        public void OffsetIsClampedSoReversalIsImmediate()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            m.AddMovement(5000);
            Assert.Equal(m.MaxDistance, m.Offset, 6);
            // Moving back by the clamp distance plus a bit crosses to the other side at once.
            m.AddMovement(-(m.MaxDistance * 2));
            Assert.True(m.Velocity > 0);
        }

        [Fact]
        public void SlowSpeedsAccumulateFractions()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            m.AddMovement(14); // just past the dead zone: well under one unit per tick
            double perTick = Math.Abs(m.Velocity) * 0.008;
            Assert.True(perTick < 1, "test needs a sub-unit speed, got " + perTick);
            int total = Run(m, 3.0);
            Assert.True(total < 0, "fractions must add up to whole wheel units");
            Assert.InRange(Math.Abs(total), (int)(Math.Abs(m.Velocity) * 3) - 2, (int)(Math.Abs(m.Velocity) * 3) + 2);
        }

        [Fact]
        public void EnteringDeadZoneStopsAtOnce_NoMomentum()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            m.AddMovement(120);
            Run(m, 0.5);
            m.AddMovement(-120);
            Assert.True(m.InDeadZone);
            Assert.Equal(0, m.Tick(0.008));
            Assert.Equal(0, Run(m, 1.0));
        }

        [Fact]
        public void LongTickIsCapped()
        {
            var m = new ScrollModel(new GestureSettings { MaxScrollSpeed = 40 }, 1.0);
            m.AddMovement(100000);
            int d = m.Tick(5.0); // stalled timer
            Assert.InRange(Math.Abs(d), 1, ScrollModel.MaxDeltaPerEvent);
            Assert.InRange(Math.Abs(m.Tick(0.008)), 0, ScrollModel.MaxDeltaPerEvent);
        }

        [Fact]
        public void DpiScaleScalesDistances()
        {
            var s = new GestureSettings();
            var m1 = new ScrollModel(s, 1.0);
            var m2 = new ScrollModel(s, 2.0);
            Assert.Equal(m1.DeadZonePixels * 2, m2.DeadZonePixels, 6);
            Assert.Equal(m1.MaxDistance * 2, m2.MaxDistance, 6);
            m1.AddMovement(50);
            m2.AddMovement(100);
            Assert.Equal(m1.Velocity, m2.Velocity, 6);
        }

        private static double NotchesPerSecondAt(double pixelsPastDeadZone)
        {
            var s = new GestureSettings();
            var m = new ScrollModel(s, 1.0);
            m.AddMovement(s.DeadZone + pixelsPastDeadZone);
            return Math.Abs(m.Velocity) / ScrollModel.WheelDelta;
        }

        [Fact]
        public void DefaultsCreepNearTheAnchor()
        {
            Assert.InRange(NotchesPerSecondAt(10), 0.2, 0.6);
        }

        [Fact]
        public void DefaultsRespondQuickly()
        {
            Assert.InRange(NotchesPerSecondAt(30), 1.5, 2.2);
            Assert.InRange(NotchesPerSecondAt(60), 4.0, 5.5);
        }

        [Fact]
        public void DefaultCapIsReachedWithinComfortableReach()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            Assert.InRange(m.MaxDistance - m.DeadZonePixels, 110, 160);
            Assert.Equal(GestureSettings.DefaultMaxScrollSpeed, NotchesPerSecondAt(1000), 6);
        }
    }
}
