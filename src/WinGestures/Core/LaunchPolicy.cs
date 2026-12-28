using System.Text.RegularExpressions;

namespace WinGestures.Core
{
    /// <summary>What a starting WinGestures.exe should do.</summary>
    public enum LaunchAction
    {
        /// <summary>Run in the notification area from this process.</summary>
        Run,

        /// <summary>Let the scheduled task start the installed copy with administrator rights, and exit.</summary>
        HandOffToAdminTask,

        /// <summary>A downloaded copy opened by a person: offer to install it.</summary>
        OfferInstall,
    }

    public struct LaunchFacts
    {
        /// <summary>This exe is the one in Program Files.</summary>
        public bool InstalledCopy;
        public bool Elevated;
        /// <summary>"Work in administrator apps" is on for this user.</summary>
        public bool AdminTaskExists;
        /// <summary>Started by that task. Never hand off again, or a user without administrator rights would loop.</summary>
        public bool StartedByAdminTask;
        /// <summary>Opened by hand, rather than at sign-in, by an update or by a test.</summary>
        public bool OpenedByPerson;
        /// <summary>The person chose "Run without installing" before.</summary>
        public bool RunWithoutInstalling;
    }

    public static class LaunchPolicy
    {
        private static readonly Regex ProcessName = new Regex(@"^WinGestures(?![\w.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static LaunchAction Decide(LaunchFacts f)
        {
            if (f.InstalledCopy)
                return f.AdminTaskExists && !f.Elevated && !f.StartedByAdminTask ? LaunchAction.HandOffToAdminTask : LaunchAction.Run;
            return f.OpenedByPerson && !f.RunWithoutInstalling ? LaunchAction.OfferInstall : LaunchAction.Run;
        }

        /// <summary>
        /// True for WinGestures itself, also when a browser renamed the download ("WinGestures (1)"),
        /// but not for other programs such as WinGestures.E2E.
        /// </summary>
        public static bool IsWinGesturesProcess(string processName)
        {
            return processName != null && ProcessName.IsMatch(processName);
        }
    }
}
