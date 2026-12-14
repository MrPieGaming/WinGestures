using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace WinGestures.Core
{
    /// <summary>
    /// The parts of a GitHub "latest release" response the updater needs, plus the version and
    /// checksum rules. Pure logic: no network, no Win32.
    /// </summary>
    public sealed class ReleaseInfo
    {
        public const string ExeAssetName = "WinGestures.exe";
        public const string ChecksumAssetName = "WinGestures.exe.sha256";

        public string Tag { get; set; }
        public Version Version { get; set; }
        public string PageUrl { get; set; }
        public string ExeUrl { get; set; }
        public long ExeSize { get; set; }
        public string ChecksumUrl { get; set; }
        /// <summary>SHA-256 found in the release notes, if any (hex, upper case).</summary>
        public string NotesSha256 { get; set; }
        public bool IsDraftOrPrerelease { get; set; }

        /// <summary>True if this release can be installed automatically.</summary>
        public bool IsInstallable
        {
            get { return Version != null && !IsDraftOrPrerelease && !string.IsNullOrEmpty(ExeUrl) && ExeSize > 0; }
        }

        /// <summary>Parses the JSON of GET /repos/{owner}/{repo}/releases/latest.</summary>
        public static ReleaseInfo Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) throw new FormatException("empty release response");
            ReleaseDto dto;
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                var serializer = new DataContractJsonSerializer(typeof(ReleaseDto));
                dto = (ReleaseDto)serializer.ReadObject(ms);
            }
            if (dto == null || string.IsNullOrEmpty(dto.TagName)) throw new FormatException("release has no tag");

            Version version;
            var info = new ReleaseInfo
            {
                Tag = dto.TagName,
                Version = TryParseVersion(dto.TagName, out version) ? version : null,
                PageUrl = dto.HtmlUrl,
                NotesSha256 = FindSha256(dto.Body),
                IsDraftOrPrerelease = dto.Draft || dto.Prerelease,
            };
            foreach (var asset in dto.Assets ?? new List<AssetDto>())
            {
                if (asset == null || asset.Name == null) continue;
                if (string.Equals(asset.Name, ExeAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    info.ExeUrl = asset.DownloadUrl;
                    info.ExeSize = asset.Size;
                }
                else if (string.Equals(asset.Name, ChecksumAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    info.ChecksumUrl = asset.DownloadUrl;
                }
            }
            return info;
        }

        /// <summary>Parses "v1.2.3", "1.2" or "1.2.3.4" into a version with at least three parts.</summary>
        public static bool TryParseVersion(string text, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            text = text.Trim();
            if (text[0] == 'v' || text[0] == 'V') text = text.Substring(1);
            Version v;
            if (!Version.TryParse(text, out v)) return false;
            version = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            return true;
        }

        /// <summary>True when <paramref name="latest"/> is newer than <paramref name="current"/> (major.minor.build only).</summary>
        public static bool IsNewer(Version latest, Version current)
        {
            if (latest == null || current == null) return false;
            return Normalize(latest).CompareTo(Normalize(current)) > 0;
        }

        public static Version Normalize(Version v)
        {
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        /// <summary>
        /// Finds a SHA-256 hash (64 hex digits) in text such as release notes or a .sha256 file
        /// ("HASH  WinGestures.exe"). Returns it upper case, or null.
        /// </summary>
        public static string FindSha256(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var m = Regex.Match(text, @"(?<![0-9A-Fa-f])[0-9A-Fa-f]{64}(?![0-9A-Fa-f])");
            return m.Success ? m.Value.ToUpperInvariant() : null;
        }

        [DataContract]
        private sealed class ReleaseDto
        {
            [DataMember(Name = "tag_name")] public string TagName { get; set; }
            [DataMember(Name = "html_url")] public string HtmlUrl { get; set; }
            [DataMember(Name = "body")] public string Body { get; set; }
            [DataMember(Name = "draft")] public bool Draft { get; set; }
            [DataMember(Name = "prerelease")] public bool Prerelease { get; set; }
            [DataMember(Name = "assets")] public List<AssetDto> Assets { get; set; }
        }

        [DataContract]
        private sealed class AssetDto
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
            [DataMember(Name = "browser_download_url")] public string DownloadUrl { get; set; }
        }
    }
}
