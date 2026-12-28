using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using SynchronizationContext = System.Threading.SynchronizationContext;
using ThreadPool = System.Threading.ThreadPool;
using RegisteredWaitHandle = System.Threading.RegisteredWaitHandle;
using System.Windows.Forms;
using Microsoft.Win32;
using WinGestures.Core;
using WinGestures.Native;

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
        private readonly RegisteredWaitHandle _showWait, _exitWait;

        /// <summary>What to do once this copy has fully stopped, such as starting another one.</summary>
        public Action AfterExit { get; private set; }

        /// <summary>"Install WinGestures..." was chosen.</summary>
        public bool OpenSetupAfterExit { get; private set; }

        // Direct desktop switching status: a read-only line with a lime "LED" dot when on.
        private readonly StatusLineItem _directItem;
        private readonly Bitmap _dotOn = MakeDot(Color.FromArgb(57, 255, 20), Color.FromArgb(30, 170, 10), glow: true);
        private readonly Bitmap _dotOff = MakeDot(Color.FromArgb(150, 150, 150), Color.FromArgb(120, 120, 120));
        private readonly SynchronizationContext _ui;
        private bool _statusLineClicked;

        /// <summary>
        /// A menu line that shows a status: never highlighted or selected, and (with the menu's
        /// Closing handler) clicking it does nothing. Unlike a disabled item, its dot keeps its colour.
        /// </summary>
        private sealed class StatusLineItem : ToolStripMenuItem
        {
            public StatusLineItem(string text, Image image) : base(text, image) { }

            public override bool CanSelect { get { return false; } }
        }

        // Updates
        private readonly StartupOptions _options;
        private readonly ToolStripMenuItem _updateItem;
        private readonly Timer _updateTimer = new Timer();
        private DateTime _lastUpdateCheck = DateTime.MinValue;
        private ReleaseInfo _available;
        private Version _notifiedVersion;
        private Version _failedVersion;
        private bool _updateBusy;
        private bool _balloonIsUpdate;
        private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);

        public TrayApp(bool firstRun, StartupOptions options, SingleInstance instance)
        {
            _options = options ?? new StartupOptions();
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
            _directItem = new StatusLineItem("Direct desktop switching: checking...", _dotOff);
            menu.Items.Add(_directItem); // a section of its own: status only
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("WinGestures " + Updater.CurrentVersionText + (UserRights.IsElevated ? " (administrator)" : "")) { Enabled = false });
            menu.ItemClicked += (s, e) => _statusLineClicked = e.ClickedItem == _directItem;
            menu.Closing += (s, e) =>
            {
                // The status line is read-only: clicking it keeps the menu open and does nothing.
                if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && _statusLineClicked) e.Cancel = true;
                _statusLineClicked = false;
            };
            _updateItem = new ToolStripMenuItem("Check for updates...", null, (s, e) => OnUpdateMenuItem());
            menu.Items.Add(_updateItem);
            if (!AppPaths.IsInstalledCopy)
                menu.Items.Add(new ToolStripMenuItem("Install WinGestures...", null, (s, e) => { OpenSetupAfterExit = true; ExitApp(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, (s, e) => ExitApp()));
            menu.Opening += (s, e) => _startupItem.Checked = StartupManager.IsEnabled;
            menu.ShowItemToolTips = true;
            _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext(); // the menu created the Forms context

            _tray = new NotifyIcon { ContextMenuStrip = menu, Visible = false };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
            _tray.BalloonTipClicked += (s, e) => { if (_balloonIsUpdate && _available != null) PromptInstall(_available); };
            _tray.BalloonTipClosed += (s, e) => _balloonIsUpdate = false;

            _service = new GestureService(_settings);
            _service.DirectSwitchingChanged += (status, notify) => _ui.Post(_ => OnDirectSwitchingChanged(status, notify), null);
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
            _showWait = OnSignal(instance.ShowRequested, ShowSettings);
            _exitWait = OnSignal(instance.ExitRequested, ExitApp);

            bool missingRights = AppPaths.IsInstalledCopy && !UserRights.IsElevated && AdminTask.Exists;
            if (missingRights) Logger.Info("administrator mode is on, but Windows started WinGestures without administrator rights");
            if (_options.UpdatedFrom != null)
            {
                Logger.Info("updated from " + _options.UpdatedFrom + " to " + Updater.CurrentVersionText);
                _tray.ShowBalloonTip(5000, "WinGestures was updated",
                    "Now running version " + Updater.CurrentVersionText + " (was " + _options.UpdatedFrom + ")." +
                    (AppPaths.IsInstalledCopy ? "" : " Right-click this icon to install it as a Windows app."), ToolTipIcon.Info);
            }
            else if (missingRights)
            {
                _tray.ShowBalloonTip(10000, "Gestures won't work in administrator apps",
                    "Windows started WinGestures without administrator rights. Everything else works.", ToolTipIcon.Warning);
            }
            else if (firstRun)
            {
                _tray.ShowBalloonTip(5000, "WinGestures is running",
                    "Hold Back and swipe to switch desktops, hold Forward to scroll. Right-click this icon for settings.",
                    ToolTipIcon.Info);
            }

            if (!_options.NoUpdateCheck)
            {
                // First check a minute after start (or at once with --update-now), then hourly ticks
                // that check when a day has passed.
                _updateTimer.Interval = _options.UpdateNow ? 1000 : 60 * 1000;
                _updateTimer.Tick += (s, e) => OnUpdateTimer();
                _updateTimer.Start();
            }
        }

        /// <summary>Runs an action on the UI thread whenever another WinGestures.exe asks for it.</summary>
        private RegisteredWaitHandle OnSignal(System.Threading.EventWaitHandle signal, Action action)
        {
            return ThreadPool.RegisterWaitForSingleObject(signal,
                (state, timedOut) => _ui.Post(_ => { if (!_exiting) action(); }, null), null, System.Threading.Timeout.Infinite, false);
        }

        // ---------------- updates ----------------

        private void OnUpdateTimer()
        {
            _updateTimer.Interval = 60 * 60 * 1000;
            if (_updateBusy || _exiting) return;

            // An update found earlier that waited for an idle moment.
            if (_available != null && WantsAutoInstall && !Equals(_available.Version, _failedVersion))
            {
                InstallUpdate(_available, automatic: true);
                return;
            }

            bool due = _options.UpdateNow || (_settings.CheckForUpdates && DateTime.UtcNow - _lastUpdateCheck >= UpdateCheckInterval);
            if (due) CheckForUpdates(manual: false);
        }

        private bool WantsAutoInstall
        {
            // Without administrator rights the installed copy can't update silently: it notifies instead.
            get { return !Updater.NeedsPermission && (_options.UpdateNow || (_settings.CheckForUpdates && _settings.InstallUpdatesAutomatically)); }
        }

        private void OnUpdateMenuItem()
        {
            if (_available != null) PromptInstall(_available);
            else CheckForUpdates(manual: true);
        }

        private async void CheckForUpdates(bool manual)
        {
            if (_updateBusy) return;
            _updateBusy = true;
            SetUpdateItem("Checking for updates...", false);
            ReleaseInfo release = null;
            try
            {
                release = await Updater.GetLatestAsync();
                _lastUpdateCheck = DateTime.UtcNow;
                bool newer = release.IsInstallable && Updater.IsNewerThanCurrent(release);
                Logger.Info("update check: latest release " + release.Tag + (newer ? ", newer than " + Updater.CurrentVersionText : ", up to date"));
                _available = newer ? release : null;
            }
            catch (Exception ex)
            {
                Logger.Error("update check failed", ex);
                if (manual) OfferReleasesPage("WinGestures could not check for updates.\n\n" + ex.Message);
            }
            finally
            {
                _updateBusy = false;
                RefreshUpdateItem();
            }

            if (_exiting || release == null) return;
            if (_available == null)
            {
                if (manual)
                    MessageBox.Show("You have the latest version of WinGestures (" + Updater.CurrentVersionText + ").", "WinGestures",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (manual) PromptInstall(_available);
            else if (WantsAutoInstall) InstallUpdate(_available, automatic: true);
            else if (!Equals(_notifiedVersion, _available.Version))
            {
                _notifiedVersion = _available.Version;
                _balloonIsUpdate = true;
                _tray.ShowBalloonTip(10000, "WinGestures " + _available.Version + " is available",
                    "Click here to install it, or use Install update in the tray menu.", ToolTipIcon.Info);
            }
        }

        private void PromptInstall(ReleaseInfo release)
        {
            if (_updateBusy) return;
            var answer = MessageBox.Show(
                "WinGestures " + release.Version + " is available (you have " + Updater.CurrentVersionText + ").\n\n" +
                "Yes: download and install it now. WinGestures restarts by itself." + (Updater.NeedsPermission ? " Windows asks for permission first." : "") + "\n" +
                "No: open the release page to see what changed.",
                "WinGestures update", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Information);
            if (answer == DialogResult.Yes) InstallUpdate(release, automatic: false);
            else if (answer == DialogResult.No) OpenUrl(release.PageUrl ?? Updater.ReleasesPage);
        }

        private async void InstallUpdate(ReleaseInfo release, bool automatic)
        {
            if (_updateBusy || _exiting) return;
            // Never restart under the user's hand: wait for an idle moment (the timer retries).
            if (automatic && _service.IsGestureActive) return;

            _updateBusy = true;
            SetUpdateItem("Downloading update...", false);
            try
            {
                if (Updater.NeedsPermission)
                {
                    var result = await System.Threading.Tasks.Task.Run(() => Installer.Update());
                    if (result != SetupResult.Done || _exiting) return; // declined, or setup already said what went wrong
                    string from = Updater.CurrentVersionText;
                    AfterExit = () => Process.Start(AppPaths.InstalledExe, "--updated-from " + from);
                    ExitApp();
                    return;
                }
                string file = await Updater.DownloadAsync(release);
                if (_exiting) return;
                for (int i = 0; i < 600 && _service.IsGestureActive; i++) await System.Threading.Tasks.Task.Delay(500);

                Logger.Info("installing update " + release.Version);
                Updater.InstallAndRestart(file, release.Version, Updater.CurrentVersionText);
                ExitApp();
            }
            catch (Exception ex)
            {
                Logger.Error("update to " + release.Version + " failed", ex);
                _failedVersion = release.Version;
                string why = ex is UnauthorizedAccessException
                    ? "WinGestures cannot replace its own file in\n" + Path.GetDirectoryName(Application.ExecutablePath) +
                      "\n\nMove WinGestures.exe to a folder you can write to (for example in your user folder), or download the update yourself."
                    : ex.Message;
                if (automatic)
                {
                    _balloonIsUpdate = true;
                    _tray.ShowBalloonTip(10000, "WinGestures could not update itself",
                        "Click here for details, or see the log. You can download version " + release.Version + " from GitHub.", ToolTipIcon.Warning);
                }
                else
                {
                    OfferReleasesPage("Updating to " + release.Version + " failed.\n\n" + why);
                }
            }
            finally
            {
                _updateBusy = false;
                if (!_exiting) RefreshUpdateItem();
            }
        }

        private void RefreshUpdateItem()
        {
            if (_available != null) SetUpdateItem("Install update " + _available.Version + "...", true, bold: true);
            else SetUpdateItem("Check for updates...", true);
        }

        private void SetUpdateItem(string text, bool enabled, bool bold = false)
        {
            _updateItem.Text = text;
            _updateItem.Enabled = enabled;
            _updateItem.Font = new Font(_updateItem.Font, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        private void OfferReleasesPage(string message)
        {
            if (MessageBox.Show(message + "\n\nOpen the WinGestures release page?", "WinGestures",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                OpenUrl(Updater.ReleasesPage);
        }

        private static void OpenUrl(string url)
        {
            try
            {
                UserRights.OpenAsNormalUser(url);
            }
            catch (Exception ex)
            {
                Logger.Error("could not open " + url, ex);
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

        // ---------------- direct desktop switching ----------------

        private void OnDirectSwitchingChanged(DirectSwitchStatus status, bool notify)
        {
            if (_exiting) return;
            switch (status.Mode)
            {
                case DirectSwitchMode.Active:
                    _directItem.Text = "Direct desktop switching: on";
                    _directItem.Image = _dotOn;
                    _directItem.ToolTipText = "Desktop swipes and Task View go straight to Windows, so they also work while Parsec or Remote Desktop captures the keyboard.";
                    break;
                case DirectSwitchMode.Off:
                    _directItem.Text = "Direct desktop switching: off";
                    _directItem.Image = _dotOff;
                    _directItem.ToolTipText = "Turned off in Settings: swipes send Win+Ctrl+Arrow and Win+Tab.";
                    break;
                default:
                    _directItem.Text = "Direct desktop switching: unavailable";
                    _directItem.Image = _dotOff;
                    _directItem.ToolTipText = "Using shortcut keys instead, which Parsec or Remote Desktop can capture. Reason: " + status.Detail +
                        ". WinGestures tries again after sleep or unlock, or when you turn the setting off and on.";
                    break;
            }
            if (notify) ShowFallbackBalloon(status);
        }

        private void ShowFallbackBalloon(DirectSwitchStatus status)
        {
            _balloonIsUpdate = false;
            _tray.ShowBalloonTip(10000, "Desktop swipes switched to shortcut keys",
                "Direct desktop switching isn't working (" + status.Detail + "). Swipes still work, but not while Parsec or Remote Desktop captures the keyboard.",
                ToolTipIcon.Warning);
        }

        /// <summary>A small round "LED" for the status line: a filled circle, with a soft halo when lit.</summary>
        private static Bitmap MakeDot(Color fill, Color rim, bool glow = false)
        {
            var bmp = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(bmp))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(Color.FromArgb(41, rim), 0.5f)) // at this size, only a soft edge
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                // 3.5 px across, centred in the 16 px image slot.
                var r = new RectangleF(6.25f, 6.25f, 3.5f, 3.5f);
                if (glow)
                {
                    // Fades from the dot's edge to nothing 2.25 px further out.
                    var halo = RectangleF.Inflate(r, 2.25f, 2.25f);
                    using (var path = new GraphicsPath())
                    {
                        path.AddEllipse(halo);
                        using (var light = new PathGradientBrush(path))
                        {
                            float focus = r.Width / halo.Width;
                            light.CenterColor = Color.FromArgb(126, fill);
                            light.SurroundColors = new[] { Color.FromArgb(0, fill) };
                            light.FocusScales = new PointF(focus, focus);
                            g.FillPath(light, path);
                        }
                    }
                }
                g.FillEllipse(brush, r);
                g.DrawEllipse(pen, r);
            }
            return bmp;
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
            _settingsForm = new SettingsForm(_settings, _iconOn, AdminTask.Exists);
            _settingsForm.Applied += ApplyFromSettingsForm;
            _settingsForm.AdminModeChanged += ChangeAdminMode;
            _settingsForm.FormClosed += (s, e) =>
            {
                var form = (SettingsForm)s;
                _settingsForm = null;
                if (form.DialogResult != DialogResult.OK || _exiting) return;
                ApplyFromSettingsForm(form.Result);
                if (form.AdminModeResult.HasValue) ChangeAdminMode(form.AdminModeResult.Value);
            };
            _settingsForm.Show();
            _settingsForm.Activate();
        }

        /// <summary>
        /// "Work in administrator apps" in Settings. A program can't change its own rights, so
        /// WinGestures restarts, with administrator rights or without.
        /// </summary>
        private async void ChangeAdminMode(bool on)
        {
            var result = SetupResult.Failed;
            try
            {
                result = await System.Threading.Tasks.Task.Run(() => Installer.SetAdminMode(on));
            }
            catch (Exception ex)
            {
                Logger.Error("could not change administrator mode", ex);
                MessageBox.Show("Could not change \"Work in administrator apps\".\n\n" + ex.Message, "WinGestures", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            if (_exiting) return;
            if (result == SetupResult.Done)
            {
                Logger.Info("work in administrator apps " + (on ? "on" : "off") + ": restarting");
                AfterExit = Installer.StartInstalledCopy;
                ExitApp();
                return;
            }
            if (result == SetupResult.DoneWithoutAdminMode)
                MessageBox.Show("A different account gave permission. \"Work in administrator apps\" only works when your own Windows account is an administrator.",
                    "WinGestures", MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (_settingsForm != null && !_settingsForm.IsDisposed) _settingsForm.SetAdminMode(AdminTask.Exists);
        }

        private static void OpenLogFolder()
        {
            try
            {
                UserRights.RunAsNormalUser(() => Directory.CreateDirectory(AppPaths.LogFolder));
                UserRights.OpenAsNormalUser(AppPaths.LogFolder);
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
            if (_showWait != null) _showWait.Unregister(null);
            if (_exitWait != null) _exitWait.Unregister(null);
            _updateTimer.Stop();
            _updateTimer.Dispose();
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
                _dotOn.Dispose();
                _dotOff.Dispose();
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
