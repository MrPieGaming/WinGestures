using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WinGestures.Core
{
    /// <summary>
    /// User settings. Distances are in logical (96 DPI) pixels; the engine scales them by the
    /// DPI of the monitor where a gesture starts.
    /// </summary>
    public sealed class GestureSettings
    {
        public const int MinScrollSpeedPercent = 10, MaxScrollSpeedPercent = 400;
        public const int MinDeadZone = 2, MaxDeadZone = 100;
        public const int MinSwipeDistance = 20, MaxSwipeDistance = 400;

        /// <summary>Whether gestures are active at all.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>How far the page scrolls per pixel of mouse movement, in percent of the default.</summary>
        public int ScrollSpeedPercent { get; set; } = 100;

        /// <summary>Format version written to the settings file. Version 4 dropped MaxScrollSpeed.</summary>
        public const int CurrentSettingsVersion = 4;

        /// <summary>Vertical distance, in logical pixels, from where Forward was pressed that still counts as a click.</summary>
        public int DeadZone { get; set; } = 10;

        /// <summary>Scroll up when the mouse moves down instead of down.</summary>
        public bool InvertScroll { get; set; }

        /// <summary>
        /// False (default): swiping left shows the desktop on the right, like macOS natural swiping.
        /// True: swiping left shows the desktop on the left.
        /// </summary>
        public bool InvertDesktopDirection { get; set; }

        /// <summary>
        /// Switch desktops and open Task View by asking Windows directly instead of sending
        /// Win+Ctrl+Arrow / Win+Tab, so they also work while an app (Parsec, Remote Desktop)
        /// captures the keyboard. Falls back to the keys when Windows does not support it.
        /// </summary>
        public bool DirectSwitching { get; set; } = true;

        /// <summary>Distance, in logical pixels, the mouse has to travel while Back is held to trigger a swipe.</summary>
        public int SwipeDistance { get; set; } = 60;

        /// <summary>Write button and gesture events to the log file.</summary>
        public bool DebugLogging { get; set; }

        /// <summary>Check GitHub for a newer release shortly after start and once a day.</summary>
        public bool CheckForUpdates { get; set; } = true;

        /// <summary>Download and install a newer release without asking (only when no gesture is held).</summary>
        public bool InstallUpdatesAutomatically { get; set; } = true;

        /// <summary>"Run without installing" was chosen, so a downloaded copy no longer offers to install itself.</summary>
        public bool RunWithoutInstalling { get; set; }

        /// <summary>
        /// The single "install updates automatically" choice in setup. Turning it on needs the
        /// check too; turning it off keeps the check, so new versions are still announced.
        /// </summary>
        public void SetAutomaticUpdates(bool on)
        {
            if (on) CheckForUpdates = true;
            InstallUpdatesAutomatically = on;
        }

        public bool UpdatesAutomatically { get { return CheckForUpdates && InstallUpdatesAutomatically; } }

        public GestureSettings Clone()
        {
            return (GestureSettings)MemberwiseClone();
        }

        /// <summary>Clamps every value into its valid range and returns this instance.</summary>
        public GestureSettings Normalize()
        {
            ScrollSpeedPercent = Clamp(ScrollSpeedPercent, MinScrollSpeedPercent, MaxScrollSpeedPercent);
            DeadZone = Clamp(DeadZone, MinDeadZone, MaxDeadZone);
            SwipeDistance = Clamp(SwipeDistance, MinSwipeDistance, MaxSwipeDistance);
            return this;
        }

        private static int Clamp(int v, int min, int max)
        {
            return v < min ? min : v > max ? max : v;
        }

        /// <summary>Serializes to a simple key=value text format.</summary>
        public string ToText()
        {
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("# WinGestures settings");
            sb.AppendLine("SettingsVersion=" + CurrentSettingsVersion.ToString(c));
            sb.AppendLine("Enabled=" + Enabled.ToString(c).ToLowerInvariant());
            sb.AppendLine("ScrollSpeedPercent=" + ScrollSpeedPercent.ToString(c));
            sb.AppendLine("DeadZone=" + DeadZone.ToString(c));
            sb.AppendLine("InvertScroll=" + InvertScroll.ToString(c).ToLowerInvariant());
            sb.AppendLine("InvertDesktopDirection=" + InvertDesktopDirection.ToString(c).ToLowerInvariant());
            sb.AppendLine("DirectSwitching=" + DirectSwitching.ToString(c).ToLowerInvariant());
            sb.AppendLine("SwipeDistance=" + SwipeDistance.ToString(c));
            sb.AppendLine("DebugLogging=" + DebugLogging.ToString(c).ToLowerInvariant());
            sb.AppendLine("CheckForUpdates=" + CheckForUpdates.ToString(c).ToLowerInvariant());
            sb.AppendLine("InstallUpdatesAutomatically=" + InstallUpdatesAutomatically.ToString(c).ToLowerInvariant());
            sb.AppendLine("RunWithoutInstalling=" + RunWithoutInstalling.ToString(c).ToLowerInvariant());
            return sb.ToString();
        }

        /// <summary>
        /// Parses text written by <see cref="ToText"/>. Unknown keys and invalid values are ignored
        /// (the default is kept), and the result is normalized.
        /// </summary>
        public static GestureSettings FromText(string text)
        {
            var s = new GestureSettings();
            if (string.IsNullOrEmpty(text)) return s;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }

            s.Enabled = GetBool(values, "Enabled", s.Enabled);
            s.ScrollSpeedPercent = GetInt(values, "ScrollSpeedPercent", s.ScrollSpeedPercent);
            s.DeadZone = GetInt(values, "DeadZone", s.DeadZone);
            s.InvertScroll = GetBool(values, "InvertScroll", s.InvertScroll);
            s.InvertDesktopDirection = GetBool(values, "InvertDesktopDirection", s.InvertDesktopDirection);
            s.DirectSwitching = GetBool(values, "DirectSwitching", s.DirectSwitching);
            s.SwipeDistance = GetInt(values, "SwipeDistance", s.SwipeDistance);
            s.DebugLogging = GetBool(values, "DebugLogging", s.DebugLogging);
            s.CheckForUpdates = GetBool(values, "CheckForUpdates", s.CheckForUpdates);
            s.InstallUpdatesAutomatically = GetBool(values, "InstallUpdatesAutomatically", s.InstallUpdatesAutomatically);
            s.RunWithoutInstalling = GetBool(values, "RunWithoutInstalling", s.RunWithoutInstalling);
            // Older files may still contain MaxScrollSpeed (removed in version 4); it is ignored.
            return s.Normalize();
        }

        private static bool GetBool(Dictionary<string, string> v, string key, bool def)
        {
            string s;
            bool b;
            return v.TryGetValue(key, out s) && bool.TryParse(s, out b) ? b : def;
        }

        private static int GetInt(Dictionary<string, string> v, string key, int def)
        {
            string s;
            int i;
            return v.TryGetValue(key, out s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out i) ? i : def;
        }
    }
}
