using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class SwipeRecognizerTests
    {
        private static SwipeResult Swipe(double dx, double dy, GestureSettings s = null, double scale = 1.0)
        {
            var r = new SwipeRecognizer(s ?? new GestureSettings(), scale);
            var result = SwipeResult.None;
            for (int i = 0; i < 20 && result == SwipeResult.None; i++) result = r.AddMovement(dx / 20, dy / 20);
            return result;
        }

        [Fact]
        public void SwipeUpOpensTaskView()
        {
            Assert.Equal(SwipeResult.TaskView, Swipe(0, -100));
        }

        [Fact]
        public void SwipeDownIsRecognisedAsNoOp()
        {
            Assert.Equal(SwipeResult.Down, Swipe(0, 100));
        }

        [Fact]
        public void NaturalDirectionByDefault()
        {
            Assert.Equal(SwipeResult.DesktopRight, Swipe(-100, 0));
            Assert.Equal(SwipeResult.DesktopLeft, Swipe(100, 0));
        }

        [Fact]
        public void InvertedDirection()
        {
            var s = new GestureSettings { InvertDesktopDirection = true };
            Assert.Equal(SwipeResult.DesktopLeft, Swipe(-100, 0, s));
            Assert.Equal(SwipeResult.DesktopRight, Swipe(100, 0, s));
        }

        [Fact]
        public void BelowThresholdDoesNothing()
        {
            Assert.Equal(SwipeResult.None, Swipe(-50, 20));
        }

        [Fact]
        public void DominantAxisWins()
        {
            Assert.Equal(SwipeResult.DesktopRight, Swipe(-80, -50));
            Assert.Equal(SwipeResult.TaskView, Swipe(30, -80));
        }

        [Fact]
        public void OnlyOneResultPerPress()
        {
            var r = new SwipeRecognizer(new GestureSettings(), 1.0);
            Assert.Equal(SwipeResult.TaskView, r.AddMovement(0, -100));
            Assert.Equal(SwipeResult.None, r.AddMovement(-500, 0));
            Assert.Equal(SwipeResult.TaskView, r.Result);
        }

        [Fact]
        public void ThresholdScalesWithDpi()
        {
            var s = new GestureSettings { SwipeDistance = 60 };
            Assert.Equal(SwipeResult.None, Swipe(-100, 0, s, 2.0));
            Assert.Equal(SwipeResult.DesktopRight, Swipe(-130, 0, s, 2.0));
        }
    }
}
