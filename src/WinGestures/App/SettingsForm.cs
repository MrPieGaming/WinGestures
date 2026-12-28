using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using WinGestures.Core;
using WinGestures.Native;

namespace WinGestures.App
{
    /// <summary>Settings window, built in code (no designer file).</summary>
    internal sealed class SettingsForm : Form
    {
        private readonly NumericUpDown _scrollSpeed;
        private readonly NumericUpDown _deadZone;
        private readonly NumericUpDown _swipeDistance;
        private readonly CheckBox _invertScroll;
        private readonly CheckBox _invertDesktop;
        private readonly CheckBox _directSwitching;
        private readonly CheckBox _debugLog;
        private readonly CheckBox _checkUpdates;
        private readonly CheckBox _autoInstall;
        private readonly CheckBox _adminMode;
        private bool _appliedAdminMode; // not part of the settings file: it's on when the scheduled task exists
        private readonly GestureSettings _original;
        private readonly Button _apply;
        private GestureSettings _applied; // what is currently in effect; Apply is enabled when the form differs

        public GestureSettings Result { get; private set; }

        /// <summary>After OK: "Work in administrator apps" as chosen, or null if it didn't change.</summary>
        public bool? AdminModeResult { get; private set; }

        public SettingsForm(GestureSettings settings, Icon icon, bool adminMode = false)
        {
            _appliedAdminMode = adminMode;
            _original = settings.Clone();
            Text = "WinGestures Settings";
            Icon = icon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            Font = SystemFonts.MessageBoxFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            ShowInTaskbar = true;
            Padding = new Padding(12);

            var table = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            AddHeader(table, "Drag scrolling (hold Forward and move)");
            _scrollSpeed = AddNumber(table, "Scroll speed (%)", GestureSettings.MinScrollSpeedPercent, GestureSettings.MaxScrollSpeedPercent, 10, 0,
                "How far the page scrolls for each bit of mouse movement.");
            _deadZone = AddNumber(table, "Dead zone (px)", GestureSettings.MinDeadZone, GestureSettings.MaxDeadZone, 1, 0,
                "Moving less than this from where you pressed still counts as a normal Forward click.");
            _invertScroll = AddCheck(table, "Invert scroll direction (mouse down scrolls up)");

            AddHeader(table, "Desktop swipes (hold Back)");
            _swipeDistance = AddNumber(table, "Swipe distance (px)", GestureSettings.MinSwipeDistance, GestureSettings.MaxSwipeDistance, 5, 0,
                "How far to move while holding Back before a swipe counts.");
            _invertDesktop = AddCheck(table, "Invert desktop direction (swipe left goes to the desktop on the left)");
            _directSwitching = AddCheck(table, "Switch desktops and open Task View directly (experimental)");
            AddHint(table, "Works even while Parsec or Remote Desktop captures the keyboard. Off: sends Win+Ctrl+Arrow and Win+Tab.");

            AddHeader(table, "Administrator apps");
            _adminMode = AddCheck(table, "Work in administrator apps");
            _adminMode.Checked = adminMode;
            _adminMode.Enabled = AppPaths.IsInstalledCopy && UserRights.CanElevate;
            AddHint(table, !AppPaths.IsInstalledCopy ? "Install WinGestures first: right-click its icon next to the clock and choose Install WinGestures."
                : !UserRights.CanElevate ? "Needs a Windows account that is an administrator."
                : "Many games, Task Manager and other apps run as administrator. Windows asks for permission once, and WinGestures restarts.");

            AddHeader(table, "Updates (version " + Updater.CurrentVersionText + ")");
            _checkUpdates = AddCheck(table, "Check for updates automatically (once a day, from GitHub)");
            _autoInstall = AddCheck(table, "Install updates automatically");
            if (Updater.NeedsPermission) AddHint(table, "Windows asks for permission for each update, unless \"Work in administrator apps\" is on.");
            _checkUpdates.CheckedChanged += (s, e) => _autoInstall.Enabled = _checkUpdates.Checked;

            AddHeader(table, "Troubleshooting");
            _debugLog = AddCheck(table, "Debug logging of button and gesture events");

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 12, 0, 0),
            };
            _apply = new Button { Text = "Apply", AutoSize = true, Enabled = false };
            _apply.Click += (s, e) => ApplyNow();
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var ok = new Button { Text = "OK", AutoSize = true };
            ok.Click += (s, e) => { Result = Collect(); AdminModeResult = ChangedAdminMode; DialogResult = DialogResult.OK; Close(); };
            var defaults = new Button { Text = "Restore defaults", AutoSize = true };
            defaults.Click += (s, e) => Fill(new GestureSettings());
            // Right to left: Apply ends up rightmost, as in standard Windows dialogs.
            buttons.Controls.Add(_apply);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            buttons.Controls.Add(defaults);
            table.Controls.Add(buttons, 0, table.RowCount);
            table.SetColumnSpan(buttons, 2);
            table.RowCount++;

            Controls.Add(table);
            AcceptButton = ok;
            CancelButton = cancel;
            Fill(settings);
            _applied = settings.Clone().Normalize();

            foreach (var n in new[] { _scrollSpeed, _deadZone, _swipeDistance })
            {
                var number = n;
                number.ValueChanged += (s, e) => { number.Tag = number.Value; UpdateApplyButton(); };
                number.TextChanged += (s, e) => UpdateApplyButton(); // while typing, before the value is committed
            }
            foreach (var c in new[] { _invertScroll, _invertDesktop, _directSwitching, _debugLog, _checkUpdates, _autoInstall, _adminMode })
                c.CheckedChanged += (s, e) => UpdateApplyButton();
            UpdateApplyButton();
        }

        /// <summary>Raised when Apply is clicked, with the settings to apply. The window stays open.</summary>
        public event Action<GestureSettings> Applied;

        /// <summary>Raised by Apply, after <see cref="Applied"/>, when "Work in administrator apps" changed.</summary>
        public event Action<bool> AdminModeChanged;

        private bool? ChangedAdminMode
        {
            get { return _adminMode.Checked != _appliedAdminMode ? _adminMode.Checked : (bool?)null; }
        }

        /// <summary>Shows what administrator mode really is, for example after the prompt was declined.</summary>
        public void SetAdminMode(bool on)
        {
            _appliedAdminMode = on;
            _adminMode.Checked = on;
            UpdateApplyButton();
        }

        /// <summary>
        /// Called by the owner when the applied settings change from outside (for example
        /// Enabled from the tray menu), so Apply compares against the right baseline.
        /// </summary>
        public void SetAppliedBaseline(GestureSettings settings)
        {
            _applied = settings.Clone().Normalize();
            _original.Enabled = _applied.Enabled;
            UpdateApplyButton();
        }

        private void ApplyNow()
        {
            var s = Collect(); // reading Value commits any number still being typed
            _applied = s.Clone();
            var handler = Applied;
            if (handler != null) handler(s);
            var adminMode = ChangedAdminMode;
            if (adminMode.HasValue)
            {
                _appliedAdminMode = adminMode.Value;
                var changed = AdminModeChanged;
                if (changed != null) changed(adminMode.Value);
            }
            UpdateApplyButton();
        }

        private void UpdateApplyButton()
        {
            if (_apply == null || _applied == null) return;
            _apply.Enabled = ChangedAdminMode.HasValue || Peek().ToText() != _applied.ToText();
        }

        /// <summary>
        /// The settings as currently shown, without committing a number that is still being typed
        /// (committing would rewrite the box mid-edit).
        /// </summary>
        private GestureSettings Peek()
        {
            var s = _applied.Clone();
            s.ScrollSpeedPercent = (int)PeekNumber(_scrollSpeed);
            s.DeadZone = (int)PeekNumber(_deadZone);
            s.SwipeDistance = (int)PeekNumber(_swipeDistance);
            s.InvertScroll = _invertScroll.Checked;
            s.InvertDesktopDirection = _invertDesktop.Checked;
            s.DirectSwitching = _directSwitching.Checked;
            s.DebugLogging = _debugLog.Checked;
            s.CheckForUpdates = _checkUpdates.Checked;
            s.InstallUpdatesAutomatically = _autoInstall.Checked;
            return s.Normalize();
        }

        private static decimal PeekNumber(NumericUpDown n)
        {
            decimal v;
            if (decimal.TryParse(n.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out v))
            {
                v = Math.Max(n.Minimum, Math.Min(n.Maximum, v));
                return Math.Round(v, n.DecimalPlaces);
            }
            return n.Tag is decimal ? (decimal)n.Tag : n.Minimum;
        }

        private void Fill(GestureSettings s)
        {
            s = s.Clone().Normalize();
            _scrollSpeed.Value = s.ScrollSpeedPercent;
            _deadZone.Value = s.DeadZone;
            _swipeDistance.Value = s.SwipeDistance;
            _invertScroll.Checked = s.InvertScroll;
            _invertDesktop.Checked = s.InvertDesktopDirection;
            _directSwitching.Checked = s.DirectSwitching;
            _debugLog.Checked = s.DebugLogging;
            _checkUpdates.Checked = s.CheckForUpdates;
            _autoInstall.Checked = s.InstallUpdatesAutomatically;
            _autoInstall.Enabled = s.CheckForUpdates;
            foreach (var n in new[] { _scrollSpeed, _deadZone, _swipeDistance }) n.Tag = n.Value;
            UpdateApplyButton();
        }

        private GestureSettings Collect()
        {
            var s = _original.Clone();
            s.ScrollSpeedPercent = (int)_scrollSpeed.Value;
            s.DeadZone = (int)_deadZone.Value;
            s.SwipeDistance = (int)_swipeDistance.Value;
            s.InvertScroll = _invertScroll.Checked;
            s.InvertDesktopDirection = _invertDesktop.Checked;
            s.DirectSwitching = _directSwitching.Checked;
            s.DebugLogging = _debugLog.Checked;
            s.CheckForUpdates = _checkUpdates.Checked;
            s.InstallUpdatesAutomatically = _autoInstall.Checked;
            return s.Normalize();
        }

        private static void AddHeader(TableLayoutPanel table, string text)
        {
            var label = new Label
            {
                Text = text,
                AutoSize = true,
                Font = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold),
                Margin = new Padding(0, table.RowCount == 0 ? 0 : 12, 0, 4),
            };
            table.Controls.Add(label, 0, table.RowCount);
            table.SetColumnSpan(label, 2);
            table.RowCount++;
        }

        private static NumericUpDown AddNumber(TableLayoutPanel table, string text, decimal min, decimal max, decimal step, int decimals, string help)
        {
            var label = new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(12, 6, 12, 0) };
            var number = new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Increment = step,
                DecimalPlaces = decimals,
                Width = 80,
                Anchor = AnchorStyles.Left,
                TextAlign = HorizontalAlignment.Right,
            };
            table.Controls.Add(label, 0, table.RowCount);
            table.Controls.Add(number, 1, table.RowCount);
            table.RowCount++;

            AddHint(table, help);
            return number;
        }

        private static void AddHint(TableLayoutPanel table, string help)
        {
            var hint = new Label
            {
                Text = help,
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(12, 0, 3, 4),
                MaximumSize = new Size(420, 0),
            };
            table.Controls.Add(hint, 0, table.RowCount);
            table.SetColumnSpan(hint, 2);
            table.RowCount++;
        }

        private static CheckBox AddCheck(TableLayoutPanel table, string text)
        {
            var check = new CheckBox { Text = text, AutoSize = true, Margin = new Padding(12, 4, 3, 4) };
            table.Controls.Add(check, 0, table.RowCount);
            table.SetColumnSpan(check, 2);
            table.RowCount++;
            return check;
        }
    }
}
