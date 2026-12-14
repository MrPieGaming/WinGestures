using System;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WinGestures.App
{
    /// <summary>"Start with Windows" through the current user's Run key (no admin rights needed).</summary>
    internal static class StartupManager
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "WinGestures";

        private static string Command
        {
            get { return "\"" + Application.ExecutablePath + "\""; }
        }

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                        return key != null && key.GetValue(ValueName) != null;
                }
                catch (Exception ex)
                {
                    Logger.Error("could not read the Run key", ex);
                    return false;
                }
            }
        }

        public static void SetEnabled(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
                else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName, false);
            }
        }

        /// <summary>If start-up is on but points to an old location of the exe, point it here.</summary>
        public static void RefreshPath()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (key == null) return;
                    var current = key.GetValue(ValueName) as string;
                    if (current != null && !string.Equals(current, Command, StringComparison.OrdinalIgnoreCase))
                    {
                        key.SetValue(ValueName, Command, RegistryValueKind.String);
                        Logger.Info("updated start-up entry to " + Command);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error("could not update the Run key", ex);
            }
        }
    }
}
