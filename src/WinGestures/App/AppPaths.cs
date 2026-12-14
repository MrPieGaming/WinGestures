using System;
using System.IO;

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
    }
}
