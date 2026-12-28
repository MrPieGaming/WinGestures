using System;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using WinGestures.Core;
using WinGestures.Native;

namespace WinGestures.App
{
    /// <summary>
    /// One WinGestures per signed-in session, and the two things another start may ask of it:
    /// open Settings (the app was opened again) or exit (setup is replacing it). Both work across
    /// the administrator boundary, and neither gives the caller any rights.
    /// </summary>
    internal sealed class SingleInstance : IDisposable
    {
        // The mutex name is shared with all earlier versions.
        private const string MutexName = @"Local\WinGestures-7C1E4F0B-5B8A-4E7C-9C55-2C0B8E9A1F31";
        private const string ShowName = @"Local\WinGestures-Show-7C1E4F0B-5B8A-4E7C-9C55-2C0B8E9A1F31";
        private const string ExitName = @"Local\WinGestures-Exit-7C1E4F0B-5B8A-4E7C-9C55-2C0B8E9A1F31";

        private readonly Mutex _mutex;
        public EventWaitHandle ShowRequested { get; private set; }
        public EventWaitHandle ExitRequested { get; private set; }

        private SingleInstance(Mutex mutex)
        {
            _mutex = mutex;
            ShowRequested = CreateEvent(ShowName);
            ExitRequested = CreateEvent(ExitName);
        }

        /// <summary>Null when another copy is running.</summary>
        public static SingleInstance TryAcquire(int waitMs)
        {
            // The user is named explicitly: by default only administrators could open what an
            // elevated copy creates, and starting WinGestures again would fail.
            var security = new MutexSecurity();
            foreach (var who in Allowed()) security.AddAccessRule(new MutexAccessRule(who, MutexRights.FullControl, AccessControlType.Allow));
            Mutex mutex;
            try
            {
                bool created;
                mutex = new Mutex(false, MutexName, out created, security);
            }
            catch (UnauthorizedAccessException)
            {
                return null; // an older version, running as administrator
            }
            try
            {
                if (mutex.WaitOne(waitMs)) return new SingleInstance(mutex);
            }
            catch (AbandonedMutexException)
            {
                return new SingleInstance(mutex); // the previous owner ended without releasing it: ours now
            }
            mutex.Dispose();
            return null;
        }

        /// <summary>True when another copy runs, whatever its rights.</summary>
        public static bool IsRunning
        {
            get
            {
                try
                {
                    Mutex mutex;
                    if (!Mutex.TryOpenExisting(MutexName, MutexRights.Synchronize, out mutex)) return false;
                    mutex.Dispose();
                    return true;
                }
                catch (UnauthorizedAccessException)
                {
                    return true;
                }
            }
        }

        /// <summary>Asks the running copy to open Settings; false if it is a version that can't.</summary>
        public static bool AskToShow()
        {
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY); // so its window may come to the front
            return Signal(ShowName);
        }

        /// <summary>
        /// Ends the copies running in this session, except this process and <paramref name="keepPid"/>:
        /// asks first; versions before 1.2 don't know the request and are ended.
        /// </summary>
        public static void StopOthers(int keepPid)
        {
            int self, session;
            using (var me = Process.GetCurrentProcess()) { self = me.Id; session = me.SessionId; }
            bool asked = Signal(ExitName);
            var clock = Stopwatch.StartNew();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.Id == self || p.Id == keepPid || p.SessionId != session || !LaunchPolicy.IsWinGesturesProcess(p.ProcessName)) continue;
                        if (asked && p.WaitForExit((int)Math.Max(1, 5000 - clock.ElapsedMilliseconds))) continue;
                        Logger.Info("ending the running copy (process " + p.Id + ")");
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                    catch (InvalidOperationException)
                    {
                        // It ended in the meantime.
                    }
                }
            }
        }

        public void Dispose()
        {
            ShowRequested.Dispose();
            ExitRequested.Dispose();
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }

        private static bool Signal(string name)
        {
            try
            {
                EventWaitHandle handle;
                if (!EventWaitHandle.TryOpenExisting(name, EventWaitHandleRights.Modify, out handle)) return false;
                using (handle) handle.Set();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static EventWaitHandle CreateEvent(string name)
        {
            var security = new EventWaitHandleSecurity();
            foreach (var who in Allowed()) security.AddAccessRule(new EventWaitHandleAccessRule(who, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            bool created;
            return new EventWaitHandle(false, EventResetMode.AutoReset, name, out created, security);
        }

        private static IdentityReference[] Allowed()
        {
            return new IdentityReference[]
            {
                new SecurityIdentifier(UserRights.UserSid),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            };
        }
    }
}
