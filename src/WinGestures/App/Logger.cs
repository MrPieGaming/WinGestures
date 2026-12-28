using System;
using System.Globalization;
using System.IO;
using System.Text;
using WinGestures.Native;

namespace WinGestures.App
{
    /// <summary>
    /// Small file log in %APPDATA%\WinGestures\logs. Start-up, errors and lifecycle events are
    /// always written; button and gesture events only when debug logging is on. Never called from
    /// the hook callback. Never logs keyboard input. Rotates at 1 MB.
    /// </summary>
    internal static class Logger
    {
        private const long MaxSize = 1024 * 1024;
        private static readonly object Gate = new object();

        public static volatile bool DebugEnabled;

        public static void Info(string message)
        {
            Write("INFO ", message);
        }

        public static void Error(string message, Exception ex = null)
        {
            Write("ERROR", ex == null ? message : message + ": " + ex);
        }

        public static void Debug(string message)
        {
            if (DebugEnabled) Write("DEBUG", message);
        }

        private static void Write(string level, string message)
        {
            try
            {
                lock (Gate) UserRights.RunAsNormalUser(() =>
                {
                    Directory.CreateDirectory(AppPaths.LogFolder);
                    var file = new FileInfo(AppPaths.LogFile);
                    if (file.Exists && file.Length > MaxSize)
                    {
                        string old = AppPaths.LogFile + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(AppPaths.LogFile, old);
                    }
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + level + " " + message + Environment.NewLine;
                    File.AppendAllText(AppPaths.LogFile, line, Encoding.UTF8);
                });
            }
            catch
            {
                // Logging must never break the app.
            }
        }
    }
}
