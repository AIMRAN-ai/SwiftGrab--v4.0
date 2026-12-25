using SwiftGrab.Models;
using Xunit;

namespace SwiftGrab.Tests
{
    public class AppSettingsTests
    {
        [Fact]
        public void Normalize_ClampsOutOfRangeReliabilityValues()
        {
            var settings = new AppSettings
            {
                MaxSimultaneousDownloads = -5,
                SegmentsPerDownload = 99,
                ConnectionTimeout = 1,
                RetryAttempts = 99,
                RetryDelaySeconds = -1,
                TorrentListenPort = 70000,
                MaxTorrentConnections = 1,
                ProxyPort = 70000,
                MinFileSizeToCaptureMB = -10
            };

            settings.Normalize();

            Assert.Equal(1, settings.MaxSimultaneousDownloads);
            Assert.Equal(32, settings.SegmentsPerDownload);
            Assert.Equal(5, settings.ConnectionTimeout);
            Assert.Equal(10, settings.RetryAttempts);
            Assert.Equal(1, settings.RetryDelaySeconds);
            Assert.Equal(65535, settings.TorrentListenPort);
            Assert.Equal(10, settings.MaxTorrentConnections);
            Assert.Equal(65535, settings.ProxyPort);
            Assert.Equal(0, settings.MinFileSizeToCaptureMB);
        }

        [Fact]
        public void Normalize_FillsDefaultDownloadFolder_WhenMissing()
        {
            var settings = new AppSettings
            {
                DefaultDownloadFolder = ""
            };

            settings.Normalize();

            Assert.False(string.IsNullOrWhiteSpace(settings.DefaultDownloadFolder));
        }

        [Fact]
        public void Defaults_UseAcrylicThemeStyle_AndAnimationPreservation()
        {
            var settings = new AppSettings();

            Assert.Equal(ThemeRenderStyle.Acrylic, settings.ThemeStyle);
            Assert.Equal(MahAppsColorTheme.Blue, settings.MahAppsTheme);
            Assert.True(settings.PreserveAnimationsInAcrylic);
        }
    }
}
