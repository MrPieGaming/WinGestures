using System;
using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class ScrollModelTests
    {
        private const double Tick = 0.008;

        /// <summary>Ticks for the given time and returns the total wheel delta sent.</summary>
        private static int Run(ScrollModel m, double seconds)
        {
            int total = 0;
            for (double t = 0; t < seconds - 1e-9; t += Tick)
            {
                int d = m.Tick(Tick);
                Assert.InRange(Math.Abs(d), 0, ScrollModel.MaxDeltaPerEvent);
                total += d;
            }
            return total;
        }

        /// <summary>Moves in small steps with a tick after each, like real mouse input.</summary>
        private static int Drag(ScrollModel m, double pixels, int steps = 20)
        {
            int total = 0;
            for (int i = 0; i < steps; i++)
            {
                m.AddMovement(pixels / steps);
                int d = m.Tick(Tick);
                Assert.InRange(Math.Abs(d), 0, ScrollModel.MaxDeltaPerEvent);
                total += d;
            }
            return total + Run(m, 0.1);
        }

        [Fact]
        public void NoScrollInsideDeadZone()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            Assert.Equal(0, Drag(m, 10)); // dead zone is 10
            Assert.False(m.HasLeftDeadZone);
        }

        [Fact]
        public void ScrollIsProportionalToMovementBeyondDeadZone()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            int total = Drag(m, 60); // 50 px past the dead zone at 2 units/px
            Assert.True(m.HasLeftDeadZone);
            Assert.InRange(total, -101, -99);
        }

        [Fact]
        public void TwiceTheMovementScrollsTwiceAsFar()
        {
            var s = new GestureSettings { DeadZone = 2 };
            var a = new ScrollModel(s, 1.0);
            a.AddMovement(3); // leave the dead zone first
            var b = new ScrollModel(s, 1.0);
            b.AddMovement(3);
            int one = Drag(a, 40);
            int two = Drag(b, 80);
            Assert.InRange(two, 2 * one - 2, 2 * one + 2);
        }

        [Fact]
        public void StopsWhenTheMouseStops_NoMomentum()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            Assert.NotEqual(0, Drag(m, 100));
            Assert.Equal(0, Run(m, 2.0));
        }

        [Fact]
        public void MouseDownScrollsDown_UpScrollsUp()
        {
            var down = new ScrollModel(new GestureSettings(), 1.0);
            Assert.True(Drag(down, 80) < 0, "moving down must produce negative (down) wheel deltas");
            var up = new ScrollModel(new GestureSettings(), 1.0);
            Assert.True(Drag(up, -80) > 0);
        }

        [Fact]
        public void InvertFlipsDirection()
        {
            var m = new ScrollModel(new GestureSettings { InvertScroll = true }, 1.0);
            Assert.True(Drag(m, 80) > 0);
        }

        [Fact]
        public void ReversingScrollsBackAtOnce()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            Drag(m, 100);
            m.AddMovement(-3);
            Assert.True(m.Tick(Tick) > 0);
        }

        [Fact]
        public void SpeedPercentScales()
        {
            var normal = new ScrollModel(new GestureSettings(), 1.0);
            var fast = new ScrollModel(new GestureSettings { ScrollSpeedPercent = 200 }, 1.0);
            Assert.Equal(normal.UnitsPerPixel * 2, fast.UnitsPerPixel, 6);
        }

        [Fact]
        public void FastFlickIsCappedWithoutBacklog()
        {
            var m = new ScrollModel(new GestureSettings { MaxScrollSpeed = 10 }, 1.0);
            m.AddMovement(5000); // one huge movement
            int first = m.Tick(Tick);
            Assert.Equal(-(int)(10 * 120 * Tick), first); // 9 units: the per-tick cap
            Assert.Equal(0, Run(m, 1.0));                 // the rest is dropped, not queued
        }

        [Fact]
        public void SmallMovementsAccumulateFractions()
        {
            var m = new ScrollModel(new GestureSettings { DeadZone = 2 }, 1.0);
            m.AddMovement(2.1);
            int total = 0;
            for (int i = 0; i < 200; i++)
            {
                m.AddMovement(0.2); // 0.4 units each: less than one unit per tick
                total += m.Tick(Tick);
            }
            Assert.InRange(total, -81, -78); // 200 * 0.4 = 80 units in all
        }

        [Fact]
        public void DpiScaleKeepsTheFeelTheSame()
        {
            var s = new GestureSettings();
            var m1 = new ScrollModel(s, 1.0);
            var m2 = new ScrollModel(s, 2.0);
            Assert.Equal(m1.DeadZonePixels * 2, m2.DeadZonePixels, 6);
            Assert.Equal(Drag(m1, 60), Drag(m2, 120));
        }

        [Fact]
        public void LongTickIsCapped()
        {
            var m = new ScrollModel(new GestureSettings { MaxScrollSpeed = 40 }, 1.0);
            m.AddMovement(100000);
            Assert.InRange(Math.Abs(m.Tick(5.0)), 1, ScrollModel.MaxDeltaPerEvent);
        }
    }
}
