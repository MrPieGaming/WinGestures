using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using WinGestures.App;

namespace WinGestures
{
    internal static class Program
    {
        private const string MutexName = @"Local\WinGestures-7C1E4F0B-5B8A-4E7C-9C55-2C0B8E9A1F31";

        [STAThread]
        private static int Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("WinGestures is already running. Look for its icon in the notification area (you may need to click ^ next to the clock).",
                        "WinGestures", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 1;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => Logger.Error("unhandled UI exception", e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Logger.Error("unhandled exception", e.ExceptionObject as Exception);

                bool firstRun = !File.Exists(AppPaths.SettingsFile);
                Logger.Info("WinGestures " + typeof(Program).Assembly.GetName().Version + " starting on " + Environment.OSVersion +
                    (Environment.Is64BitProcess ? " (64-bit)" : " (32-bit)"));
                if (StartupManager.IsEnabled) StartupManager.RefreshPath();

                using (var app = new TrayApp(firstRun))
                {
                    if (firstRun) SettingsStore.Save(SettingsStore.Load());
                    Application.Run(app);
                }
                Logger.Info("stopped");
                GC.KeepAlive(mutex);
                return 0;
            }
        }
    }
}
