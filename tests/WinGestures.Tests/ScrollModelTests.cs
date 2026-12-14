using System;
using System.Linq;
using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class ScrollModelTests
    {
        /// <summary>Moves in small steps with a tick after each, like real mouse input.</summary>
        private static int Drag(ScrollModel m, double pixels, int steps = 20)
        {
            int total = 0;
            for (int i = 0; i < steps; i++)
            {
                m.AddMovement(pixels / steps);
                total += m.Tick();
            }
            return total + Idle(m, 10);
        }

        private static int Idle(ScrollModel m, int ticks)
        {
            int total = 0;
            for (int i = 0; i < ticks; i++) total += m.Tick();
            return total;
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
        public void FastFlickScrollsInFull()
        {
            var m = new ScrollModel(new GestureSettings { DeadZone = 2 }, 1.0);
            m.AddMovement(2);
            m.AddMovement(500); // one huge movement in a single tick
            Assert.Equal(-1000, m.Tick());
            Assert.Equal(0, Idle(m, 100)); // nothing queued afterwards
        }

        [Fact]
        public void StopsWhenTheMouseStops_NoMomentum()
        {
            var m = new ScrollModel(new GestureSettings(), 1.0);
            Assert.NotEqual(0, Drag(m, 100));
            Assert.Equal(0, Idle(m, 250));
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
            Assert.True(m.Tick() > 0);
        }

        [Fact]
        public void SpeedPercentScales()
        {
            var normal = new ScrollModel(new GestureSettings(), 1.0);
            var fast = new ScrollModel(new GestureSettings { ScrollSpeedPercent = 200 }, 1.0);
            Assert.Equal(normal.UnitsPerPixel * 2, fast.UnitsPerPixel, 6);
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
                total += m.Tick();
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

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(119)]
        [InlineData(120)]
        [InlineData(200)]
        [InlineData(-1000)]
        [InlineData(12345)]
        public void SplitKeepsTotalAndStaysBelowOneNotch(int delta)
        {
            var parts = ScrollModel.SplitIntoEvents(delta);
            Assert.Equal(delta, parts.Sum());
            Assert.All(parts, p => Assert.InRange(Math.Abs(p), 1, ScrollModel.MaxDeltaPerEvent));
            Assert.All(parts, p => Assert.Equal(Math.Sign(delta), Math.Sign(p)));
            if (parts.Count > 1) Assert.True(parts.Max() - parts.Min() <= 1, "parts are spread evenly");
        }
    }
}
