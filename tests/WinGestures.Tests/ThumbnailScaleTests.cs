using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    /// <summary>Sizes measured on Windows 11 with two 2560x1440 monitors.</summary>
    public class ThumbnailScaleTests
    {
        private static double[] Scale(bool aware, int w, int h, int sw, int sh)
        {
            double x, y;
            ThumbnailScale.For(aware, w, h, sw, sh, out x, out y);
            return new[] { x, y };
        }

        [Fact]
        public void TheDesktopAcrossTwoMonitorsIsNotSqueezed()
        {
            // Windows reports the wallpaper window's thumbnail as 2560 wide, but it is laid out over
            // all 5120 pixels. Scaling by the reported size stretched the wallpaper to twice its width.
            Assert.Equal(new[] { 1.0, 1.0 }, Scale(true, 5120, 1440, 2560, 1440));
        }

        [Fact]
        public void InvisibleResizeBordersDoNotScaleAWindow()
        {
            Assert.Equal(new[] { 1.0, 1.0 }, Scale(true, 1823, 1039, 1809, 1032));
            Assert.Equal(new[] { 1.0, 1.0 }, Scale(false, 1823, 1039, 1809, 1032)); // not DPI scaling either
        }

        [Fact]
        public void AnOldAppEnlargedByWindowsUsesItsOwnSmallerDrawing()
        {
            // DPI unaware at 100% on a 150% monitor: drawn at 1000x600, shown at 1500x900.
            var s = Scale(false, 1500, 900, 1000, 600);
            Assert.Equal(2.0 / 3, s[0], 6);
            Assert.Equal(2.0 / 3, s[1], 6);
        }

        [Fact]
        public void OddSizesAreNotTakenAsScaling()
        {
            Assert.Equal(new[] { 1.0, 1.0 }, Scale(false, 16, 16, 200, 109)); // a helper window, measured
            Assert.Equal(new[] { 1.0, 1.0 }, Scale(false, 1000, 1000, 500, 900));
            Assert.Equal(new[] { 1.0, 1.0 }, Scale(false, 1000, 1000, 0, 0));
            Assert.Equal(new[] { 1.0, 1.0 }, Scale(false, 0, 0, 100, 100));
        }
    }
}
