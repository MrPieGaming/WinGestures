namespace WinGestures.Core
{
    /// <summary>
    /// How Direct mode opens Task View without sending Win+Tab.
    /// Pure constants/helpers so the Native layer cannot accidentally ShellExecute
    /// the shell folder on the MTA gesture worker (shell extensions need STA).
    /// </summary>
    public static class TaskViewLaunch
    {
        /// <summary>Shell namespace extension behind the taskbar Task View button.</summary>
        public const string ShellFolder = "shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}";

        /// <summary>
        /// Arguments for <c>explorer.exe</c>. Launch with CreateProcess
        /// (<c>UseShellExecute = false</c>); do not ShellExecute this string on an MTA thread.
        /// </summary>
        public static string ExplorerArguments
        {
            get { return ShellFolder; }
        }

        /// <summary>Foreground window class when Task View is open.</summary>
        public const string WindowClassName = "MultitaskingViewFrame";

        /// <summary>True when <paramref name="className"/> is the Task View host window.</summary>
        public static bool IsTaskViewWindowClass(string className)
        {
            return className != null
                && string.Equals(className, WindowClassName, System.StringComparison.Ordinal);
        }
    }
}
