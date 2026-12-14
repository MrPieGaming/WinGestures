using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class DirectSwitchPolicyTests
    {
        [Fact]
        public void ActiveWhenWindowsSupportsIt()
        {
            var p = new DirectSwitchPolicy();
            p.DesktopsChecked(true, null);
            Assert.Equal(DirectSwitchMode.Active, p.Status.Mode);
            Assert.True(p.UseDirectDesktops);
            Assert.False(p.UseDirectTaskView); // Task View is always Win+Tab
            Assert.False(p.TakeFallbackNotification());
        }

        [Fact]
        public void TurnedOffUsesKeysAndNeverNotifies()
        {
            var p = new DirectSwitchPolicy { Enabled = false };
            p.DesktopsChecked(false, "unsupported");
            Assert.Equal(DirectSwitchMode.Off, p.Status.Mode);
            Assert.False(p.UseDirectDesktops);
            Assert.False(p.UseDirectTaskView);
            Assert.False(p.TakeFallbackNotification());
        }

        [Fact]
        public void UnsupportedWindowsFallsBackAndNotifiesOnce()
        {
            var p = new DirectSwitchPolicy();
            p.DesktopsChecked(false, "this Windows version is not supported yet");
            Assert.Equal(DirectSwitchMode.Fallback, p.Status.Mode);
            Assert.Contains("not supported", p.Status.Detail);
            Assert.False(p.UseDirectDesktops);
            Assert.False(p.UseDirectTaskView);
            Assert.True(p.TakeFallbackNotification());
            Assert.False(p.TakeFallbackNotification());
        }

        [Fact]
        public void FailedSwitchFallsBackAndNotifies()
        {
            var p = new DirectSwitchPolicy();
            p.DesktopsChecked(true, null);
            p.DesktopSwitchFailed("Windows refused the switch");
            Assert.Equal(DirectSwitchMode.Fallback, p.Status.Mode);
            Assert.Contains("refused", p.Status.Detail);
            Assert.False(p.UseDirectDesktops);
            Assert.True(p.TakeFallbackNotification());
        }

        [Fact]
        public void TaskViewPathDoesNotAffectDirectStatus()
        {
            var p = new DirectSwitchPolicy();
            p.DesktopsChecked(true, null);
            p.TaskViewFailed("ignored");
            Assert.Equal(DirectSwitchMode.Active, p.Status.Mode);
            Assert.True(p.UseDirectDesktops);
            Assert.False(p.UseDirectTaskView);
            Assert.False(p.TakeFallbackNotification());
        }

        [Fact]
        public void RecheckRestoresAndDoesNotNotifyAgain()
        {
            var p = new DirectSwitchPolicy();
            p.DesktopsChecked(false, "Explorer was restarting");
            Assert.True(p.TakeFallbackNotification());
            p.DesktopsChecked(true, null);
            Assert.Equal(DirectSwitchMode.Active, p.Status.Mode);
            p.DesktopSwitchFailed("again");
            Assert.False(p.TakeFallbackNotification()); // once per run
        }

        [Fact]
        public void StatusesCompareByValue()
        {
            Assert.Equal(new DirectSwitchStatus(DirectSwitchMode.Fallback, "x"), new DirectSwitchStatus(DirectSwitchMode.Fallback, "x"));
            Assert.NotEqual(new DirectSwitchStatus(DirectSwitchMode.Fallback, "x"), new DirectSwitchStatus(DirectSwitchMode.Active, ""));
        }
    }
}
