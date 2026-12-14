namespace WinGestures.Core
{
    /// <summary>
    /// How WinGestures opens Task View. Always Win+Tab (<see cref="UsesShortcutKeys"/>): starting
    /// explorer.exe with the Task View shell folder is reliable but noticeably slow, and
    /// ShellExecute of <see cref="ShellFolder"/> inside this process can return success without
    /// opening UI. Direct desktop switching does not change the Task View path.
    /// </summary>
    public static class TaskViewLaunch
    {
        /// <summary>Shell namespace extension behind the taskbar Task View button (legacy / docs).</summary>
        public const string ShellFolder = "shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}";

        /// <summary>File name formerly used for a CreateProcess handoff (not used for launch).</summary>
        public const string ExplorerExeFileName = "explorer.exe";

        /// <summary>Same string as <see cref="ShellFolder"/> (explorer.exe argument form).</summary>
        public static string ExplorerArguments
        {
            get { return ShellFolder; }
        }

        /// <summary>
        /// True: open Task View with Win+Tab. False would mean an explorer/shell::: handoff
        /// (rejected: CreateProcess is slow; in-process ShellExecute can false-succeed).
        /// </summary>
        public static bool UsesShortcutKeys
        {
            get { return true; }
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
        /// Task View became visible — one reason in-process shell::: launches are not used.
        /// </summary>
        public static bool ShellExecuteCodeMeansHandled(long code)
        {
            return code > 32;
        }
    }
}
