using System;
using System.IO;
using System.Text;
using WinGestures.Core;
using WinGestures.Native;

namespace WinGestures.App
{
    /// <summary>Loads and saves settings in %APPDATA%\WinGestures\settings.ini.</summary>
    internal static class SettingsStore
    {
        public static GestureSettings Load()
        {
            try
            {
                if (File.Exists(AppPaths.SettingsFile))
                    return GestureSettings.FromText(File.ReadAllText(AppPaths.SettingsFile, Encoding.UTF8));
            }
            catch (Exception ex)
            {
                Logger.Error("could not read settings, using defaults", ex);
            }
            return new GestureSettings();
        }

        public static void Save(GestureSettings settings)
        {
            try
            {
                UserRights.RunAsNormalUser(() =>
                {
                    Directory.CreateDirectory(AppPaths.DataFolder);
                    string tmp = AppPaths.SettingsFile + ".tmp";
                    File.WriteAllText(tmp, settings.ToText(), new UTF8Encoding(false));
                    if (File.Exists(AppPaths.SettingsFile)) File.Replace(tmp, AppPaths.SettingsFile, null);
                    else File.Move(tmp, AppPaths.SettingsFile);
                });
            }
            catch (Exception ex)
            {
                Logger.Error("could not save settings", ex);
            }
        }
    }
}
