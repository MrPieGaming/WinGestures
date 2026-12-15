namespace WinGestures.Core
{
    /// <summary>
    /// How Direct mode opens Task View without sending Win+Tab.
    /// Pure constants/helpers: Native must ShellExecute <see cref="ShellFolder"/> on an STA
    /// thread, never on the MTA gesture worker (shell extensions need STA).
    /// </summary>
    public static class TaskViewLaunch
    {
        /// <summary>Shell namespace extension behind the taskbar Task View button.</summary>
        public const string ShellFolder = "shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}";

        /// <summary>Same string as <see cref="ShellFolder"/> (explorer.exe argument form).</summary>
        public static string ExplorerArguments
        {
            get { return ShellFolder; }
        }

        /// <summary>Foreground window class when Task View is open on Windows 10 and older Windows 11.</summary>
        public const string WindowClassName = "MultitaskingViewFrame";

        /// <summary>
        /// Foreground window class when Task View is open on Windows 11 24H2 and later (seen in CI on
        /// windows-2025). Explorer also keeps a hidden window of this class for Alt+Tab, so it only
        /// counts while it is the foreground window and belongs to Explorer.
        /// </summary>
        public const string XamlWindowClassName = "XamlExplorerHostIslandWindow";

        /// <summary>
        /// Window Explorer puts in front while it gets Task View ready (seen in CI the first time
        /// Task View opened, before the Task View window itself). Explorer has the foreground then.
        /// </summary>
        public const string StagingWindowClassName = "ForegroundStaging";

        /// <summary>
        /// How long to wait for Explorer to take the front after each direct launch before trying
        /// the next step. In CI Explorer is in front 0-60 ms after the launch (its staging window
        /// first). Kept well above that on purpose: launching again while Task View is still
        /// opening would close it again (the command toggles).
        /// </summary>
        public const int VerifyTimeoutMs = 300;

        /// <summary>
        /// A live foreground lock timeout at or above this (1 hour) means a program changed it
        /// (Windows' default is 200000 ms); it is logged so the owner can find that program.
        /// </summary>
        public const uint AbnormalForegroundLockTimeoutMs = 60 * 60 * 1000;

        /// <summary>True when <paramref name="className"/> is a Task View host window class.</summary>
        public static bool IsTaskViewWindowClass(string className)
        {
            return className != null
                && (string.Equals(className, WindowClassName, System.StringComparison.Ordinal)
                    || string.Equals(className, XamlWindowClassName, System.StringComparison.Ordinal));
        }

        /// <summary>True when the foreground window is Task View.</summary>
        public static bool IsTaskView(ForegroundWindow window)
        {
            return window.Handle != 0 && window.OwnedByShell && IsTaskViewWindowClass(window.ClassName);
        }

        /// <summary>
        /// True when Explorer took the front for Task View since <paramref name="before"/> was taken:
        /// an Explorer window is now in front that is Task View, its staging window, or any other
        /// Explorer window that was not in front before. A foreground lock refusal leaves the
        /// previous window in front.
        /// </summary>
        public static bool HasOpened(ForegroundWindow before, ForegroundWindow now)
        {
            if (now.Handle == 0 || !now.OwnedByShell) return false;
            if (IsTaskView(before) && before.Handle == now.Handle) return false; // was already open
            return IsTaskViewWindowClass(now.ClassName)
                || string.Equals(now.ClassName, StagingWindowClassName, System.StringComparison.Ordinal)
                || now.Handle != before.Handle;
        }

        /// <summary>True when the live foreground lock timeout is abnormally large.</summary>
        public static bool IsForegroundLockTimeoutAbnormal(uint milliseconds)
        {
            return milliseconds >= AbnormalForegroundLockTimeoutMs;
        }
    }

    /// <summary>A snapshot of the foreground window, for checking whether Task View opened.</summary>
    public struct ForegroundWindow
    {
        public ForegroundWindow(long handle, string className, bool ownedByShell)
        {
            Handle = handle;
            ClassName = className;
            OwnedByShell = ownedByShell;
        }

        /// <summary>The window handle; 0 when there is no foreground window.</summary>
        public long Handle { get; private set; }

        public string ClassName { get; private set; }

        /// <summary>The window belongs to Explorer (the shell process).</summary>
        public bool OwnedByShell { get; private set; }

        public override string ToString()
        {
            return Handle == 0 ? "none" : (ClassName ?? "?") + (OwnedByShell ? " (Explorer)" : "");
        }
    }

    /// <summary>The ways of opening Task View, in the order they are tried.</summary>
    public enum TaskViewStep
    {
        /// <summary>ShellExecute of the Task View shell folder, no keys.</summary>
        Direct,

        /// <summary>
        /// Again without keys, after giving WinGestures the right to change the foreground and
        /// passing it on to Explorer (for when the foreground lock refused the first launch).
        /// </summary>
        DirectWithPermission,

        /// <summary>Win+Tab: the last resort.</summary>
        Keys,

        /// <summary>Nothing more to do.</summary>
        Finished,
    }

    /// <summary>What happened after a direct launch.</summary>
    public enum TaskViewAttempt
    {
        /// <summary>Task View came to the front.</summary>
        Opened,

        /// <summary>The launch reported success but Task View did not come to the front in time (transient, e.g. the foreground lock).</summary>
        NotSeen,

        /// <summary>The launch itself failed: a real error.</summary>
        Failed,
    }

    /// <summary>
    /// Decides, one swipe up at a time, which way of opening Task View to try next. Pure logic.
    /// Direct first; if Task View did not appear, direct again with foreground permission; then
    /// Win+Tab. Only a real launch error counts as a permanent failure of the direct path; a
    /// Task View that did not appear (foreground lock) is transient.
    /// </summary>
    public sealed class TaskViewOpenSequence
    {
        /// <param name="alreadyOpen">
        /// Task View was in front before the swipe. Launching then closes it (like the taskbar
        /// button), so the launch is not checked and nothing is retried.
        /// </param>
        public TaskViewOpenSequence(bool alreadyOpen)
        {
            AlreadyOpen = alreadyOpen;
            Step = TaskViewStep.Direct;
            OpenedBy = TaskViewStep.Finished;
        }

        public bool AlreadyOpen { get; private set; }

        /// <summary>What to do now.</summary>
        public TaskViewStep Step { get; private set; }

        /// <summary>Wait after a direct launch and check that Task View came to the front.</summary>
        public bool ShouldVerify { get { return !AlreadyOpen; } }

        /// <summary>The step that opened (or, when already open, toggled) Task View; Finished if none did.</summary>
        public TaskViewStep OpenedBy { get; private set; }

        /// <summary>A direct launch did not bring Task View to the front (transient, logged at Info).</summary>
        public bool Refused { get; private set; }

        /// <summary>Set when a direct launch really failed: the direct path should not be used any more.</summary>
        public string PermanentProblem { get; private set; }

        /// <summary>Result of the current direct step (<see cref="TaskViewStep.Direct"/> or <see cref="TaskViewStep.DirectWithPermission"/>).</summary>
        public void Report(TaskViewAttempt result, string problem = null)
        {
            if (Step != TaskViewStep.Direct && Step != TaskViewStep.DirectWithPermission) return;
            switch (result)
            {
                case TaskViewAttempt.Opened:
                    OpenedBy = Step;
                    Step = TaskViewStep.Finished;
                    break;
                case TaskViewAttempt.NotSeen:
                    Refused = true;
                    Step = Step == TaskViewStep.Direct && !AlreadyOpen ? TaskViewStep.DirectWithPermission : TaskViewStep.Keys;
                    break;
                default:
                    PermanentProblem = problem ?? "the Task View command failed";
                    Step = TaskViewStep.Keys;
                    break;
            }
        }

        /// <summary>Result of sending Win+Tab.</summary>
        public void ReportKeys(bool sent)
        {
            if (Step != TaskViewStep.Keys) return;
            if (sent) OpenedBy = TaskViewStep.Keys;
            Step = TaskViewStep.Finished;
        }
    }
}
