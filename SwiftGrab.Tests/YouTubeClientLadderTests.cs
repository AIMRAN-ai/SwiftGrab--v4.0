using System.Linq;
using SwiftGrab.Services.VideoDownload;
using Xunit;

namespace SwiftGrab.Tests;

/// <summary>
/// Locks down the client-ladder ordering. The ordering is the actual fix for YouTube
/// downloads, so it gets explicit regression coverage.
/// </summary>
public class YouTubeClientLadderTests
{
    [Fact]
    public void FirstRungs_DoNotRequirePoToken()
    {
        // Regression guard: SwiftGrab previously led with ios,android,web_creator,mweb -
        // every one of which requires a PO token for GVS, so every download 403'd.
        var firstThree = YouTubeClientLadder.Rungs.Take(3);

        Assert.All(firstThree, r => Assert.False(r.RequiresPoToken, r.Id));
    }

    [Fact]
    public void PreviouslyPrimaryClients_AreAllPoTokenGated()
    {
        var previouslyPrimary = new[] { "ios", "android", "web_creator", "mweb" };

        foreach (var id in previouslyPrimary)
        {
            var rung = YouTubeClientLadder.Rungs.Single(r => r.Id.Split(',').Contains(id));
            Assert.True(rung.RequiresPoToken, $"{id} should be marked PO-token gated");
        }
    }

    [Fact]
    public void PoTokenFreeRungs_ComeBeforePoTokenRungs()
    {
        var ids = YouTubeClientLadder.Rungs.Select(r => r.Id).ToList();
        var lastFree = ids.FindLastIndex(id => !YouTubeClientLadder.Rungs[ids.IndexOf(id)].RequiresPoToken);
        var firstGated = ids.FindIndex(id => YouTubeClientLadder.Rungs[ids.IndexOf(id)].RequiresPoToken);

        Assert.True(lastFree < firstGated,
            "PO-token-free clients must all precede PO-token-gated clients.");
    }

    [Fact]
    public void AndroidVr_IsFirstRung()
    {
        Assert.Equal("android_vr", YouTubeClientLadder.Rungs[0].Id);
        Assert.False(YouTubeClientLadder.Rungs[0].RequiresCookies);
    }

    [Fact]
    public void EveryRung_DocumentsALimitation()
    {
        Assert.All(YouTubeClientLadder.Rungs,
            r => Assert.False(string.IsNullOrWhiteSpace(r.Limitation), r.Id));
    }

    [Fact]
    public void ExtractorArgs_UsesExpectedFormat()
    {
        Assert.Equal("youtube:player_client=android_vr", YouTubeClientLadder.ExtractorArgsFor(0));
    }

    [Fact]
    public void ClampIndex_StaysInRange()
    {
        Assert.Equal(0, YouTubeClientLadder.ClampIndex(-5));
        Assert.Equal(YouTubeClientLadder.Count - 1, YouTubeClientLadder.ClampIndex(999));
        Assert.Equal(2, YouTubeClientLadder.ClampIndex(2));
    }

    [Fact]
    public void Candidates_ExcludesCookieGatedRungs_WhenNoCookiesConfigured()
    {
        var ids = YouTubeClientLadder.Candidates(cookiesConfigured: false).Select(r => r.Id).ToList();

        Assert.DoesNotContain("tv", ids);
        Assert.DoesNotContain("ios,android,web_creator", ids);
        Assert.Contains("android_vr", ids);
    }

    [Fact]
    public void Candidates_IncludesCookieGatedRungs_WhenCookiesConfigured()
    {
        var ids = YouTubeClientLadder.Candidates(cookiesConfigured: true).Select(r => r.Id).ToList();

        Assert.Contains("tv", ids);
    }

    [Fact]
    public void WithoutCookies_AtLeastOneUsableRungRemains()
    {
        // Otherwise a user with no browser would have no viable client at all.
        Assert.NotEmpty(YouTubeClientLadder.Candidates(cookiesConfigured: false));
    }
}