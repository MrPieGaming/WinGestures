using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;
using WinGestures.Core;
using WinGestures.Native;

namespace WinGestures.App
{
    /// <summary>
    /// Checks GitHub for a newer release, downloads and verifies it, and swaps the running exe.
    /// Talks only to api.github.com and GitHub's release download servers, anonymously.
    /// </summary>
    internal static class Updater
    {
        public const string Repository = "MrPieGaming/WinGestures";
        public const string ReleasesPage = "https://github.com/" + Repository + "/releases/latest";
        private const string LatestReleaseApi = "https://api.github.com/repos/" + Repository + "/releases/latest";

        private static readonly HttpClient Http = CreateClient();

        public static Version CurrentVersion
        {
            get { return ReleaseInfo.Normalize(typeof(Updater).Assembly.GetName().Version); }
        }

        /// <summary>Pre-release label of this build ("beta.1"), or null for a normal release.</summary>
        public static string CurrentPrerelease
        {
            get
            {
                var attr = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                    typeof(Updater).Assembly, typeof(AssemblyInformationalVersionAttribute));
                Version v;
                string prerelease;
                return attr != null && ReleaseInfo.TryParseVersion(attr.InformationalVersion, out v, out prerelease) ? prerelease : null;
            }
        }

        /// <summary>The version as shown to the user, e.g. "1.1.0" or "1.1.0-beta.1".</summary>
        public static string CurrentVersionText
        {
            get
            {
                string pre = CurrentPrerelease;
                return CurrentVersion + (pre != null ? "-" + pre : "");
            }
        }

        /// <summary>True when <paramref name="release"/> is newer than this build (a beta updates to its release).</summary>
        public static bool IsNewerThanCurrent(ReleaseInfo release)
        {
            return release != null && ReleaseInfo.IsNewer(release.Version, CurrentVersion, CurrentPrerelease != null);
        }

        /// <summary>
        /// Where a download is checked before it is used. The installed copy uses its own protected
        /// folder: elsewhere another program could swap the file between the check and the install.
        /// </summary>
        public static string UpdateFolder
        {
            get { return Path.Combine(AppPaths.IsInstalledCopy ? AppPaths.InstallFolder : AppPaths.DataFolder, "update"); }
        }

        /// <summary>The installed copy without administrator rights can't replace itself; Windows has to ask first.</summary>
        public static bool NeedsPermission { get { return AppPaths.IsInstalledCopy && !UserRights.IsElevated; } }

        /// <summary>Path of the previous exe kept during an update; deleted on the next start.</summary>
        public static string OldExePath { get { return OldExePathFor(Application.ExecutablePath); } }

        public static string OldExePathFor(string exe) { return exe + ".old"; }

        private static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WinGestures-Updater");
            return client;
        }

        /// <summary>Gets the latest published release.</summary>
        public static async Task<ReleaseInfo> GetLatestAsync()
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi))
            {
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using (var response = await Http.SendAsync(request).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.NotFound) throw new InvalidOperationException("No published release was found.");
                    response.EnsureSuccessStatusCode();
                    return ReleaseInfo.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
        }

        /// <summary>
        /// Downloads the release exe into the update folder and verifies its size, SHA-256 and
        /// version. Returns the verified file's path.
        /// </summary>
        public static async Task<string> DownloadAsync(ReleaseInfo release)
        {
            if (!release.IsInstallable) throw new InvalidOperationException("The release has no installable WinGestures.exe.");

            string expectedHash = null;
            if (!string.IsNullOrEmpty(release.ChecksumUrl))
                expectedHash = ReleaseInfo.FindSha256(await Http.GetStringAsync(release.ChecksumUrl).ConfigureAwait(false));
            if (expectedHash == null) expectedHash = release.NotesSha256;
            if (expectedHash == null) throw new InvalidOperationException("The release does not publish a SHA-256 checksum, so it cannot be verified.");

            Directory.CreateDirectory(UpdateFolder);
            string target = Path.Combine(UpdateFolder, "WinGestures-" + release.Version + ".exe");
            string temp = target + ".download";
            if (File.Exists(temp)) File.Delete(temp);

            using (var response = await Http.GetAsync(release.ExeUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await source.CopyToAsync(file).ConfigureAwait(false);
                }
            }

            try
            {
                var info = new FileInfo(temp);
                if (info.Length != release.ExeSize)
                    throw new InvalidDataException("Downloaded size " + info.Length + " does not match the release (" + release.ExeSize + ").");

                string actualHash;
                using (var sha = SHA256.Create())
                using (var stream = File.OpenRead(temp))
                    actualHash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The download's SHA-256 does not match the published checksum.");

                var name = AssemblyName.GetAssemblyName(temp);
                if (name.Name != "WinGestures" || !ReleaseInfo.Normalize(name.Version).Equals(release.Version))
                    throw new InvalidDataException("The download is not WinGestures " + release.Version + ".");

                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
                return target;
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
        }

        /// <summary>
        /// Puts an exe in place of <paramref name="target"/>. A running target is renamed to .old
        /// (Windows allows that) and removed later. Only the contents are copied, so the mark for
        /// files from the internet, which makes Windows warn again, stays behind.
        /// </summary>
        public static void ReplaceExe(string source, string target)
        {
            string old = OldExePathFor(target);
            if (File.Exists(old)) File.Delete(old);
            bool replacing = File.Exists(target);
            if (replacing) File.Move(target, old);
            try
            {
                File.WriteAllBytes(target, File.ReadAllBytes(source));
            }
            catch
            {
                // Put the old version back so nothing is lost.
                TryDelete(target);
                if (replacing) File.Move(old, target);
                throw;
            }
        }

        /// <summary>
        /// Puts the downloaded exe in place of the running one and starts it. On success the
        /// caller must exit right away.
        /// </summary>
        public static void InstallAndRestart(string newExe, Version newVersion, string fromVersion)
        {
            string current = Application.ExecutablePath;
            ReplaceExe(newExe, current);
            try
            {
                if (AppPaths.IsInstalledCopy) Installer.RecordVersion(newVersion.ToString());
                var start = new ProcessStartInfo(current)
                {
                    Arguments = "--updated-from " + fromVersion + " --wait-pid " + Process.GetCurrentProcess().Id,
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(current),
                };
                Process.Start(start);
            }
            catch
            {
                TryDelete(current);
                File.Move(OldExePath, current);
                throw;
            }
            TryDelete(newExe);
        }

        /// <summary>Removes leftovers of a previous update. Called at start-up.</summary>
        public static void CleanUp()
        {
            if (NeedsPermission) return;
            for (int i = 0; i < 10 && File.Exists(OldExePath); i++)
            {
                if (TryDelete(OldExePath)) break;
                System.Threading.Thread.Sleep(300);
            }
            try
            {
                if (Directory.Exists(UpdateFolder)) Directory.Delete(UpdateFolder, true);
            }
            catch (Exception ex)
            {
                Logger.Error("could not remove the update folder", ex);
            }
        }

        internal static bool TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
