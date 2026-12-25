using System;
using System.Collections.Generic;
using System.Linq;

namespace SwiftGrab.Services.VideoDownload;

/// <summary>
/// One rung on the YouTube Innertube client ladder.
/// </summary>
/// <param name="Id">Stable identifier, also used as the yt-dlp <c>player_client</c> list value.</param>
/// <param name="RequiresPoToken">
/// True when YouTube demands a Proof-of-Origin token for Google Video Server (GVS)
/// requests. GVS is the actual media-stream fetch, so a rung requiring a PO token
/// yields formats that extract fine but fail to download with HTTP 403.
/// </param>
/// <param name="RequiresCookies">True when the client returns DRM-protected formats unless cookies are supplied.</param>
/// <param name="Limitation">Human-readable caveat, surfaced in diagnostics.</param>
public sealed record YtDlpClientProfile(
    string Id,
    bool RequiresPoToken,
    bool RequiresCookies,
    string Limitation)
{
    /// <summary>The <c>--extractor-args youtube:player_client=...</c> fragment for this rung.</summary>
    public string ExtractorArgs => $"youtube:player_client={Id}";
}

/// <summary>
/// Ordered ladder of Innertube clients, cheapest/most-permissive first.
/// </summary>
/// <remarks>
/// Why this exists: SwiftGrab hardcoded <c>ios,android,web_creator,mweb</c> as its
/// primary client list. Per yt-dlp's PO Token wiki (rev. 2026-07-12) every one of those
/// four clients requires a PO token for GVS, so every download 403'd unless a PO token
/// provider plugin was installed - which SwiftGrab never shipped. The clients that do
/// NOT require a PO token had been relegated to the error-recovery fallback, inverting
/// the correct priority.
/// </remarks>
public static class YouTubeClientLadder
{
    /// <summary>
    /// Rungs in escalation order. Index 0 is tried first.
    /// </summary>
    public static IReadOnlyList<YtDlpClientProfile> Rungs { get; } = new[]
    {
        // --- PO-token-free rungs: these work out of the box. ---
        new YtDlpClientProfile(
            "android_vr",
            RequiresPoToken: false,
            RequiresCookies: false,
            "YouTube 'Made for Kids' videos are unavailable on this client."),

        new YtDlpClientProfile(
            "tv",
            RequiresPoToken: false,
            RequiresCookies: true,
            "Returns DRM-protected formats unless browser cookies are supplied."),

        new YtDlpClientProfile(
            "web_embedded",
            RequiresPoToken: false,
            RequiresCookies: false,
            "Only embeddable videos are available on this client."),

        // --- PO-token rungs: escalate only after the above fail. ---
        new YtDlpClientProfile(
            "mweb",
            RequiresPoToken: true,
            RequiresCookies: false,
            "Requires a PO token for stream requests; needs cookies to be effective."),

        new YtDlpClientProfile(
            "ios,android,web_creator",
            RequiresPoToken: true,
            RequiresCookies: true,
            "Requires a PO token. 'android'/'ios' reject account cookies; 'web_creator' needs them.")
    };

    /// <summary>Rung indices that can succeed without a PO token provider.</summary>
    public static bool WorksWithoutPoToken(int index) =>
        index >= 0 && index < Rungs.Count && !Rungs[index].RequiresPoToken;

    /// <summary>
    /// Rungs worth attempting given the available authentication.
    /// </summary>
    /// <param name="cookiesConfigured">Whether a browser has been configured for cookies.</param>
    /// <param name="poTokenProviderAvailable">
    /// Whether a PO Token provider plugin is installed. SwiftGrab ships none, so this
    /// defaults to false and every PO-token-gated rung is excluded - attempting one can
    /// only ever produce a 403 on the media request.
    /// </param>
    /// <remarks>
    /// Cookies do not rescue a PO-token-gated rung on their own, so a cookie-gated rung is
    /// never offered here. Ordering therefore runs: PO-token-free rungs first, then
    /// cookie-gated ones once cookies exist. PO-token rungs only appear if a provider is
    /// genuinely present.
    /// </remarks>
    public static IEnumerable<YtDlpClientProfile> Candidates(
        bool cookiesConfigured,
        bool poTokenProviderAvailable = false)
    {
        foreach (var rung in Rungs)
        {
            if (rung.RequiresPoToken && !poTokenProviderAvailable)
                continue;

            if (rung.RequiresCookies && !cookiesConfigured)
                continue;

            yield return rung;
        }
    }

    /// <summary>Total number of rungs.</summary>
    public static int Count => Rungs.Count;

    /// <summary>
    /// Chooses the starting rung given a preferred index and whether cookies exist.
    /// Returns an index into <see cref="Rungs"/>, clamped into range.
    /// </summary>
    public static int ClampIndex(int index)
    {
        if (index < 0) return 0;
        if (index >= Rungs.Count) return Rungs.Count - 1;
        return index;
    }

    /// <summary>Formats the extractor-args value for a rung.</summary>
    public static string ExtractorArgsFor(int index) => Rungs[ClampIndex(index)].ExtractorArgs;
}