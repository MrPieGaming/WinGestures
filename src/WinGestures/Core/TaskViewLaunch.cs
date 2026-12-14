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

        /// <summary>Foreground window class when Task View is open on a full Windows client SKU.</summary>
        public const string WindowClassName = "MultitaskingViewFrame";

        /// <summary>True when <paramref name="className"/> is the Task View host window.</summary>
        public static bool IsTaskViewWindowClass(string className)
        {
            return className != null
                && string.Equals(className, WindowClassName, System.StringComparison.Ordinal);
        }
    }
}
