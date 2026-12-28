using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace WinGestures.Native
{
    /// <summary>
    /// Which rights this process has, and doing things with only the user's normal rights while
    /// WinGestures runs as administrator. Settings and logs are in a folder every program of the
    /// user can change, so writing there with administrator rights could be redirected (through a
    /// link) into a protected place. Web pages and folders must not open as administrator either.
    /// </summary>
    internal static class UserRights
    {
        private static readonly Lazy<bool> Elevated = new Lazy<bool>(() =>
        {
            using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        });
        private static readonly Lazy<SafeAccessTokenHandle> NormalToken = new Lazy<SafeAccessTokenHandle>(CreateNormalToken);

        public static bool IsElevated { get { return Elevated.Value; } }

        public static string UserSid
        {
            get { using (var id = WindowsIdentity.GetCurrent()) return id.User.Value; }
        }

        /// <summary>True when this user is an administrator, so WinGestures can run elevated as the same user.</summary>
        public static bool CanElevate
        {
            get
            {
                if (IsElevated) return true;
                IntPtr token;
                if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out token)) return false;
                try
                {
                    int type, size;
                    return GetTokenInformation(token, TokenElevationType, out type, 4, out size) && type == TokenElevationTypeLimited;
                }
                finally
                {
                    CloseHandle(token);
                }
            }
        }

        /// <summary>Runs file work with the user's normal rights.</summary>
        public static void RunAsNormalUser(Action action)
        {
            var token = IsElevated ? NormalToken.Value : null;
            if (token == null) action();
            else WindowsIdentity.RunImpersonated(token, action);
        }

        /// <summary>
        /// Opens a program, folder or web page with the user's normal rights. From an elevated
        /// process that means asking the running Explorer to open it.
        /// </summary>
        public static void OpenAsNormalUser(string file)
        {
            if (!IsElevated)
            {
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
                return;
            }
            try
            {
                const int desktopFolder = 0, desktopWindow = 8, needDispatch = 1;
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
                object location = desktopFolder, root = null;
                int handle = 0;
                dynamic desktop = shell.Windows().FindWindowSW(ref location, ref root, desktopWindow, ref handle, needDispatch);
                desktop.Document.Application.ShellExecute(file, "", "", "open", 1);
            }
            catch (Exception ex)
            {
                App.Logger.Error("could not open through the running Explorer, starting explorer.exe instead", ex);
                Process.Start(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + file + "\"");
            }
        }

        /// <summary>A copy of this process's token without administrator rights, at medium integrity.</summary>
        private static SafeAccessTokenHandle CreateNormalToken()
        {
            IntPtr own = IntPtr.Zero, limited = IntPtr.Zero, sid = IntPtr.Zero, buffer = IntPtr.Zero;
            try
            {
                Must(OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY | TOKEN_DUPLICATE | TOKEN_ADJUST_DEFAULT | TOKEN_IMPERSONATE, out own));
                Must(CreateRestrictedToken(own, LUA_TOKEN, 0, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, out limited));

                Must(ConvertStringSidToSid("S-1-16-8192", out sid)); // medium integrity
                var label = new SidAndAttributes { Sid = sid, Attributes = SE_GROUP_INTEGRITY };
                int size = Marshal.SizeOf(typeof(SidAndAttributes));
                buffer = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(label, buffer, false);
                Must(SetTokenInformation(limited, TokenIntegrityLevel, buffer, size));
                LocalFree(sid);
                sid = IntPtr.Zero;

                // New files belong to the user, not to the Administrators group.
                Must(ConvertStringSidToSid(UserSid, out sid));
                Marshal.WriteIntPtr(buffer, sid);
                Must(SetTokenInformation(limited, TokenOwner, buffer, IntPtr.Size));

                SafeAccessTokenHandle result;
                Must(DuplicateTokenEx(limited, TOKEN_QUERY | TOKEN_DUPLICATE | TOKEN_IMPERSONATE, IntPtr.Zero, SecurityImpersonation, TokenImpersonation, out result));
                return result;
            }
            catch (Win32Exception ex)
            {
                Debug.WriteLine("no normal-user token: " + ex.Message);
                return null;
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                if (sid != IntPtr.Zero) LocalFree(sid);
                if (limited != IntPtr.Zero) CloseHandle(limited);
                if (own != IntPtr.Zero) CloseHandle(own);
            }
        }

        private static void Must(bool ok)
        {
            if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        private const uint TOKEN_DUPLICATE = 0x2, TOKEN_IMPERSONATE = 0x4, TOKEN_QUERY = 0x8, TOKEN_ADJUST_DEFAULT = 0x80;
        private const uint LUA_TOKEN = 0x4, SE_GROUP_INTEGRITY = 0x20;
        private const int TokenOwner = 4, TokenElevationType = 18, TokenIntegrityLevel = 25, TokenElevationTypeLimited = 3;
        private const int SecurityImpersonation = 2, TokenImpersonation = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct SidAndAttributes
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int value, int length, out int needed);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetTokenInformation(IntPtr token, int infoClass, IntPtr value, int length);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateRestrictedToken(IntPtr token, uint flags, uint disableCount, IntPtr disable,
            uint deleteCount, IntPtr delete, uint restrictCount, IntPtr restrict, out IntPtr result);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out SafeAccessTokenHandle result);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ConvertStringSidToSid(string text, out IntPtr sid);
    }
}
