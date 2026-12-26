using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.LiveTv;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.LiveTv.TunerHosts;

/// <summary>
/// Finds the playlist of a finished programme in the archive of an IPTV provider with <c>catchup="shift"</c>.
/// </summary>
/// <remarks>
/// The advertised way (<c>?utc=</c>) only gives a rolling playlist that plays like a live channel. Its variant is named
/// <c>timeshift_abs-START</c>, and the same server offers <c>archive-START-DURATION</c> next to it: a complete
/// playlist with an end, which can be seeked. Such servers answer 200 with the live channel or a placeholder when they do
/// not have the requested time, so the playlist is checked before use.
/// </remarks>
internal sealed partial class ArchiveUrlResolver
{
    private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan _maxStartDifference = TimeSpan.FromMinutes(2);

    private readonly HttpClient _httpClient;
    private readonly ILogger _logger;

    public ArchiveUrlResolver(HttpClient httpClient, ILogger logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    [GeneratedRegex(@"^timeshift_abs-\d+(?<suffix>(\.[a-z0-9]+)*\.m3u8)$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex ShiftedVariantRegex();

    /// <summary>
    /// Gets the url of the archive playlist. The urls contain credentials and must not be logged.
    /// </summary>
    /// <param name="channelUrl">The url of the live channel.</param>
    /// <param name="userAgent">The user agent.</param>
    /// <param name="startUtc">The start of the wanted period.</param>
    /// <param name="duration">The length of the wanted period.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The url.</returns>
    public async Task<string> Resolve(string channelUrl, string? userAgent, DateTime startUtc, TimeSpan duration, CancellationToken cancellationToken)
    {
        var start = new DateTimeOffset(startUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        var seconds = (long)duration.TotalSeconds;

        var shiftUrl = BuildShiftUrl(channelUrl, start, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var (master, masterUri) = await GetPlaylist(new Uri(shiftUrl), userAgent, cancellationToken).ConfigureAwait(false);

        var variantLine = master.Split('\n').Select(i => i.Trim()).FirstOrDefault(i => i.Length > 0 && i[0] != '#');
        if (variantLine is null
            || !Uri.TryCreate(masterUri, variantLine, out var variantUri)
            || !TryRewriteVariant(variantUri, start, seconds, out var archiveUri))
        {
            _logger.LogWarning("The provider did not answer the archive request with a time-shifted playlist");
            throw new ResourceNotFoundException("The programme is not available in the archive.");
        }

        var (playlist, _) = await GetPlaylist(archiveUri, userAgent, cancellationToken).ConfigureAwait(false);
        var problem = GetProblem(playlist, startUtc, duration);
        if (problem is not null)
        {
            _logger.LogWarning("Unusable archive playlist for {Start:O} + {Seconds}s: {Problem}", startUtc, seconds, problem);
            throw new ResourceNotFoundException("The programme is not available in the archive.");
        }

        return archiveUri.AbsoluteUri;
    }

    internal static string BuildShiftUrl(string channelUrl, long start, long now)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"{channelUrl}{(channelUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?')}utc={start}&lutc={now}");

    internal static bool TryRewriteVariant(Uri variant, long start, long seconds, out Uri archive)
    {
        archive = variant;
        var path = variant.AbsolutePath;
        var nameIndex = path.LastIndexOf('/', StringComparison.Ordinal) + 1;
        var match = ShiftedVariantRegex().Match(path[nameIndex..]);
        if (!match.Success)
        {
            return false;
        }

        archive = new UriBuilder(variant)
        {
            Path = string.Create(CultureInfo.InvariantCulture, $"{path[..nameIndex]}archive-{start}-{seconds}{match.Groups["suffix"].Value}")
        }.Uri;
        return true;
    }

    /// <summary>
    /// Checks that a playlist really is the requested part of the archive.
    /// </summary>
    /// <param name="playlist">The playlist.</param>
    /// <param name="startUtc">The requested start.</param>
    /// <param name="duration">The requested length.</param>
    /// <returns>What is wrong with it, or <c>null</c>.</returns>
    internal static string? GetProblem(string playlist, DateTime startUtc, TimeSpan duration)
    {
        const string DurationTag = "#EXTINF:";
        const string DateTag = "#EXT-X-PROGRAM-DATE-TIME:";

        var hasEnd = false;
        double total = 0;
        DateTime? firstDate = null;
        foreach (var rawLine in playlist.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith(DurationTag, StringComparison.Ordinal))
            {
                var value = line.AsSpan(DurationTag.Length);
                var comma = value.IndexOf(',');
                if (double.TryParse(comma < 0 ? value : value[..comma], NumberStyles.Float, CultureInfo.InvariantCulture, out var segment))
                {
                    total += segment;
                }
            }
            else if (firstDate is null
                && line.StartsWith(DateTag, StringComparison.Ordinal)
                && DateTime.TryParse(
                    line.AsSpan(DateTag.Length),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out var date))
            {
                firstDate = date;
            }
            else if (string.Equals(line, "#EXT-X-ENDLIST", StringComparison.Ordinal))
            {
                hasEnd = true;
            }
        }

        if (!hasEnd)
        {
            return "it has no end, so it is a live stream";
        }

        if (firstDate.HasValue && (firstDate.Value - startUtc).Duration() > _maxStartDifference)
        {
            return string.Create(CultureInfo.InvariantCulture, $"it starts at {firstDate.Value:O}");
        }

        if (total < duration.TotalSeconds / 2)
        {
            return string.Create(CultureInfo.InvariantCulture, $"it is only {total:F0}s long");
        }

        return null;
    }

    private async Task<(string Content, Uri Uri)> GetPlaylist(Uri uri, string? userAgent, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrEmpty(userAgent))
        {
            request.Headers.TryAddWithoutValidation(HeaderNames.UserAgent, userAgent);
        }

        using var response = await _httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            _logger.LogWarning("The provider refused the archive request (403), probably because too many streams are open");
            throw new LiveTvConflictException("The provider refused the stream. Too many streams may be open.");
        }

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("The provider answered the archive request with {StatusCode}", (int)response.StatusCode);
            throw new ResourceNotFoundException("The programme is not available in the archive.");
        }

        var content = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        return (content, response.RequestMessage?.RequestUri ?? uri);
    }
}
