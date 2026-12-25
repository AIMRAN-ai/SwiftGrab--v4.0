using SwiftGrab.Services;
using Xunit;

namespace SwiftGrab.Tests
{
    public class MagnetLinkParserTests
    {
        [Fact]
        public void IsMagnetLink_ValidLink_ReturnsTrue()
        {
            var link = "magnet:?xt=urn:btih:88594AAACBDE62954611593F465C9BDC0029FC97&dn=SwiftGrab";
            Assert.True(MagnetLinkParser.IsMagnetLink(link));
        }

        [Fact]
        public void IsMagnetLink_InvalidLink_ReturnsFalse()
        {
            var link = "http://example.com/file.torrent";
            Assert.False(MagnetLinkParser.IsMagnetLink(link));
        }

        [Fact]
        public void Parse_ValidMagnetLink_ExtractsInfoHash()
        {
            var hash = "88594AAACBDE62954611593F465C9BDC0029FC97";
            var link = $"magnet:?xt=urn:btih:{hash}&dn=SwiftGrab";
            
            var info = MagnetLinkParser.Parse(link);
            
            Assert.Equal(hash.ToUpperInvariant(), info.InfoHash);
            Assert.Equal("SwiftGrab", info.Name);
        }

        [Fact]
        public void Parse_Base32MagnetLink_ExtractsInfoHash()
        {
            // Hash: 7fb736d50692797e0b5336e8b4e4776e2794c489
            // Base32 (RFC 4648, verified round-trip): P63TNVIGSJ4X4C2TG3ULJZDXNYTZJREJ
            var hash = "7FB736D50692797E0B5336E8B4E4776E2794C489";
            var base32 = "P63TNVIGSJ4X4C2TG3ULJZDXNYTZJREJ";
            var link = $"magnet:?xt=urn:btih:{base32}&dn=Test";
            
            var info = MagnetLinkParser.Parse(link);
            
            Assert.Equal(hash.ToUpperInvariant(), info.InfoHash);
        }

        [Fact]
        public void Parse_MultipleTrackers_ExtractsAll()
        {
            var link = "magnet:?xt=urn:btih:88594AAACBDE62954611593F465C9BDC0029FC97&tr=udp://tracker1&tr=udp://tracker2";
            
            var info = MagnetLinkParser.Parse(link);
            
            Assert.Contains("udp://tracker1", info.Trackers);
            Assert.Contains("udp://tracker2", info.Trackers);
        }
    }
}
