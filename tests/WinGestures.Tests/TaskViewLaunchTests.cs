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
        public void RecognisesTaskViewWindowClass()
        {
            Assert.True(TaskViewLaunch.IsTaskViewWindowClass("MultitaskingViewFrame"));
            Assert.False(TaskViewLaunch.IsTaskViewWindowClass("Shell_TrayWnd"));
            Assert.False(TaskViewLaunch.IsTaskViewWindowClass(null));
            Assert.False(TaskViewLaunch.IsTaskViewWindowClass(""));
        }
    }
}
