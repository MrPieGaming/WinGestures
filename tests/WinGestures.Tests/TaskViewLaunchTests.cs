using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class TaskViewLaunchTests
    {
        private static readonly ForegroundWindow Chrome = new ForegroundWindow(100, "Chrome_WidgetWin_1", false);
        private static readonly ForegroundWindow TaskView = new ForegroundWindow(200, "XamlExplorerHostIslandWindow", true);
        private static readonly ForegroundWindow None = new ForegroundWindow(0, null, false);

        [Fact]
        public void ExplorerArgumentsAreTheTaskViewShellFolder()
        {
            Assert.Equal("shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}", TaskViewLaunch.ExplorerArguments);
            Assert.Equal(TaskViewLaunch.ShellFolder, TaskViewLaunch.ExplorerArguments);
        }

        [Fact]
        public void RecognisesTaskViewWindowClass()
        {
            Assert.True(TaskViewLaunch.IsTaskViewWindowClass("MultitaskingViewFrame"));
            Assert.True(TaskViewLaunch.IsTaskViewWindowClass("XamlExplorerHostIslandWindow"));
            Assert.False(TaskViewLaunch.IsTaskViewWindowClass("Shell_TrayWnd"));
            Assert.False(TaskViewLaunch.IsTaskViewWindowClass("xamlexplorerhostislandwindow"));
            Assert.False(TaskViewLaunch.IsTaskViewWindowClass(null));
            Assert.False(TaskViewLaunch.IsTaskViewWindowClass(""));
        }

        [Fact]
        public void TaskViewMustBeExplorersForegroundWindow()
        {
            Assert.True(TaskViewLaunch.IsTaskView(TaskView));
            Assert.True(TaskViewLaunch.IsTaskView(new ForegroundWindow(5, "MultitaskingViewFrame", true)));
            Assert.False(TaskViewLaunch.IsTaskView(new ForegroundWindow(5, "XamlExplorerHostIslandWindow", false)));
            Assert.False(TaskViewLaunch.IsTaskView(new ForegroundWindow(0, "XamlExplorerHostIslandWindow", true)));
            Assert.False(TaskViewLaunch.IsTaskView(new ForegroundWindow(5, "CabinetWClass", true))); // a File Explorer window
            Assert.False(TaskViewLaunch.IsTaskView(Chrome));
        }

        [Fact]
        public void OpenedWhenTaskViewComesToTheFront()
        {
            Assert.True(TaskViewLaunch.HasOpened(Chrome, TaskView));
            Assert.True(TaskViewLaunch.HasOpened(None, TaskView));
            Assert.False(TaskViewLaunch.HasOpened(Chrome, Chrome));
            Assert.False(TaskViewLaunch.HasOpened(Chrome, None));
            Assert.False(TaskViewLaunch.HasOpened(TaskView, TaskView)); // was already in front
            Assert.True(TaskViewLaunch.HasOpened(TaskView, new ForegroundWindow(300, "XamlExplorerHostIslandWindow", true)));
        }

        [Fact]
        public void ExplorerTakingTheFrontCountsEvenBeforeTaskViewIsDrawn()
        {
            // The first open in a session: Explorer's staging window comes to the front first.
            Assert.True(TaskViewLaunch.HasOpened(Chrome, new ForegroundWindow(400, "ForegroundStaging", true)));
            Assert.True(TaskViewLaunch.HasOpened(Chrome, new ForegroundWindow(400, "SomethingNew", true)));
            // Not Explorer's: some other app came to the front.
            Assert.False(TaskViewLaunch.HasOpened(Chrome, new ForegroundWindow(400, "ForegroundStaging", false)));
            // The desktop (Explorer's) was in front and still is: nothing happened yet.
            var desktop = new ForegroundWindow(500, "Progman", true);
            Assert.False(TaskViewLaunch.HasOpened(desktop, desktop));
            Assert.True(TaskViewLaunch.HasOpened(desktop, TaskView));
            Assert.True(TaskViewLaunch.HasOpened(desktop, new ForegroundWindow(400, "ForegroundStaging", true)));
        }

        [Fact]
        public void ForegroundLockTimeoutOfAnHourOrMoreIsAbnormal()
        {
            Assert.False(TaskViewLaunch.IsForegroundLockTimeoutAbnormal(0));
            Assert.False(TaskViewLaunch.IsForegroundLockTimeoutAbnormal(200000)); // Windows' default
            Assert.False(TaskViewLaunch.IsForegroundLockTimeoutAbnormal(3599999));
            Assert.True(TaskViewLaunch.IsForegroundLockTimeoutAbnormal(3600000));
            Assert.True(TaskViewLaunch.IsForegroundLockTimeoutAbnormal(2147483647));
            Assert.True(TaskViewLaunch.IsForegroundLockTimeoutAbnormal(uint.MaxValue));
        }

        [Fact]
        public void DirectLaunchThatOpensFinishesAtOnce()
        {
            var s = new TaskViewOpenSequence(false);
            Assert.Equal(TaskViewStep.Direct, s.Step);
            Assert.True(s.ShouldVerify);
            s.Report(TaskViewAttempt.Opened);
            Assert.Equal(TaskViewStep.Finished, s.Step);
            Assert.Equal(TaskViewStep.Direct, s.OpenedBy);
            Assert.False(s.Refused);
            Assert.Null(s.PermanentProblem);
        }

        [Fact]
        public void RefusalRetriesWithPermissionBeforeAnyKeys()
        {
            var s = new TaskViewOpenSequence(false);
            s.Report(TaskViewAttempt.NotSeen);
            Assert.Equal(TaskViewStep.DirectWithPermission, s.Step);
            Assert.True(s.Refused);
            s.Report(TaskViewAttempt.Opened);
            Assert.Equal(TaskViewStep.Finished, s.Step);
            Assert.Equal(TaskViewStep.DirectWithPermission, s.OpenedBy);
            Assert.Null(s.PermanentProblem); // transient: the direct path stays in use
        }

        [Fact]
        public void TwoRefusalsFallBackToKeysWithoutMarkingTheDirectPathFailed()
        {
            var s = new TaskViewOpenSequence(false);
            s.Report(TaskViewAttempt.NotSeen);
            s.Report(TaskViewAttempt.NotSeen);
            Assert.Equal(TaskViewStep.Keys, s.Step);
            s.ReportKeys(true);
            Assert.Equal(TaskViewStep.Finished, s.Step);
            Assert.Equal(TaskViewStep.Keys, s.OpenedBy);
            Assert.True(s.Refused);
            Assert.Null(s.PermanentProblem);
        }

        [Fact]
        public void LaunchErrorIsPermanentAndGoesStraightToKeys()
        {
            var s = new TaskViewOpenSequence(false);
            s.Report(TaskViewAttempt.Failed, "the Task View command failed (code 2)");
            Assert.Equal(TaskViewStep.Keys, s.Step);
            Assert.Equal("the Task View command failed (code 2)", s.PermanentProblem);
            Assert.False(s.Refused);
        }

        [Fact]
        public void LaunchErrorOnTheRetryIsPermanent()
        {
            var s = new TaskViewOpenSequence(false);
            s.Report(TaskViewAttempt.NotSeen);
            s.Report(TaskViewAttempt.Failed, null);
            Assert.Equal(TaskViewStep.Keys, s.Step);
            Assert.NotNull(s.PermanentProblem);
        }

        [Fact]
        public void BlockedKeysFinishWithoutOpening()
        {
            var s = new TaskViewOpenSequence(false);
            s.Report(TaskViewAttempt.Failed, "x");
            s.ReportKeys(false);
            Assert.Equal(TaskViewStep.Finished, s.Step);
            Assert.Equal(TaskViewStep.Finished, s.OpenedBy);
        }

        [Fact]
        public void AlreadyOpenIsNotVerifiedOrRetried()
        {
            var s = new TaskViewOpenSequence(true);
            Assert.False(s.ShouldVerify);
            s.Report(TaskViewAttempt.Opened);
            Assert.Equal(TaskViewStep.Finished, s.Step);
            Assert.Equal(TaskViewStep.Direct, s.OpenedBy);
        }

        [Fact]
        public void ReportsOutOfTurnAreIgnored()
        {
            var s = new TaskViewOpenSequence(false);
            s.ReportKeys(true); // not at the keys step yet
            Assert.Equal(TaskViewStep.Direct, s.Step);
            s.Report(TaskViewAttempt.Opened);
            s.Report(TaskViewAttempt.Failed, "late");
            Assert.Equal(TaskViewStep.Finished, s.Step);
            Assert.Null(s.PermanentProblem);
        }
    }
}
