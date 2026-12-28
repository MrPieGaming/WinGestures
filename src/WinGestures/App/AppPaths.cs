using System;
using System.IO;
using System.Windows.Forms;

namespace WinGestures.App
{
    internal static class AppPaths
    {
        /// <summary>%APPDATA%\WinGestures</summary>
        public static string DataFolder
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinGestures");
            }
        }

        public static string SettingsFile { get { return Path.Combine(DataFolder, "settings.ini"); } }

        public static string LogFolder { get { return Path.Combine(DataFolder, "logs"); } }

        public static string LogFile { get { return Path.Combine(LogFolder, "WinGestures.log"); } }

        /// <summary>Program Files\WinGestures: only administrators can change what is in it.</summary>
        public static string InstallFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinGestures"); }
        }

        public static string InstalledExe { get { return Path.Combine(InstallFolder, "WinGestures.exe"); } }

        /// <summary>True when this process runs from the installed exe, false for a downloaded copy.</summary>
        public static bool IsInstalledCopy
        {
            get { return string.Equals(Application.ExecutablePath, InstalledExe, StringComparison.OrdinalIgnoreCase); }
        }
    }
}
