using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class TaskViewLaunchTests
    {
        [Fact]
        public void OpensWithShortcutKeysNotExplorerHandoff()
        {
            // CreateProcess of explorer.exe was reliable but slow; in-process ShellExecute of
            // ShellFolder can false-succeed. Win+Tab is fast and reliable.
            Assert.True(TaskViewLaunch.UsesShortcutKeys);
            Assert.Equal("shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}", TaskViewLaunch.ExplorerArguments);
            Assert.Equal(TaskViewLaunch.ShellFolder, TaskViewLaunch.ExplorerArguments);
            Assert.Equal("explorer.exe", TaskViewLaunch.ExplorerExeFileName);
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
