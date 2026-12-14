using System;
using System.Globalization;

namespace WinGestures.App
{
    /// <summary>
    /// Command-line options. Normal use needs none; they exist for the self-update hand-over and
    /// for automated testing.
    /// </summary>
    internal sealed class StartupOptions
    {
        /// <summary>--updated-from X: started by the updater, X is the previous version.</summary>
        public string UpdatedFrom { get; private set; }

        /// <summary>--wait-pid N: wait for the previous instance (process N) to exit first.</summary>
        public int WaitPid { get; private set; }

        /// <summary>--no-update-check: never contact GitHub in this run (used by CI).</summary>
        public bool NoUpdateCheck { get; private set; }

        /// <summary>--update-now: check right away and install a newer release without asking.</summary>
        public bool UpdateNow { get; private set; }

        public static StartupOptions Parse(string[] args)
        {
            var o = new StartupOptions();
            for (int i = 0; i < (args == null ? 0 : args.Length); i++)
            {
                string a = args[i].ToLowerInvariant();
                string next = i + 1 < args.Length ? args[i + 1] : null;
                int pid;
                switch (a)
                {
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
                }
            }
            return o;
        }
    }
}
