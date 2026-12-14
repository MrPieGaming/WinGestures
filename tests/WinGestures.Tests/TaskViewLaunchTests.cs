using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class TaskViewLaunchTests
    {
        [Fact]
        public void ExplorerArgumentsAreTheTaskViewShellFolder()
        {
            Assert.Equal("shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}", TaskViewLaunch.ExplorerArguments);
            Assert.Equal(TaskViewLaunch.ShellFolder, TaskViewLaunch.ExplorerArguments);
        }

        [Fact]
        public void DirectLaunchTargetsExplorerExeNotInProcessShellFolder()
        {
            // Regression: ShellExecute of ShellFolder inside WinGestures (even STA) can return
            // success without opening Task View. Direct mode must start explorer.exe with the
            // folder as an argument instead.
            Assert.Equal("explorer.exe", TaskViewLaunch.ExplorerExeFileName);
            Assert.Equal(TaskViewLaunch.ShellFolder, TaskViewLaunch.ExplorerArguments);
            Assert.NotEqual(TaskViewLaunch.ExplorerExeFileName, TaskViewLaunch.ShellFolder);
        }

        [Fact]
        public void ShellExecuteHandledCodeIsNotProofTaskViewOpened()
        {
            Assert.True(TaskViewLaunch.ShellExecuteCodeMeansHandled(42));
            Assert.True(TaskViewLaunch.ShellExecuteCodeMeansHandled(33));
            Assert.False(TaskViewLaunch.ShellExecuteCodeMeansHandled(32));
            Assert.False(TaskViewLaunch.ShellExecuteCodeMeansHandled(0));
            Assert.False(TaskViewLaunch.ShellExecuteCodeMeansHandled(2));
        }

        [Fact]
        public void RecognisesTaskViewWindowClass()
        {
            Assert.True(TaskViewLaunch.IsTaskViewWindowClass("MultitaskingViewFrame"));
            Assert.False(TaskViewLaunch.IsTaskViewWindowClass("Shell_TrayWnd"));
            Assert.False(TaskViewLaunch.IsTaskViewWindowClass(null));
            Assert.False(TaskViewLaunch.IsTaskViewWindowClass(""));
        }
    }
}
