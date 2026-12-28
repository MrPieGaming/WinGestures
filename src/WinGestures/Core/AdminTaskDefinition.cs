using System;
using System.Linq;
using System.Xml.Linq;

namespace WinGestures.Core
{
    /// <summary>
    /// The scheduled task behind "Work in administrator apps": it starts the installed exe with
    /// administrator rights, at sign-in and on demand, without a prompt each time.
    /// </summary>
    public static class AdminTaskDefinition
    {
        public const string NamePrefix = "WinGestures ";
        public const string Argument = "--from-task";
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        public static string NameFor(string userSid)
        {
            return NamePrefix + userSid;
        }

        /// <summary>
        /// Who may touch the task: only administrators can change it. The user may read and start
        /// it. If a normal program could edit it, it could run anything with administrator rights.
        /// </summary>
        public static string SecurityFor(string userSid)
        {
            return "D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;" + userSid + ")";
        }

        public static string Build(string userSid, string exePath, bool startAtSignIn)
        {
            if (string.IsNullOrEmpty(userSid)) throw new ArgumentException("A user is required.", "userSid");
            var doc = new XElement(Ns + "Task", new XAttribute("version", "1.2"),
                new XElement(Ns + "RegistrationInfo",
                    new XElement(Ns + "Author", "WinGestures"),
                    new XElement(Ns + "Description", "Starts WinGestures with administrator rights so gestures also work in apps that run as administrator.")),
                new XElement(Ns + "Triggers",
                    new XElement(Ns + "LogonTrigger",
                        new XElement(Ns + "Enabled", startAtSignIn ? "true" : "false"),
                        new XElement(Ns + "UserId", userSid))),
                new XElement(Ns + "Principals",
                    new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                        new XElement(Ns + "UserId", userSid),
                        new XElement(Ns + "LogonType", "InteractiveToken"),
                        new XElement(Ns + "RunLevel", "HighestAvailable"))),
                new XElement(Ns + "Settings",
                    // Task Scheduler's defaults would block it on battery, stop it after three
                    // days, and run it below normal priority, which is bad for a mouse hook.
                    new XElement(Ns + "MultipleInstancesPolicy", "Parallel"),
                    new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(Ns + "AllowStartOnDemand", "true"),
                    new XElement(Ns + "Enabled", "true"),
                    new XElement(Ns + "ExecutionTimeLimit", "PT0S"),
                    new XElement(Ns + "Priority", "4")),
                new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                    new XElement(Ns + "Exec",
                        new XElement(Ns + "Command", exePath),
                        new XElement(Ns + "Arguments", Argument))));
            return doc.ToString();
        }

        /// <summary>Whether a registered task's XML starts WinGestures at sign-in.</summary>
        public static bool StartsAtSignIn(string xml)
        {
            var trigger = XDocument.Parse(xml).Descendants(Ns + "LogonTrigger").FirstOrDefault();
            if (trigger == null) return false;
            var enabled = trigger.Element(Ns + "Enabled"); // Windows leaves it out when it is true
            return enabled == null || string.Equals(enabled.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }
    }
}
