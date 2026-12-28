using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using WinGestures.App;
using WinGestures.Core;
using WinGestures.Native;

namespace WinGestures
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var options = StartupOptions.Parse(args);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Logger.Error("unhandled UI exception", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Logger.Error("unhandled exception", e.ExceptionObject as Exception);

            if (options.SetupStep != null) return (int)Installer.RunElevatedStep(options);
            if (options.Uninstall) return (int)Installer.Uninstall(options.Quiet);
            if (options.Install) return (int)Installer.Install(options.WorkAsAdmin, options.StartWithWindows, options.Quiet);

            // After a self-update, let the previous version finish exiting first.
            if (options.WaitPid > 0) WaitForExit(options.WaitPid);

            bool firstRun = !File.Exists(AppPaths.SettingsFile);
            var action = LaunchPolicy.Decide(new LaunchFacts
            {
                InstalledCopy = AppPaths.IsInstalledCopy,
                Elevated = UserRights.IsElevated,
                AdminTaskExists = AppPaths.IsInstalledCopy && AdminTask.Exists,
                StartedByAdminTask = options.FromTask,
                OpenedByPerson = options.OpenedByPerson,
                RunWithoutInstalling = SettingsStore.Load().RunWithoutInstalling,
            });
            if (action == LaunchAction.HandOffToAdminTask && HandOff(options)) return 0;
            if (action == LaunchAction.OfferInstall)
            {
                var choice = ShowSetup();
                if (choice != SetupChoice.RunWithoutInstalling) return 0;
            }

            while (true)
            {
                bool openSetup;
                int code = RunInTray(options, firstRun, out openSetup);
                // "Install WinGestures..." in the tray menu: closing setup goes back to running.
                if (!openSetup || ShowSetup() == SetupChoice.Installed) return code;
                firstRun = false;
            }
        }

        private static int RunInTray(StartupOptions options, bool firstRun, out bool openSetup)
        {
            openSetup = false;
            Action afterExit;
            using (var instance = SingleInstance.TryAcquire(options.WaitPid > 0 ? 10000 : 0))
            {
                if (instance == null)
                {
                    ShowRunningCopy(options);
                    return 1;
                }
                Logger.Info("WinGestures " + Updater.CurrentVersionText + " starting on " + Environment.OSVersion +
                    (Environment.Is64BitProcess ? " (64-bit)" : " (32-bit)") + (AppPaths.IsInstalledCopy ? ", installed" : ", not installed") +
                    (UserRights.IsElevated ? ", as administrator" : ""));
                Updater.CleanUp();
                if (!AdminTask.Exists) StartupManager.RefreshPath();

                using (var app = new TrayApp(firstRun, options, instance))
                {
                    if (firstRun) SettingsStore.Save(SettingsStore.Load());
                    Application.Run(app);
                    openSetup = app.OpenSetupAfterExit;
                    afterExit = app.AfterExit;
                }
                Logger.Info("stopped");
            }
            // Only now can another copy start.
            if (afterExit != null) afterExit();
            return 0;
        }

        private static SetupChoice ShowSetup()
        {
            using (var icon = TrayApp.LoadIcon())
            using (var form = new SetupForm(icon))
            {
                form.ShowDialog();
                if (form.Choice == SetupChoice.RunWithoutInstalling)
                    Installer.SaveSetupChoices(form.AutomaticUpdates, runWithoutInstalling: true);
                return form.Choice;
            }
        }

        /// <summary>Administrator mode: the task starts the real copy. False: run here, with normal rights.</summary>
        private static bool HandOff(StartupOptions options)
        {
            if (SingleInstance.IsRunning)
            {
                ShowRunningCopy(options);
                return true;
            }
            try
            {
                AdminTask.Start();
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error("could not start with administrator rights, running without", ex);
                return false;
            }
        }

        private static void ShowRunningCopy(StartupOptions options)
        {
            if (!options.OpenedByPerson || SingleInstance.AskToShow()) return;
            MessageBox.Show("WinGestures is already running. Look for its icon in the notification area (you may need to click ^ next to the clock).",
                "WinGestures", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static void WaitForExit(int pid)
        {
            try
            {
                using (var previous = Process.GetProcessById(pid))
                    previous.WaitForExit(15000);
            }
            catch (ArgumentException)
            {
                // Already gone.
            }
            catch (Exception ex)
            {
                Logger.Error("could not wait for the previous instance", ex);
            }
        }
    }
}
