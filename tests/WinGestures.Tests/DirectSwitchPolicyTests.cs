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
            p.TaskViewChecked(true, null);
            Assert.Equal(DirectSwitchMode.Active, p.Status.Mode);
            Assert.True(p.UseDirectDesktops);
            Assert.True(p.UseDirectTaskView);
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
            p.TaskViewChecked(true, null);
            Assert.Equal(DirectSwitchMode.Fallback, p.Status.Mode);
            Assert.Contains("not supported", p.Status.Detail);
            Assert.False(p.UseDirectDesktops);
            Assert.True(p.UseDirectTaskView); // Task View does not depend on the desktop interface
            Assert.True(p.TakeFallbackNotification());
            Assert.False(p.TakeFallbackNotification());
        }

        [Fact]
        public void FailedSwitchFallsBackAndNotifies()
        {
            var p = new DirectSwitchPolicy();
            p.DesktopsChecked(true, null);
            p.TaskViewChecked(true, null);
            p.DesktopSwitchFailed("Windows refused the switch");
            Assert.Equal(DirectSwitchMode.Fallback, p.Status.Mode);
            Assert.Contains("refused", p.Status.Detail);
            Assert.False(p.UseDirectDesktops);
            Assert.True(p.TakeFallbackNotification());
        }

        [Fact]
        public void FailedTaskViewFallsBackForTaskViewOnly()
        {
            var p = new DirectSwitchPolicy();
            p.DesktopsChecked(true, null);
            p.TaskViewChecked(true, null);
            p.TaskViewFailed("the Task View command failed");
            Assert.Equal(DirectSwitchMode.Fallback, p.Status.Mode);
            Assert.StartsWith("Task View", p.Status.Detail);
            Assert.True(p.UseDirectDesktops);
            Assert.False(p.UseDirectTaskView);
        }

        [Fact]
        public void RecheckRestoresAndDoesNotNotifyAgain()
        {
            var p = new DirectSwitchPolicy();
            p.DesktopsChecked(false, "Explorer was restarting");
            p.TaskViewChecked(true, null);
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
