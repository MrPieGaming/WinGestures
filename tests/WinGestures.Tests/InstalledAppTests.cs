using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml.Linq;
using WinGestures.App;
using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class InstalledAppTests
    {
        private const string Sid = "S-1-5-21-1-2-3-1001";

        [Fact]
        public void InstalledCopyHandsOffOnlyWhenItLacksRightsTheTaskCanGive()
        {
            var f = new LaunchFacts { InstalledCopy = true, AdminTaskExists = true, OpenedByPerson = true };
            Assert.Equal(LaunchAction.HandOffToAdminTask, LaunchPolicy.Decide(f));

            f.Elevated = true;
            Assert.Equal(LaunchAction.Run, LaunchPolicy.Decide(f));

            f.Elevated = false;
            f.StartedByAdminTask = true; // the task gave no rights: run anyway instead of looping
            Assert.Equal(LaunchAction.Run, LaunchPolicy.Decide(f));

            f.StartedByAdminTask = false;
            f.AdminTaskExists = false;
            Assert.Equal(LaunchAction.Run, LaunchPolicy.Decide(f));
        }

        [Fact]
        public void OnlyADownloadedCopyOpenedByAPersonOffersToInstall()
        {
            var f = new LaunchFacts { OpenedByPerson = true };
            Assert.Equal(LaunchAction.OfferInstall, LaunchPolicy.Decide(f));

            f.RunWithoutInstalling = true;
            Assert.Equal(LaunchAction.Run, LaunchPolicy.Decide(f));

            Assert.Equal(LaunchAction.Run, LaunchPolicy.Decide(new LaunchFacts())); // at sign-in or after an update
            Assert.Equal(LaunchAction.Run, LaunchPolicy.Decide(new LaunchFacts { AdminTaskExists = true })); // never the task's exe
        }

        [Theory]
        [InlineData("WinGestures", true)]
        [InlineData("wingestures", true)]
        [InlineData("WinGestures (1)", true)]
        [InlineData("WinGestures-1.1.3", true)]
        [InlineData("WinGestures.E2E", false)]
        [InlineData("WinGestures.Tests", false)]
        [InlineData("WinGesturesHelper", false)]
        [InlineData("explorer", false)]
        [InlineData(null, false)]
        public void RecognisesItsOwnProcesses(string name, bool expected)
        {
            Assert.Equal(expected, LaunchPolicy.IsWinGesturesProcess(name));
        }

        [Fact]
        public void TaskRunsTheExeWithHighestRightsAndWithoutSchedulerLimits()
        {
            const string exe = @"C:\Program Files\A & B\WinGestures.exe";
            var xml = XElement.Parse(AdminTaskDefinition.Build(Sid, exe, true));
            string Value(string name) => xml.Descendants().Single(e => e.Name.LocalName == name).Value;
            Assert.Equal(exe, Value("Command"));
            Assert.Equal("--from-task", Value("Arguments"));
            Assert.Equal("HighestAvailable", Value("RunLevel"));
            Assert.Equal("InteractiveToken", Value("LogonType"));
            Assert.Equal("false", Value("DisallowStartIfOnBatteries"));
            Assert.Equal("false", Value("StopIfGoingOnBatteries"));
            Assert.Equal("PT0S", Value("ExecutionTimeLimit"));
            Assert.Equal("4", Value("Priority"));
            Assert.All(xml.Descendants().Where(e => e.Name.LocalName == "UserId"), e => Assert.Equal(Sid, e.Value));
        }

        [Fact]
        public void StartAtSignInSurvivesTheRoundTrip()
        {
            Assert.True(AdminTaskDefinition.StartsAtSignIn(AdminTaskDefinition.Build(Sid, "x.exe", true)));
            Assert.False(AdminTaskDefinition.StartsAtSignIn(AdminTaskDefinition.Build(Sid, "x.exe", false)));
            // Windows drops <Enabled> when it is true.
            Assert.True(AdminTaskDefinition.StartsAtSignIn("<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Triggers><LogonTrigger/></Triggers></Task>"));
            Assert.False(AdminTaskDefinition.StartsAtSignIn("<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Triggers/></Task>"));
        }

        [Fact]
        public void UserCanStartButNotChangeTheTask()
        {
            var security = new RawSecurityDescriptor(AdminTaskDefinition.SecurityFor(Sid));
            Assert.True(security.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected));
            var user = security.DiscretionaryAcl.Cast<CommonAce>().Single(a => a.SecurityIdentifier == new SecurityIdentifier(Sid));
            const int genericRead = unchecked((int)0x80000000), genericExecute = 0x20000000;
            Assert.Equal(genericRead | genericExecute, user.AccessMask);
            Assert.Equal(3, security.DiscretionaryAcl.Count);
        }

        [Fact]
        public void ReplacingTheExeKeepsTheOldOneAndDropsTheInternetMark()
        {
            string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string source = Path.Combine(dir, "download.exe"), target = Path.Combine(dir, "app.exe");
                File.WriteAllText(source, "new");
                File.WriteAllText(target, "old");
                Assert.Equal(0, Cmd("echo [ZoneTransfer]>\"" + source + ":Zone.Identifier\""));
                Assert.Equal(0, Cmd("more <\"" + source + ":Zone.Identifier\""));

                Updater.ReplaceExe(source, target);

                Assert.Equal("new", File.ReadAllText(target));
                Assert.Equal("old", File.ReadAllText(target + ".old"));
                Assert.NotEqual(0, Cmd("more <\"" + target + ":Zone.Identifier\""));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        private static int Cmd(string command)
        {
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c \"" + command + "\"") { UseShellExecute = false, CreateNoWindow = true }))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        [Fact]
        public void RunWithoutInstallingIsRememberedAndOffByDefault()
        {
            Assert.False(GestureSettings.FromText("SettingsVersion=4").RunWithoutInstalling);
            Assert.True(GestureSettings.FromText(new GestureSettings { RunWithoutInstalling = true }.ToText()).RunWithoutInstalling);
        }

        [Fact]
        public void AutomaticUpdatesAreOnByDefaultAndTurningThemOffKeepsTheCheck()
        {
            var s = new GestureSettings();
            Assert.True(s.UpdatesAutomatically);

            s.SetAutomaticUpdates(false);
            s = GestureSettings.FromText(s.ToText());
            Assert.False(s.UpdatesAutomatically);
            Assert.True(s.CheckForUpdates);

            s.CheckForUpdates = false;
            s.SetAutomaticUpdates(true);
            Assert.True(s.UpdatesAutomatically);
        }

        [Fact]
        public void OnlyAStartWithoutOptionsCountsAsOpenedByAPerson()
        {
            Assert.True(StartupOptions.Parse(new string[0]).OpenedByPerson);
            Assert.False(StartupOptions.Parse(new[] { "--startup" }).OpenedByPerson);
            Assert.False(StartupOptions.Parse(new[] { "--updated-from", "1.1.3" }).OpenedByPerson);
            Assert.True(StartupOptions.Parse(new[] { "--from-task" }).FromTask);
        }
    }
}
