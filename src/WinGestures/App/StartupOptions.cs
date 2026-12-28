using System;
using System.Globalization;

namespace WinGestures.App
{
    /// <summary>
    /// Command-line options. Normal use needs none; they exist for sign-in, setup, the self-update
    /// hand-over and automated testing.
    /// </summary>
    internal sealed class StartupOptions
    {
        /// <summary>No options at all: somebody opened WinGestures.</summary>
        public bool OpenedByPerson { get; private set; }

        /// <summary>--from-task: started by the "Work in administrator apps" task.</summary>
        public bool FromTask { get; private set; }

        /// <summary>--updated-from X: started by the updater, X is the previous version.</summary>
        public string UpdatedFrom { get; private set; }

        /// <summary>--wait-pid N: wait for the previous instance (process N) to exit first.</summary>
        public int WaitPid { get; private set; }

        /// <summary>--no-update-check: never contact GitHub in this run (used by CI).</summary>
        public bool NoUpdateCheck { get; private set; }

        /// <summary>--update-now: check right away and install a newer release without asking.</summary>
        public bool UpdateNow { get; private set; }

        /// <summary>--install: install without the setup window. With --work-as-admin and --start-with-windows.</summary>
        public bool Install { get; private set; }

        /// <summary>--uninstall: what Windows runs from its list of installed apps.</summary>
        public bool Uninstall { get; private set; }

        /// <summary>--quiet: no questions or messages from setup (Windows still asks for permission).</summary>
        public bool Quiet { get; private set; }

        public bool WorkAsAdmin { get; private set; }
        public bool StartWithWindows { get; private set; }

        /// <summary>--setup-step X: the part of setup that needs administrator rights (see Installer).</summary>
        public string SetupStep { get; private set; }

        /// <summary>--for-user SID: who asked for the setup step.</summary>
        public string ForUser { get; private set; }

        /// <summary>--caller-pid N: the WinGestures that asked for the setup step.</summary>
        public int CallerPid { get; private set; }

        public static StartupOptions Parse(string[] args)
        {
            var o = new StartupOptions();
            int count = args == null ? 0 : args.Length;
            o.OpenedByPerson = count == 0;
            for (int i = 0; i < count; i++)
            {
                string a = args[i].ToLowerInvariant();
                string next = i + 1 < count ? args[i + 1] : null;
                int pid;
                switch (a)
                {
                    case Core.AdminTaskDefinition.Argument:
                        o.FromTask = true;
                        break;
                    case "--updated-from":
                        if (next != null) { o.UpdatedFrom = next; i++; }
                        break;
                    case "--wait-pid":
                        if (next != null && int.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid)) { o.WaitPid = pid; i++; }
                        break;
                    case "--no-update-check":
                        o.NoUpdateCheck = true;
                        break;
                    case "--update-now":
                        o.UpdateNow = true;
                        break;
                    case "--install":
                        o.Install = true;
                        break;
                    case "--uninstall":
                        o.Uninstall = true;
                        break;
                    case "--quiet":
                        o.Quiet = true;
                        break;
                    case "--work-as-admin":
                        o.WorkAsAdmin = true;
                        break;
                    case "--start-with-windows":
                        o.StartWithWindows = true;
                        break;
                    case "--setup-step":
                        if (next != null) { o.SetupStep = next.ToLowerInvariant(); i++; }
                        break;
                    case "--for-user":
                        if (next != null) { o.ForUser = next; i++; }
                        break;
                    case "--caller-pid":
                        if (next != null && int.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid)) { o.CallerPid = pid; i++; }
                        break;
                }
            }
            return o;
        }
    }
}
