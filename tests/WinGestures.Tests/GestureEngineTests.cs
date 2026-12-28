using System.Collections.Generic;
using System.Linq;
using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class GestureEngineTests
    {
        private readonly GestureEngine _engine = new GestureEngine();
        private readonly List<GestureAction> _out = new List<GestureAction>();
        private readonly GestureSettings _settings = new GestureSettings();

        private GestureActionKind[] Kinds()
        {
            return _out.Select(a => a.Kind).ToArray();
        }

        [Fact]
        public void BackPressAndReleaseIsANormalClick()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, _out);
            _engine.Move(3, -2, _out);
            _engine.ButtonUp(GestureButton.Back, _out);
            Assert.Single(_out);
            Assert.Equal(GestureActionKind.Click, _out[0].Kind);
            Assert.Equal(GestureButton.Back, _out[0].Button);
            Assert.False(_engine.IsActive);
        }

        [Fact]
        public void ForwardPressAndReleaseInDeadZoneIsANormalClick()
        {
            _engine.ButtonDown(GestureButton.Forward, _settings, 1.0, _out);
            _engine.Move(0, 5, _out);
            _engine.ButtonUp(GestureButton.Forward, _out);
            Assert.Single(_out);
            Assert.Equal(GestureButton.Forward, _out[0].Button);
        }

        [Fact]
        public void SwipeLeftSwitchesToDesktopOnTheRight_NoClick()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, _out);
            for (int i = 0; i < 10; i++) _engine.Move(-10, 1, _out);
            Assert.Equal(new[] { GestureActionKind.DesktopRight }, Kinds());
            _out.Clear();
            _engine.ButtonUp(GestureButton.Back, _out);
            Assert.Empty(_out);
        }

        [Fact]
        public void SwipeUpOpensTaskViewOnce()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, _out);
            _engine.Move(0, -100, _out);
            _engine.Move(0, -100, _out);
            _engine.Move(-300, 0, _out);
            Assert.Equal(1, _out.Count(a => a.Kind == GestureActionKind.TaskView));
            Assert.DoesNotContain(_out, a => a.Kind == GestureActionKind.DesktopLeft || a.Kind == GestureActionKind.DesktopRight);
        }

        [Fact]
        public void SwipeDownDoesNothingAndDoesNotClick()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, _out);
            _engine.Move(0, 100, _out);
            _engine.ButtonUp(GestureButton.Back, _out);
            Assert.Empty(_out);
        }

        [Theory]
        [InlineData(false, false, GestureActionKind.DesktopRight, -1)]
        [InlineData(true,  false, GestureActionKind.DesktopLeft,  -1)]
        [InlineData(false, true,  GestureActionKind.DesktopRight, 1)]
        [InlineData(true,  true,  GestureActionKind.DesktopLeft,  1)]
        public void DirectionSettingsAreIndependent(bool desktop, bool scroll, GestureActionKind leftSwipe, int downSign)
        {
            _settings.InvertDesktopDirection = desktop;
            _settings.InvertScroll = scroll;
            var saved = GestureSettings.FromText(_settings.ToText());

            _engine.ButtonDown(GestureButton.Back, saved, 1.0, _out);
            _engine.Move(-100, 30, _out);
            Assert.Equal(0, _engine.Tick());
            _engine.ButtonUp(GestureButton.Back, _out);
            Assert.Equal(leftSwipe, Assert.Single(_out).Kind);
            _out.Clear();

            _engine.ButtonDown(GestureButton.Forward, saved, 1.0, _out);
            _engine.Move(-100, 80, _out);
            Assert.Equal(downSign, System.Math.Sign(_engine.Tick()));
            _engine.Move(100, -80, _out);
            Assert.Equal(-downSign, System.Math.Sign(_engine.Tick()));
            _engine.ButtonUp(GestureButton.Forward, _out);
            Assert.Equal(0, _engine.Tick());
            Assert.Empty(_out);
        }

        [Fact]
        public void ForwardScrollProducesWheelAndNoClick()
        {
            _engine.ButtonDown(GestureButton.Forward, _settings, 1.0, _out);
            _engine.Move(0, 80, _out);
            int total = 0;
            for (int i = 0; i < 125; i++) total += _engine.Tick();
            Assert.True(total < 0);
            _engine.ButtonUp(GestureButton.Forward, _out);
            Assert.Empty(_out);
            Assert.Equal(0, _engine.Tick()); // release stops scrolling immediately
        }

        [Fact]
        public void ReturningToDeadZoneThenReleasingDoesNotClick()
        {
            _engine.ButtonDown(GestureButton.Forward, _settings, 1.0, _out);
            _engine.Move(0, 50, _out);
            _engine.Move(0, -50, _out);
            _engine.ButtonUp(GestureButton.Forward, _out);
            Assert.Empty(_out);
        }

        [Fact]
        public void CancelStopsEverythingWithoutActions()
        {
            _engine.ButtonDown(GestureButton.Forward, _settings, 1.0, _out);
            _engine.Move(0, 200, _out);
            _engine.Cancel("test");
            Assert.False(_engine.IsActive);
            Assert.Equal(0, _engine.Tick());
            _engine.ButtonUp(GestureButton.Forward, _out);
            Assert.Empty(_out);
        }

        [Fact]
        public void MissedReleaseIsRecoveredByNextPress()
        {
            _engine.ButtonDown(GestureButton.Forward, _settings, 1.0, _out);
            _engine.Move(0, 200, _out);
            // Release never arrives; the next press starts fresh.
            _engine.ButtonDown(GestureButton.Forward, _settings, 1.0, _out);
            Assert.Equal(0, _engine.Tick());
            _engine.ButtonUp(GestureButton.Forward, _out);
            Assert.Single(_out); // the new press was a plain click
        }

        [Fact]
        public void ReleaseOfOtherButtonIsIgnored()
        {
            _engine.ButtonDown(GestureButton.Back, _settings, 1.0, _out);
            _engine.ButtonUp(GestureButton.Forward, _out);
            Assert.True(_engine.IsActive);
            Assert.Empty(_out);
        }
    }
}
