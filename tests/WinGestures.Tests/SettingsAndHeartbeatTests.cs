using System.Globalization;
using System.Threading;
using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class SettingsTests
    {
        [Fact]
        public void RoundTrips()
        {
            var s = new GestureSettings
            {
                Enabled = false,
                ScrollSpeedPercent = 150,
                MaxScrollSpeed = 7.5,
                DeadZone = 15,
                InvertScroll = true,
                InvertDesktopDirection = true,
                SwipeDistance = 90,
                DebugLogging = true,
            };
            var r = GestureSettings.FromText(s.ToText());
            Assert.Equal(s.ToText(), r.ToText());
        }

        [Fact]
        public void RoundTripsUnderCommaDecimalCulture()
        {
            var old = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                var s = new GestureSettings { MaxScrollSpeed = 2.5 };
                Assert.Equal(2.5, GestureSettings.FromText(s.ToText()).MaxScrollSpeed);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = old;
            }
        }

        [Fact]
        public void BadInputFallsBackToDefaultsAndClamps()
        {
            var r = GestureSettings.FromText("ScrollSpeedPercent=abc\nDeadZone=-5\nSwipeDistance=99999\nMaxScrollSpeed=NaN\nUnknown=1\ngarbage");
            var d = new GestureSettings();
            Assert.Equal(d.ScrollSpeedPercent, r.ScrollSpeedPercent);
            Assert.Equal(GestureSettings.MinDeadZone, r.DeadZone);
            Assert.Equal(GestureSettings.MaxSwipeDistance, r.SwipeDistance);
            Assert.Equal(d.MaxScrollSpeed, r.MaxScrollSpeed);
        }

        [Fact]
        public void Version1FileWithOldDefaultCapGetsNewDefault()
        {
            var r = GestureSettings.FromText("Enabled=true\nScrollSpeedPercent=100\nMaxScrollSpeed=5\nDeadZone=10");
            Assert.Equal(GestureSettings.DefaultMaxScrollSpeed, r.MaxScrollSpeed);
        }

        [Fact]
        public void Version1FileWithCustomCapIsKept()
        {
            Assert.Equal(8, GestureSettings.FromText("MaxScrollSpeed=8").MaxScrollSpeed);
        }

        [Fact]
        public void Version2FileWithItsDefaultCapGetsNewDefault()
        {
            Assert.Equal(GestureSettings.DefaultMaxScrollSpeed, GestureSettings.FromText("SettingsVersion=2\nMaxScrollSpeed=15").MaxScrollSpeed);
            Assert.Equal(12, GestureSettings.FromText("SettingsVersion=2\nMaxScrollSpeed=12").MaxScrollSpeed);
        }

        [Fact]
        public void Version2FileKeepsAChosenCapOfFive()
        {
            var s = new GestureSettings { MaxScrollSpeed = 5 };
            Assert.Equal(5, GestureSettings.FromText(s.ToText()).MaxScrollSpeed);
        }

        [Fact]
        public void EmptyTextGivesDefaults()
        {
            Assert.Equal(new GestureSettings().ToText(), GestureSettings.FromText("").ToText());
            Assert.Equal(new GestureSettings().ToText(), GestureSettings.FromText(null).ToText());
        }

        [Fact]
        public void DefaultsMatchTheSpec()
        {
            var d = new GestureSettings();
            Assert.True(d.Enabled);
            Assert.False(d.InvertScroll);
            Assert.False(d.InvertDesktopDirection); // natural: swipe left = desktop on the right
            Assert.False(d.DebugLogging);
            Assert.True(d.CheckForUpdates);
            Assert.True(d.InstallUpdatesAutomatically);
        }

        [Fact]
        public void UpdateSettingsRoundTrip()
        {
            var s = new GestureSettings { CheckForUpdates = false, InstallUpdatesAutomatically = false };
            var r = GestureSettings.FromText(s.ToText());
            Assert.False(r.CheckForUpdates);
            Assert.False(r.InstallUpdatesAutomatically);
        }

        [Fact]
        public void OlderFilesWithoutUpdateKeysGetUpdatesOn()
        {
            var r = GestureSettings.FromText("Enabled=true\nDeadZone=12");
            Assert.True(r.CheckForUpdates);
            Assert.True(r.InstallUpdatesAutomatically);
        }
    }

    public class HeartbeatMonitorTests
    {
        [Fact]
        public void SendsAtIntervalAndStaysOkWhenAcknowledged()
        {
            var m = new HeartbeatMonitor(0.5, 1.5);
            m.Start(0, 0);
            Assert.Equal(HeartbeatStatus.Ok, m.Update(0.2, 0));
            Assert.Equal(HeartbeatStatus.SendNow, m.Update(0.5, 0));
            m.MarkSent(0.5);
            Assert.Equal(HeartbeatStatus.Ok, m.Update(0.6, 1));
            Assert.Equal(HeartbeatStatus.SendNow, m.Update(1.0, 1));
            m.MarkSent(1.0);
            Assert.Equal(HeartbeatStatus.SendNow, m.Update(2.4, 2)); // acknowledged, so not lost
        }

        [Fact]
        public void ReportsLostWhenNotAcknowledged()
        {
            var m = new HeartbeatMonitor(0.5, 1.5);
            m.Start(0, 10);
            m.MarkSent(0.5);
            Assert.NotEqual(HeartbeatStatus.Lost, m.Update(1.9, 10));
            Assert.Equal(HeartbeatStatus.Lost, m.Update(2.1, 10));
        }

        [Fact]
        public void QuickGestureNeverSends()
        {
            var m = new HeartbeatMonitor(0.5, 1.5);
            m.Start(100, 3);
            Assert.Equal(HeartbeatStatus.Ok, m.Update(100.3, 3));
        }
    }
}
