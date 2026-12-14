using System;
using WinGestures.Core;
using Xunit;

namespace WinGestures.Tests
{
    public class ReleaseInfoTests
    {
        private const string Hash = "08B8D84B9B23B993EF6839877B533BF58FBD3B67D43580E0E4177C28CF4DCEB3";

        // Trimmed copy of a real GitHub "latest release" response, with extra fields the parser must ignore.
        private const string Json = @"{
          ""url"": ""https://api.github.com/repos/MrPieGaming/WinGestures/releases/1"",
          ""html_url"": ""https://github.com/MrPieGaming/WinGestures/releases/tag/v1.2.0"",
          ""id"": 1,
          ""author"": { ""login"": ""github-actions[bot]"", ""id"": 41898282 },
          ""tag_name"": ""v1.2.0"",
          ""name"": ""WinGestures v1.2.0"",
          ""draft"": false,
          ""prerelease"": false,
          ""assets"": [
            { ""name"": ""WinGestures.exe"", ""size"": 157696, ""content_type"": ""application/x-msdownload"",
              ""browser_download_url"": ""https://github.com/MrPieGaming/WinGestures/releases/download/v1.2.0/WinGestures.exe"" },
            { ""name"": ""WinGestures.exe.sha256"", ""size"": 81,
              ""browser_download_url"": ""https://github.com/MrPieGaming/WinGestures/releases/download/v1.2.0/WinGestures.exe.sha256"" }
          ],
          ""body"": ""Download **WinGestures.exe**.\r\n\r\nSHA-256: `08b8d84b9b23b993ef6839877b533bf58fbd3b67d43580e0e4177c28cf4dceb3`""
        }";

        [Fact]
        public void ParsesLatestRelease()
        {
            var r = ReleaseInfo.Parse(Json);
            Assert.Equal("v1.2.0", r.Tag);
            Assert.Equal(new Version(1, 2, 0), r.Version);
            Assert.Equal("https://github.com/MrPieGaming/WinGestures/releases/tag/v1.2.0", r.PageUrl);
            Assert.EndsWith("/v1.2.0/WinGestures.exe", r.ExeUrl);
            Assert.Equal(157696, r.ExeSize);
            Assert.EndsWith("/v1.2.0/WinGestures.exe.sha256", r.ChecksumUrl);
            Assert.Equal(Hash, r.NotesSha256);
            Assert.True(r.IsInstallable);
        }

        [Fact]
        public void ReleaseWithoutExeIsNotInstallable()
        {
            var r = ReleaseInfo.Parse(@"{ ""tag_name"": ""v2.0.0"", ""assets"": [] }");
            Assert.False(r.IsInstallable);
        }

        [Fact]
        public void PrereleaseIsNotInstallable()
        {
            var r = ReleaseInfo.Parse(Json.Replace(@"""prerelease"": false", @"""prerelease"": true"));
            Assert.False(r.IsInstallable);
        }

        [Fact]
        public void NonVersionTagIsNotInstallable()
        {
            var r = ReleaseInfo.Parse(Json.Replace(@"""tag_name"": ""v1.2.0""", @"""tag_name"": ""nightly"""));
            Assert.Null(r.Version);
            Assert.False(r.IsInstallable);
        }

        [Fact]
        public void BadJsonThrows()
        {
            Assert.ThrowsAny<Exception>(() => ReleaseInfo.Parse("not json"));
            Assert.ThrowsAny<Exception>(() => ReleaseInfo.Parse(""));
            Assert.ThrowsAny<Exception>(() => ReleaseInfo.Parse("{}"));
        }

        [Theory]
        [InlineData("v1.0.2", 1, 0, 2)]
        [InlineData("1.0.2", 1, 0, 2)]
        [InlineData("V2.1", 2, 1, 0)]
        [InlineData(" v1.2.3.4 ", 1, 2, 3)]
        [InlineData("v1.1.0-beta.1", 1, 1, 0)]
        [InlineData("1.1.0+abc123", 1, 1, 0)]
        public void ParsesVersions(string tag, int major, int minor, int build)
        {
            Version v;
            Assert.True(ReleaseInfo.TryParseVersion(tag, out v));
            Assert.Equal(new Version(major, minor, build), v);
        }

        [Theory]
        [InlineData("")]
        [InlineData("latest")]
        [InlineData("v")]
        [InlineData(null)]
        [InlineData("1.1.0-")]
        public void RejectsNonVersions(string tag)
        {
            Version v;
            Assert.False(ReleaseInfo.TryParseVersion(tag, out v));
        }

        [Theory]
        [InlineData("1.0.3", "1.0.2", true)]
        [InlineData("1.1.0", "1.0.9", true)]
        [InlineData("2.0.0", "1.9.9", true)]
        [InlineData("1.0.2", "1.0.2", false)]
        [InlineData("1.0.1", "1.0.2", false)]
        [InlineData("1.0.2", "1.0.2.5", false)] // the revision part is ignored
        public void ComparesVersions(string latest, string current, bool newer)
        {
            Assert.Equal(newer, ReleaseInfo.IsNewer(Version.Parse(latest), Version.Parse(current)));
        }

        [Theory]
        [InlineData("v1.1.0-beta.1", "beta.1")]
        [InlineData("1.1.0-beta.1+abc123", "beta.1")]
        [InlineData("1.1.0", null)]
        [InlineData("1.1.0+abc123", null)]
        public void ReadsPrereleaseLabel(string text, string label)
        {
            Version v;
            string pre;
            Assert.True(ReleaseInfo.TryParseVersion(text, out v, out pre));
            Assert.Equal(label, pre);
        }

        [Theory]
        [InlineData("1.1.0", "1.1.0", true, true)]    // a beta updates to its own release
        [InlineData("1.1.0", "1.1.0", false, false)]  // the release does not update to itself
        [InlineData("1.0.5", "1.1.0", true, false)]   // nor does a beta go back to an older release
        [InlineData("1.2.0", "1.1.0", true, true)]
        public void PrereleaseComesBeforeItsRelease(string latest, string current, bool currentIsPrerelease, bool newer)
        {
            Assert.Equal(newer, ReleaseInfo.IsNewer(Version.Parse(latest), Version.Parse(current), currentIsPrerelease));
        }

        [Fact]
        public void PrereleaseTagIsNotInstallableEvenIfNotMarked()
        {
            var r = ReleaseInfo.Parse(Json.Replace(@"""tag_name"": ""v1.2.0""", @"""tag_name"": ""v1.1.0-beta.1"""));
            Assert.Equal(new Version(1, 1, 0), r.Version);
            Assert.False(r.IsInstallable);
        }

        [Fact]
        public void FindsChecksumInSha256File()
        {
            Assert.Equal(Hash, ReleaseInfo.FindSha256(Hash.ToLowerInvariant() + "  WinGestures.exe"));
        }

        [Fact]
        public void IgnoresLongerHexRuns()
        {
            Assert.Null(ReleaseInfo.FindSha256(Hash + "AB"));
            Assert.Null(ReleaseInfo.FindSha256("no checksum here"));
            Assert.Null(ReleaseInfo.FindSha256(null));
        }
    }
}
