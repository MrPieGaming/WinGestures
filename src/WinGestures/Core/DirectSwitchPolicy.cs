namespace WinGestures.Core
{
    public enum DirectSwitchMode
    {
        /// <summary>Turned off in Settings: the shortcut keys are used.</summary>
        Off,

        /// <summary>Desktop swipes go straight to Windows (green dot). Task View always uses Win+Tab.</summary>
        Active,

        /// <summary>Turned on, but Windows did not allow desktop switching: the shortcut keys are used.</summary>
        Fallback,
    }

    /// <summary>A snapshot of how desktop switching is being sent.</summary>
    public sealed class DirectSwitchStatus
    {
        public DirectSwitchStatus(DirectSwitchMode mode, string detail)
        {
            Mode = mode;
            Detail = detail ?? "";
        }

        public DirectSwitchMode Mode { get; private set; }

        /// <summary>Why the keys are used, when <see cref="Mode"/> is Fallback.</summary>
        public string Detail { get; private set; }

        public override bool Equals(object obj)
        {
            var o = obj as DirectSwitchStatus;
            return o != null && o.Mode == Mode && o.Detail == Detail;
        }

        public override int GetHashCode()
        {
            return (int)Mode * 397 ^ Detail.GetHashCode();
        }

        public override string ToString()
        {
            return Mode + (Detail.Length > 0 ? " (" + Detail + ")" : "");
        }
    }

    /// <summary>
    /// Decides whether desktop switching goes straight to Windows or falls back to the shortcut
    /// keys, and when the user is told about a fallback (once per run). Task View always uses
    /// Win+Tab: explorer.exe / in-process shell::: launches were either slow or could report
    /// success without opening UI. Pure logic, no Win32.
    /// </summary>
    public sealed class DirectSwitchPolicy
    {
        private bool _enabled = true;
        private bool _desktopsOk;
        private string _desktopsProblem = "not checked yet";
        private bool _notified;

        /// <summary>The Settings switch.</summary>
        public bool Enabled
        {
            get { return _enabled; }
            set { _enabled = value; }
        }

        public bool UseDirectDesktops { get { return _enabled && _desktopsOk; } }

        /// <summary>Always false: Task View is opened with Win+Tab for speed and reliability.</summary>
        public bool UseDirectTaskView { get { return false; } }

        public DirectSwitchStatus Status
        {
            get
            {
                if (!_enabled) return new DirectSwitchStatus(DirectSwitchMode.Off, "");
                if (!_desktopsOk) return new DirectSwitchStatus(DirectSwitchMode.Fallback, "desktop switching: " + _desktopsProblem);
                return new DirectSwitchStatus(DirectSwitchMode.Active, "");
            }
        }

        /// <summary>Result of checking (or re-checking) the Windows desktop interface.</summary>
        public void DesktopsChecked(bool ok, string problem)
        {
            _desktopsOk = ok;
            _desktopsProblem = ok ? null : problem ?? "not available";
        }

        /// <summary>Ignored: Task View is not opened via a direct launch path.</summary>
        public void TaskViewChecked(bool ok, string problem)
        {
        }

        /// <summary>A direct desktop switch failed: use the keys from now on.</summary>
        public void DesktopSwitchFailed(string problem)
        {
            DesktopsChecked(false, problem);
        }

        /// <summary>Ignored: Task View always uses Win+Tab.</summary>
        public void TaskViewFailed(string problem)
        {
            TaskViewChecked(false, problem);
        }

        /// <summary>
        /// True once per run, the first time the status is Fallback: the moment to tell the user.
        /// Turning the feature off never notifies.
        /// </summary>
        public bool TakeFallbackNotification()
        {
            if (_notified || Status.Mode != DirectSwitchMode.Fallback) return false;
            _notified = true;
            return true;
        }
    }
}
