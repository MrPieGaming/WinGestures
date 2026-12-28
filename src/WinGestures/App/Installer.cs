using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using WinGestures.Core;
using WinGestures.Native;

namespace WinGestures.App
{
    internal enum SetupResult
    {
        Done = 0,
        Failed = 1,
        /// <summary>Done, except for administrator mode: another account approved the prompt.</summary>
        DoneWithoutAdminMode = 2,
        /// <summary>The administrator prompt was declined.</summary>
        Declined = 3,
    }

    /// <summary>
    /// Installs, changes and removes WinGestures as a Windows app. The exe is its own installer:
    /// the half that needs administrator rights is this same exe, started once more through
    /// Windows' prompt with --setup-step. That half takes no file names from the caller, so it
    /// can't be used to put something else in Program Files.
    /// </summary>
    internal static class Installer
    {
        private const string StepInstall = "install", StepUninstall = "uninstall", StepUpdate = "update";
        private const string StepAdminOn = "admin-mode-on", StepAdminOff = "admin-mode-off";
        private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinGestures";

        private static string StartMenuShortcut
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "WinGestures.lnk"); }
        }

        // ---------------- asked for by the app, with the user's rights ----------------

        /// <summary>Installs this exe (one administrator prompt) and starts the installed copy.</summary>
        /// <param name="automaticUpdates">The choice made in setup; null keeps the current setting.</param>
        public static SetupResult Install(bool adminMode, bool startWithWindows, bool quiet, bool? automaticUpdates = null)
        {
            var result = RunStep(StepInstall, adminMode, startWithWindows, quiet);
            if (result != SetupResult.Done && result != SetupResult.DoneWithoutAdminMode) return result;
            bool viaTask = adminMode && result == SetupResult.Done;
            // Saved before the installed copy starts and reads it. From now on, opening a newer
            // download should offer to install it.
            SaveSetupChoices(automaticUpdates, runWithoutInstalling: false);
            StartupManager.SetRunKey(startWithWindows && !viaTask ? AppPaths.InstalledExe : null);
            StartInstalledCopy();
            return result;
        }

        public static void SaveSetupChoices(bool? automaticUpdates, bool runWithoutInstalling)
        {
            var settings = SettingsStore.Load();
            string before = settings.ToText();
            if (automaticUpdates.HasValue && automaticUpdates.Value != settings.UpdatesAutomatically) settings.SetAutomaticUpdates(automaticUpdates.Value);
            settings.RunWithoutInstalling = runWithoutInstalling;
            if (settings.ToText() != before) SettingsStore.Save(settings);
        }

        public static SetupResult Uninstall(bool quiet)
        {
            if (!quiet && MessageBox.Show("Remove WinGestures from this PC?\n\nYour settings are kept in " + AppPaths.DataFolder + ", in case you install it again.",
                    "WinGestures", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return SetupResult.Declined;
            var result = RunStep(StepUninstall, false, false, quiet);
            if (result == SetupResult.Done) StartupManager.SetRunKey(null);
            return result;
        }

        /// <summary>Turns "Work in administrator apps" on or off. The caller then restarts the installed copy.</summary>
        public static SetupResult SetAdminMode(bool on)
        {
            bool startWithWindows = StartupManager.IsEnabled;
            var result = RunStep(on ? StepAdminOn : StepAdminOff, on, startWithWindows, false);
            if (result == SetupResult.Done) StartupManager.SetRunKey(!on && startWithWindows ? AppPaths.InstalledExe : null);
            return result;
        }

        /// <summary>Updates the installed copy when WinGestures itself runs without administrator rights.</summary>
        public static SetupResult Update()
        {
            return RunStep(StepUpdate, false, false, false);
        }

        /// <summary>Always starts it with normal rights; in administrator mode it then hands over to the task.</summary>
        public static void StartInstalledCopy()
        {
            UserRights.OpenAsNormalUser(AppPaths.InstalledExe);
        }

        private static SetupResult RunStep(string step, bool adminMode, bool startWithWindows, bool quiet)
        {
            using (var self = Process.GetCurrentProcess())
            {
                var start = new ProcessStartInfo(Application.ExecutablePath)
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    Arguments = "--setup-step " + step + " --for-user " + UserRights.UserSid + " --caller-pid " + self.Id
                        + (adminMode ? " --work-as-admin" : "") + (startWithWindows ? " --start-with-windows" : "") + (quiet ? " --quiet" : ""),
                };
                try
                {
                    using (var p = Process.Start(start))
                    {
                        p.WaitForExit();
                        return Enum.IsDefined(typeof(SetupResult), p.ExitCode) ? (SetupResult)p.ExitCode : SetupResult.Failed;
                    }
                }
                catch (Win32Exception ex)
                {
                    const int cancelled = 1223;
                    if (ex.NativeErrorCode != cancelled) throw;
                    Logger.Info("setup: the administrator prompt was declined");
                    return SetupResult.Declined;
                }
            }
        }

        // ---------------- with administrator rights ----------------

        public static SetupResult RunElevatedStep(StartupOptions options)
        {
            try
            {
                if (!UserRights.IsElevated) throw new InvalidOperationException("Setup needs administrator rights.");
                bool sameUser = options.ForUser == UserRights.UserSid;
                Logger.Info("setup: " + options.SetupStep + (options.WorkAsAdmin ? ", administrator mode" : ""));
                switch (options.SetupStep)
                {
                    case StepInstall:
                        return InstallFiles(options, sameUser);
                    case StepUninstall:
                        RemoveEverything(options.CallerPid);
                        return SetupResult.Done;
                    case StepAdminOn:
                        if (!File.Exists(AppPaths.InstalledExe)) throw new InvalidOperationException("WinGestures is not installed.");
                        if (!sameUser) return SetupResult.DoneWithoutAdminMode;
                        AdminTask.Register(options.StartWithWindows);
                        return SetupResult.Done;
                    case StepAdminOff:
                        AdminTask.Delete();
                        return SetupResult.Done;
                    case StepUpdate:
                        UpdateInstalledCopy();
                        return SetupResult.Done;
                    default:
                        throw new ArgumentException("Unknown setup step " + options.SetupStep + ".");
                }
            }
            catch (Exception ex)
            {
                Logger.Error("setup step " + options.SetupStep + " failed", ex);
                if (!options.Quiet)
                    MessageBox.Show("WinGestures setup could not finish.\n\n" + ex.Message, "WinGestures", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return SetupResult.Failed;
            }
        }

        private static SetupResult InstallFiles(StartupOptions options, bool sameUser)
        {
            SingleInstance.StopOthers(options.CallerPid);
            if (!AppPaths.IsInstalledCopy)
            {
                Directory.CreateDirectory(AppPaths.InstallFolder);
                Updater.ReplaceExe(Application.ExecutablePath, AppPaths.InstalledExe);
                Updater.TryDelete(Updater.OldExePathFor(AppPaths.InstalledExe));
            }

            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            dynamic shortcut = shell.CreateShortcut(StartMenuShortcut);
            shortcut.TargetPath = AppPaths.InstalledExe;
            shortcut.WorkingDirectory = AppPaths.InstallFolder;
            shortcut.Description = "Thumb-button gestures: swipe between desktops and drag to scroll";
            shortcut.Save();

            using (var key = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", "WinGestures");
                key.SetValue("DisplayVersion", Updater.CurrentVersionText);
                key.SetValue("Publisher", "MrPieGaming");
                key.SetValue("DisplayIcon", AppPaths.InstalledExe);
                key.SetValue("InstallLocation", AppPaths.InstallFolder);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
                key.SetValue("URLInfoAbout", "https://github.com/" + Updater.Repository);
                key.SetValue("UninstallString", "\"" + AppPaths.InstalledExe + "\" --uninstall");
                key.SetValue("QuietUninstallString", "\"" + AppPaths.InstalledExe + "\" --uninstall --quiet");
                key.SetValue("EstimatedSize", (int)(new FileInfo(AppPaths.InstalledExe).Length / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            if (!options.WorkAsAdmin)
            {
                if (sameUser) AdminTask.Delete();
                return SetupResult.Done;
            }
            // The task runs as whoever creates it, so another administrator's approval can't set it up.
            if (!sameUser) return SetupResult.DoneWithoutAdminMode;
            AdminTask.Register(options.StartWithWindows);
            return SetupResult.Done;
        }

        /// <summary>Downloads and verifies the newest release itself instead of trusting a file from the caller.</summary>
        private static void UpdateInstalledCopy()
        {
            if (!AppPaths.IsInstalledCopy) throw new InvalidOperationException("Only the installed copy updates itself this way.");
            var release = Updater.GetLatestAsync().GetAwaiter().GetResult();
            if (!Updater.IsNewerThanCurrent(release)) throw new InvalidOperationException("There is no newer version.");
            string file = Updater.DownloadAsync(release).GetAwaiter().GetResult();
            Updater.ReplaceExe(file, AppPaths.InstalledExe);
            RecordVersion(release.Version.ToString());
            Directory.Delete(Updater.UpdateFolder, true);
            // The copy that asked still runs from the old file and can't delete it without rights.
            MoveFileEx(Updater.OldExePath, null, MOVEFILE_DELAY_UNTIL_REBOOT);
        }

        /// <summary>Keeps the version in Windows' list of installed apps right after an update.</summary>
        public static void RecordVersion(string version)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(UninstallKey, true))
                if (key != null) key.SetValue("DisplayVersion", version);
        }

        private static void RemoveEverything(int callerPid)
        {
            SingleInstance.StopOthers(callerPid);
            AdminTask.DeleteForAllUsers();
            File.Delete(StartMenuShortcut);
            Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);

            // This exe can't delete itself while it runs, so a hidden command retries until it's gone.
            string folder = "\"" + AppPaths.InstallFolder + "\"";
            string ping = "\"" + Path.Combine(Environment.SystemDirectory, "ping.exe") + "\"";
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                Arguments = "/d /c for /l %i in (1,1,60) do @(rmdir /s /q " + folder + " 2>nul & if not exist " + folder + " (exit) else " + ping + " -n 2 127.0.0.1 >nul)",
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }

        private const int MOVEFILE_DELAY_UNTIL_REBOOT = 4;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(string existing, string replacement, int flags);
    }
}
