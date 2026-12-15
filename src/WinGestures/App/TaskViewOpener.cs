using System;
using System.Diagnostics;
using System.Threading;
using WinGestures.Core;
using WinGestures.Native;

namespace WinGestures.App
{
    /// <summary>
    /// Opens Task View in Direct mode on its own short-lived STA thread, so the gesture worker
    /// never waits for it: direct launch, check it came to the front; if not (Windows' foreground
    /// lock), direct again with foreground permission; then Win+Tab. The order is decided by
    /// <see cref="TaskViewOpenSequence"/>.
    /// </summary>
    internal sealed class TaskViewOpener
    {
        private const int StaleAfterMs = 5000;

        private readonly object _gate = new object();
        private readonly Action<string> _directFailed;
        private int _generation;
        private bool _busy;
        private readonly Stopwatch _since = new Stopwatch();

        /// <param name="directFailed">
        /// Called (on the opener thread) when the direct launch really failed, so the caller can
        /// stop using the direct path. Not called when Task View was only refused the foreground.
        /// </param>
        public TaskViewOpener(Action<string> directFailed)
        {
            _directFailed = directFailed;
        }

        /// <summary>Logs the live foreground lock timeout at Info when a program set it abnormally large.</summary>
        public static void LogForegroundLockTimeout(string when)
        {
            uint? timeout = TaskViewLauncher.ForegroundLockTimeout();
            if (timeout.HasValue && TaskViewLaunch.IsForegroundLockTimeoutAbnormal(timeout.Value))
            {
                Logger.Info("Windows' foreground lock timeout is " + timeout.Value + " ms " + when
                    + " (the default is 200000 ms): a program changed it, so apps you type in may keep the front"
                    + " and Task View may need a retry. WinGestures does not change it.");
            }
            else
            {
                Logger.Debug("foreground lock timeout " + when + ": " + (timeout.HasValue ? timeout.Value + " ms" : "unknown"));
            }
        }

        /// <summary>Starts opening Task View; false if the previous swipe up is still being handled.</summary>
        public bool TryStart()
        {
            int generation;
            lock (_gate)
            {
                if (_busy && _since.ElapsedMilliseconds < StaleAfterMs) return false;
                _busy = true;
                _since.Restart();
                generation = ++_generation;
            }
            var thread = new Thread(() => Run(generation))
            {
                Name = "WinGestures Task View",
                IsBackground = true,
            };
            thread.SetApartmentState(ApartmentState.STA); // ShellExecute of a shell folder needs STA
            thread.Start();
            return true;
        }

        private void Run(int generation)
        {
            try
            {
                Open();
            }
            catch (Exception ex)
            {
                Logger.Error("opening Task View failed", ex);
            }
            finally
            {
                lock (_gate)
                {
                    if (generation == _generation) _busy = false;
                }
            }
        }

        private void Open()
        {
            var clock = Stopwatch.StartNew();
            uint shellPid = TaskViewLauncher.ShellProcessId();
            var before = TaskViewLauncher.Foreground(shellPid);
            var sequence = new TaskViewOpenSequence(TaskViewLaunch.IsTaskView(before));
            string problem;
            while (sequence.Step != TaskViewStep.Finished)
            {
                switch (sequence.Step)
                {
                    case TaskViewStep.Direct:
                    case TaskViewStep.DirectWithPermission:
                        if (sequence.Step == TaskViewStep.DirectWithPermission)
                        {
                            string detail;
                            TaskViewLauncher.GrantForegroundToShell(shellPid, out detail);
                            Logger.Debug("Task View retry: " + detail);
                        }
                        if (!TaskViewLauncher.Launch(out problem))
                        {
                            sequence.Report(TaskViewAttempt.Failed, problem);
                            break;
                        }
                        if (!sequence.ShouldVerify)
                        {
                            sequence.Report(TaskViewAttempt.Opened);
                            break;
                        }
                        ForegroundWindow now;
                        int ms = TaskViewLauncher.WaitUntilOpen(before, shellPid, TaskViewLaunch.VerifyTimeoutMs, out now);
                        if (ms >= 0)
                        {
                            Logger.Debug("Explorer took the front " + ms + " ms after the launch (" + now + ")");
                            sequence.Report(TaskViewAttempt.Opened);
                        }
                        else
                        {
                            Logger.Info("Task View did not come to the front within " + TaskViewLaunch.VerifyTimeoutMs + " ms of the "
                                + (sequence.Step == TaskViewStep.Direct ? "direct launch" : "retry with foreground permission")
                                + " (in front: " + now + "; Windows' foreground lock, usually because the app in front was just typed in)");
                            if (sequence.Step == TaskViewStep.Direct) LogForegroundLockTimeout("after the refusal");
                            sequence.Report(TaskViewAttempt.NotSeen);
                        }
                        break;
                    case TaskViewStep.Keys:
                        if (sequence.PermanentProblem != null)
                        {
                            Logger.Info("opening Task View directly failed, falling back to Win+Tab: " + sequence.PermanentProblem);
                            _directFailed(sequence.PermanentProblem);
                        }
                        sequence.ReportKeys(InputSender.TaskView());
                        break;
                }
            }

            long total = clock.ElapsedMilliseconds;
            switch (sequence.OpenedBy)
            {
                case TaskViewStep.Direct:
                    Logger.Debug(sequence.AlreadyOpen
                        ? "Task View was already open; sent the direct command once (" + total + " ms)"
                        : "opened Task View directly (" + total + " ms)");
                    break;
                case TaskViewStep.DirectWithPermission:
                    Logger.Debug("opened Task View directly after granting foreground permission (" + total + " ms)");
                    break;
                case TaskViewStep.Keys:
                    if (sequence.PermanentProblem == null) Logger.Info("Task View still did not come to the front; sent Win+Tab instead");
                    Logger.Debug("opened Task View with Win+Tab (" + total + " ms)");
                    break;
                default:
                    Logger.Info("TaskView was blocked by Windows (an elevated window may have focus)");
                    break;
            }
        }
    }
}
