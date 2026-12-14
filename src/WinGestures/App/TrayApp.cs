using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;
using WinGestures.Core;

namespace WinGestures.App
{
    /// <summary>The notification-area icon, its menu, and system event handling.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        private readonly NotifyIcon _tray;
        private readonly ToolStripMenuItem _enabledItem;
        private readonly ToolStripMenuItem _startupItem;
        private readonly Icon _iconOn;
        private readonly Icon _iconOff;
        private readonly GestureService _service;
        private GestureSettings _settings;
        private SettingsForm _settingsForm;
        private bool _exiting;

        public TrayApp(bool firstRun)
        {
            _settings = SettingsStore.Load();
            Logger.DebugEnabled = _settings.DebugLogging;

            _iconOn = LoadIcon();
            _iconOff = MakeDisabledIcon(_iconOn);

            _enabledItem = new ToolStripMenuItem("Enabled", null, (s, e) => ToggleEnabled());
            _startupItem = new ToolStripMenuItem("Start with Windows", null, (s, e) => ToggleStartup());
            var menu = new ContextMenuStrip();
            menu.Items.Add(_enabledItem);
            menu.Items.Add(new ToolStripMenuItem("Settings...", null, (s, e) => ShowSettings()));
            menu.Items.Add(_startupItem);
            menu.Items.Add(new ToolStripMenuItem("Open log folder", null, (s, e) => OpenLogFolder()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, (s, e) => ExitApp()));
            menu.Opening += (s, e) => _startupItem.Checked = StartupManager.IsEnabled;

            _tray = new NotifyIcon { ContextMenuStrip = menu, Visible = false };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };

            _service = new GestureService(_settings);
            try
            {
                _service.Start();
            }
            catch (Exception ex)
            {
                Logger.Error("could not install the mouse hook", ex);
                _settings.Enabled = false;
                _service.UpdateSettings(_settings);
                MessageBox.Show("WinGestures could not install its mouse hook, so gestures are off.\n\n" + ex.Message,
                    "WinGestures", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            UpdateTrayState();
            _tray.Visible = true;

            if (firstRun)
            {
                _tray.ShowBalloonTip(5000, "WinGestures is running",
                    "Hold Back and swipe to switch desktops, hold Forward to scroll. Right-click this icon for settings.",
                    ToolTipIcon.Info);
            }
        }

        private void ToggleEnabled()
        {
            _settings.Enabled = !_settings.Enabled;
            ApplySettings(_settings);
            if (_settingsForm != null && !_settingsForm.IsDisposed) _settingsForm.SetAppliedBaseline(_settings);
        }

        /// <summary>Apply or OK in the settings window. Enabled is owned by the tray menu.</summary>
        private void ApplyFromSettingsForm(GestureSettings settings)
        {
            var s = settings.Clone();
            s.Enabled = _settings.Enabled;
            ApplySettings(s);
            Logger.Info("settings applied");
        }

        private void ApplySettings(GestureSettings settings)
        {
            _settings = settings.Clone().Normalize();
            Logger.DebugEnabled = _settings.DebugLogging;
            SettingsStore.Save(_settings);
            try
            {
                _service.UpdateSettings(_settings);
                Logger.Info(_settings.Enabled ? "enabled" : "disabled");
            }
            catch (Exception ex)
            {
                Logger.Error("could not install the mouse hook", ex);
                _settings.Enabled = false;
                _service.UpdateSettings(_settings);
                SettingsStore.Save(_settings);
                MessageBox.Show("WinGestures could not install its mouse hook.\n\n" + ex.Message, "WinGestures",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            UpdateTrayState();
        }

        private void UpdateTrayState()
        {
            _enabledItem.Checked = _settings.Enabled;
            _tray.Icon = _settings.Enabled ? _iconOn : _iconOff;
            _tray.Text = _settings.Enabled ? "WinGestures" : "WinGestures (disabled)";
        }

        private void ToggleStartup()
        {
            try
            {
                bool on = !StartupManager.IsEnabled;
                StartupManager.SetEnabled(on);
                _startupItem.Checked = on;
                Logger.Info("start with Windows " + (on ? "on" : "off"));
            }
            catch (Exception ex)
            {
                Logger.Error("could not change start-up setting", ex);
                MessageBox.Show("Could not change the start-up setting.\n\n" + ex.Message, "WinGestures",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ShowSettings()
        {
            if (_settingsForm != null && !_settingsForm.IsDisposed)
            {
                _settingsForm.Activate();
                return;
            }
            _settingsForm = new SettingsForm(_settings, _iconOn);
            _settingsForm.Applied += ApplyFromSettingsForm;
            _settingsForm.FormClosed += (s, e) =>
            {
                var form = (SettingsForm)s;
                if (form.DialogResult == DialogResult.OK && !_exiting) ApplyFromSettingsForm(form.Result);
                _settingsForm = null;
            };
            _settingsForm.Show();
            _settingsForm.Activate();
        }

        private static void OpenLogFolder()
        {
            try
            {
                Directory.CreateDirectory(AppPaths.LogFolder);
                Process.Start("explorer.exe", "\"" + AppPaths.LogFolder + "\"");
            }
            catch (Exception ex)
            {
                Logger.Error("could not open the log folder", ex);
            }
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            switch (e.Reason)
            {
                case SessionSwitchReason.SessionLock:
                case SessionSwitchReason.ConsoleDisconnect:
                case SessionSwitchReason.RemoteDisconnect:
                case SessionSwitchReason.SessionLogoff:
                    Logger.Info("session " + e.Reason + ": cancelling gestures");
                    _service.CancelAll(e.Reason.ToString());
                    break;
                case SessionSwitchReason.SessionUnlock:
                case SessionSwitchReason.ConsoleConnect:
                case SessionSwitchReason.RemoteConnect:
                case SessionSwitchReason.SessionLogon:
                    Logger.Info("session " + e.Reason);
                    SafeRefresh(e.Reason.ToString());
                    break;
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                Logger.Info("suspending: cancelling gestures");
                _service.CancelAll("suspend");
            }
            else if (e.Mode == PowerModes.Resume)
            {
                Logger.Info("resumed");
                SafeRefresh("resume");
            }
        }

        private void SafeRefresh(string reason)
        {
            try
            {
                _service.Refresh(reason);
            }
            catch (Exception ex)
            {
                Logger.Error("could not reinstall the mouse hook after " + reason, ex);
            }
        }

        private void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            Logger.Info("exiting");
            if (_settingsForm != null && !_settingsForm.IsDisposed) _settingsForm.Close();
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _service.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (!_exiting)
                {
                    _exiting = true;
                    SystemEvents.SessionSwitch -= OnSessionSwitch;
                    SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                    _service.Dispose();
                    _tray.Dispose();
                }
                _iconOn.Dispose();
                _iconOff.Dispose();
            }
            base.Dispose(disposing);
        }

        internal static Icon LoadIcon()
        {
            using (var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("WinGestures.ico"))
            {
                if (stream == null) return (Icon)SystemIcons.Application.Clone();
                return new Icon(stream, SystemInformation.SmallIconSize);
            }
        }

        private static Icon MakeDisabledIcon(Icon source)
        {
            using (var src = source.ToBitmap())
            using (var dst = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(dst))
                using (var attributes = new ImageAttributes())
                {
                    var gray = new ColorMatrix(new[]
                    {
                        new[] { 0.3f, 0.3f, 0.3f, 0, 0 },
                        new[] { 0.59f, 0.59f, 0.59f, 0, 0 },
                        new[] { 0.11f, 0.11f, 0.11f, 0, 0 },
                        new[] { 0, 0, 0, 0.55f, 0 },
                        new[] { 0, 0, 0, 0, 1f },
                    });
                    attributes.SetColorMatrix(gray);
                    g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attributes);
                }
                IntPtr handle = dst.GetHicon();
                try
                {
                    using (var temp = Icon.FromHandle(handle)) return (Icon)temp.Clone();
                }
                finally
                {
                    DestroyIcon(handle);
                }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);
    }
}
