using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using WinGestures.Native;

namespace WinGestures.App
{
    internal enum SetupChoice { Closed, Installed, RunWithoutInstalling }

    /// <summary>Shown when a downloaded copy is opened: install it as an app, or just run it.</summary>
    internal sealed class SetupForm : Form
    {
        private readonly CheckBox _startup;
        private readonly CheckBox _adminMode;
        private readonly CheckBox _autoUpdate;
        private readonly Button _install;
        private readonly Button _run;
        private bool _busy;

        public SetupChoice Choice { get; private set; }

        public bool AutomaticUpdates { get { return _autoUpdate.Checked; } }

        public SetupForm(Icon icon)
        {
            Text = "Set up WinGestures";
            Icon = icon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            Font = SystemFonts.MessageBoxFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(16);

            var table = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
            table.Controls.Add(new Label
            {
                Text = "Install WinGestures " + Updater.CurrentVersionText,
                AutoSize = true,
                Font = new Font(SystemFonts.MessageBoxFont.FontFamily, SystemFonts.MessageBoxFont.Size * 1.4f),
                Margin = new Padding(0, 0, 0, 8),
            });
            AddText(table, "Installs it for this PC in Program Files, with a Start menu entry. Windows asks for permission once. You can remove it in Settings > Apps.", 0, SystemColors.ControlText);

            _startup = new CheckBox { Text = "Start with Windows", AutoSize = true, Checked = true, Margin = new Padding(0, 12, 0, 4) };
            table.Controls.Add(_startup);
            _adminMode = new CheckBox { Text = "Work in administrator apps", AutoSize = true, Checked = AdminTask.Exists, Enabled = UserRights.CanElevate, Margin = new Padding(0, 4, 0, 0) };
            table.Controls.Add(_adminMode);
            AddText(table, UserRights.CanElevate
                ? "Many games, Task Manager and other apps run as administrator, and gestures only work there if WinGestures does too. You can change this later in Settings."
                : "Needs a Windows account that is an administrator.", 18, SystemColors.GrayText);

            _autoUpdate = new CheckBox { Text = "Install updates automatically", AutoSize = true, Checked = SettingsStore.Load().UpdatesAutomatically, Margin = new Padding(0, 8, 0, 0) };
            table.Controls.Add(_autoUpdate);
            AddText(table, "Downloads new versions from GitHub. If this is off, you decide when to install each one. You can change this later in Settings.", 18, SystemColors.GrayText);

            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = new Padding(0, 16, 0, 0) };
            _install = new Button { Text = "Install", AutoSize = true, FlatStyle = FlatStyle.System };
            _install.Click += async (s, e) => await InstallAsync();
            _run = new Button { Text = "Run without installing", AutoSize = true };
            _run.Click += (s, e) => { Choice = SetupChoice.RunWithoutInstalling; Close(); };
            buttons.Controls.Add(_run);
            buttons.Controls.Add(_install);
            table.Controls.Add(buttons);
            Controls.Add(table);
            AcceptButton = _install;

            const int setShield = 0x160C; // BCM_SETSHIELD: Windows' sign that a prompt follows
            if (!UserRights.IsElevated) _install.HandleCreated += (s, e) => SendMessage(_install.Handle, setShield, IntPtr.Zero, new IntPtr(1));
            FormClosing += (s, e) => { if (_busy) e.Cancel = true; };
        }

        private async Task InstallAsync()
        {
            bool adminMode = _adminMode.Checked, startup = _startup.Checked, autoUpdate = _autoUpdate.Checked;
            SetBusy(true);
            var result = SetupResult.Failed;
            try
            {
                result = await Task.Run(() => Installer.Install(adminMode, startup, false, autoUpdate));
            }
            catch (Exception ex)
            {
                Logger.Error("installing failed", ex);
                MessageBox.Show(this, "WinGestures could not be installed.\n\n" + ex.Message, "WinGestures", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            SetBusy(false);
            if (result != SetupResult.Done && result != SetupResult.DoneWithoutAdminMode) return; // still open, to try again

            Choice = SetupChoice.Installed;
            Hide();
            MessageBox.Show("WinGestures is installed and running. Look for its icon next to the clock, or open it from the Start menu.\n\n" +
                (result == SetupResult.DoneWithoutAdminMode
                    ? "\"Work in administrator apps\" is off: a different account gave permission, and it only works when your own account is an administrator.\n\n"
                    : "") +
                "You can delete the file you downloaded:\n" + Application.ExecutablePath,
                "WinGestures", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            UseWaitCursor = busy;
            _install.Enabled = _run.Enabled = _startup.Enabled = _autoUpdate.Enabled = !busy;
            _adminMode.Enabled = !busy && UserRights.CanElevate;
        }

        private static void AddText(TableLayoutPanel table, string text, int indent, Color color)
        {
            table.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(400, 0), ForeColor = color, Margin = new Padding(indent, 0, 0, 4) });
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    }
}
