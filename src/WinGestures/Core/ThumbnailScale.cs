using System;

namespace WinGestures.Core
{
    /// <summary>
    /// How a window's DWM thumbnail source coordinates relate to its window rectangle.
    ///
    /// Measured on Windows 11 (two 2560x1440 monitors): the thumbnail source is laid out in the
    /// window's own pixels, starting at its window rectangle's top-left (invisible resize borders
    /// included), even where DwmQueryThumbnailSourceSize reports something else. That reported
    /// size leaves out the invisible borders of normal windows (1809 for a 1823 px wide window)
    /// and is half the real width for the desktop window spanning two monitors (2560 for 5120).
    /// Using it as a scale stretched the wallpaper to twice its width.
    ///
    /// The one case where the source really is smaller is a window that is not per-monitor DPI
    /// aware and that Windows enlarges on a high-DPI monitor (not yet verified on real hardware).
    /// </summary>
    public static class ThumbnailScale
    {
        /// <summary>
        /// The factor from window-rectangle pixels to thumbnail source pixels, per axis.
        /// </summary>
        /// <param name="perMonitorAware">The window draws at the monitor's own DPI (most modern apps, and the desktop).</param>
        public static void For(bool perMonitorAware, int windowWidth, int windowHeight, int sourceWidth, int sourceHeight,
            out double scaleX, out double scaleY)
        {
            scaleX = 1;
            scaleY = 1;
            if (perMonitorAware) return;
            if (windowWidth <= 0 || windowHeight <= 0 || sourceWidth <= 0 || sourceHeight <= 0) return;
            double sx = (double)sourceWidth / windowWidth;
            double sy = (double)sourceHeight / windowHeight;
            // Windows enlarges such a window by the same DPI factor on both axes, and only ever
            // enlarges it: its own drawing is smaller than its rectangle. Anything else is not
            // DPI scaling, so the window's own pixels are used.
            if (sx >= 0.98 || sx < 0.2 || Math.Abs(sx - sy) > 0.02 * Math.Max(sx, sy)) return;
            scaleX = sx;
            scaleY = sy;
        }
    }
}
