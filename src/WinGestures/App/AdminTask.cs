using System;
using System.IO;
using System.Runtime.InteropServices;
using WinGestures.Core;
using WinGestures.Native;

namespace WinGestures.App
{
    /// <summary>
    /// "Work in administrator apps" is on exactly when this user's scheduled task exists.
    /// Creating, changing and deleting it needs administrator rights; reading and starting doesn't.
    /// </summary>
    internal static class AdminTask
    {
        private const int CreateOrUpdate = 6, InteractiveToken = 3;

        public static bool Exists { get { return ReadXml() != null; } }

        public static bool StartsAtSignIn
        {
            get
            {
                string xml = ReadXml();
                return xml != null && AdminTaskDefinition.StartsAtSignIn(xml);
            }
        }

        public static void Register(bool startAtSignIn)
        {
            string sid = UserRights.UserSid;
            dynamic folder = RootFolder();
            // Start clean, so nothing (such as permissions) survives from a task somebody else made.
            Delete(folder, AdminTaskDefinition.NameFor(sid));
            folder.RegisterTask(AdminTaskDefinition.NameFor(sid), AdminTaskDefinition.Build(sid, AppPaths.InstalledExe, startAtSignIn),
                CreateOrUpdate, null, null, InteractiveToken, AdminTaskDefinition.SecurityFor(sid));
        }

        public static void Delete()
        {
            Delete(RootFolder(), AdminTaskDefinition.NameFor(UserRights.UserSid));
        }

        /// <summary>For uninstalling: removes the task of every user of this PC.</summary>
        public static void DeleteForAllUsers()
        {
            dynamic folder = RootFolder();
            dynamic tasks = folder.GetTasks(1); // 1: include hidden tasks
            for (int i = tasks.Count; i >= 1; i--)
            {
                string name = tasks[i].Name;
                if (name.StartsWith(AdminTaskDefinition.NamePrefix + "S-1-", StringComparison.Ordinal)) Delete(folder, name);
            }
        }

        /// <summary>Starts the installed copy with administrator rights, without a prompt.</summary>
        public static void Start()
        {
            RootFolder().GetTask(AdminTaskDefinition.NameFor(UserRights.UserSid)).Run(null);
        }

        private static string ReadXml()
        {
            try
            {
                return RootFolder().GetTask(AdminTaskDefinition.NameFor(UserRights.UserSid)).Xml;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (Exception ex)
            {
                Logger.Error("could not read the scheduled task", ex);
                return null;
            }
        }

        private static void Delete(dynamic folder, string name)
        {
            try
            {
                folder.DeleteTask(name, 0);
            }
            catch (FileNotFoundException)
            {
            }
        }

        private static dynamic RootFolder()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            service.Connect();
            return service.GetFolder("\\");
        }
    }
}
