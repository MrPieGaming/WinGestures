using System;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WinGestures.App
{
    /// <summary>
    /// "Start with Windows": the scheduled task when "Work in administrator apps" is on, otherwise
    /// the current user's Run key (no administrator rights needed).
    /// </summary>
    internal static class StartupManager
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "WinGestures";
        public const string Argument = "--startup";

        private static string CommandFor(string exe)
        {
            return "\"" + exe + "\" " + Argument;
        }

        public static bool IsEnabled
        {
            get { return AdminTask.Exists ? AdminTask.StartsAtSignIn : RunKeyCommand != null; }
        }

        public static void SetEnabled(bool enabled)
        {
            if (AdminTask.Exists) AdminTask.Register(enabled);
            else SetRunKey(enabled ? Application.ExecutablePath : null);
        }

        /// <summary>Starts <paramref name="exe"/> at sign-in; null removes the entry.</summary>
        public static void SetRunKey(string exe)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (exe != null) key.SetValue(ValueName, CommandFor(exe), RegistryValueKind.String);
                else key.DeleteValue(ValueName, false);
            }
        }

        /// <summary>If start-up is on but points to an old location of the exe, point it here.</summary>
        public static void RefreshPath()
        {
            try
            {
                string current = RunKeyCommand, wanted = CommandFor(Application.ExecutablePath);
                if (current == null || string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase)) return;
                // Trying a downloaded copy must not take over from the installed one.
                if (!AppPaths.IsInstalledCopy && string.Equals(current, CommandFor(AppPaths.InstalledExe), StringComparison.OrdinalIgnoreCase)) return;
                SetRunKey(Application.ExecutablePath);
                Logger.Info("updated start-up entry to " + wanted);
            }
            catch (Exception ex)
            {
                Logger.Error("could not update the Run key", ex);
            }
        }

        private static string RunKeyCommand
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                        return key == null ? null : key.GetValue(ValueName) as string;
                }
                catch (Exception ex)
                {
                    Logger.Error("could not read the Run key", ex);
                    return null;
                }
            }
        }
    }
}
