namespace WinGestures.Core
{
    /// <summary>
    /// How Direct mode opens Task View without sending Win+Tab.
    /// Pure constants/helpers: Native must start <see cref="ExplorerExeFileName"/> with
    /// <see cref="ExplorerArguments"/> (CreateProcess / UseShellExecute=false). Do not
    /// ShellExecute <see cref="ShellFolder"/> inside this process — even on a short-lived STA
    /// thread that call can return a success code without opening Task View, so the Win+Tab
    /// fallback never runs.
    /// </summary>
    public static class TaskViewLaunch
    {
        /// <summary>Shell namespace extension behind the taskbar Task View button.</summary>
        public const string ShellFolder = "shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}";

        /// <summary>File name of the process that should host the shell folder (under %WINDIR%).</summary>
        public const string ExplorerExeFileName = "explorer.exe";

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

        /// <summary>
        /// ShellExecute return codes greater than 32 mean the shell accepted the request, not that
        /// Task View became visible. Direct mode must not treat that alone as a successful open.
        /// </summary>
        public static bool ShellExecuteCodeMeansHandled(long code)
        {
            return code > 32;
        }
    }
}
