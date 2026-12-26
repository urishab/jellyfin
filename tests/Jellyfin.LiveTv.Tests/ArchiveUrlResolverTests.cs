using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.LiveTv.TunerHosts;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.LiveTv;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.LiveTv.Tests;

public class ArchiveUrlResolverTests
{
    private const string ShiftedMaster = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nhttp://cdn.example.com/ch/tracks-v1a1/timeshift_abs-1000.ts.m3u8?token=abc\n";
    private static readonly DateTime _start = new(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan _duration = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData("http://h/video.m3u8", "http://h/video.m3u8?utc=10&lutc=20")]
    [InlineData("http://h/video.m3u8?a=b", "http://h/video.m3u8?a=b&utc=10&lutc=20")]
    public void BuildShiftUrl_AddsTimes(string url, string expected)
        => Assert.Equal(expected, ArchiveUrlResolver.BuildShiftUrl(url, 10, 20));

    [Theory]
    [InlineData("http://h/c/timeshift_abs-5.ts.m3u8?token=x%2Fy", "http://h/c/archive-10-60.ts.m3u8?token=x%2Fy")]
    [InlineData("http://h:81/c/timeshift_abs-5.m3u8", "http://h:81/c/archive-10-60.m3u8")]
    [InlineData("http://h/c/mono.ts.m3u8?token=x", null)]
    [InlineData("http://h/timeshift_abs-5/index.m3u8", null)]
    public void TryRewriteVariant_ReturnsExpected(string variant, string? expected)
    {
        var ok = ArchiveUrlResolver.TryRewriteVariant(new Uri(variant), 10, 60, out var archive);

        Assert.Equal(expected is not null, ok);
        if (ok)
        {
            Assert.Equal(expected, archive.AbsoluteUri);
        }
    }

    [Fact]
    public void GetProblem_CompletePlaylist_ReturnsNull()
        => Assert.Null(ArchiveUrlResolver.GetProblem(Playlist("2026-12-26T10:00:04.5Z", 4), _start, _duration));

    [Theory]
    [InlineData("2026-12-26T10:00:04Z", 4, false)] // the live channel
    [InlineData("2026-12-26T15:00:00Z", 4, true)] // another time
    [InlineData("2026-12-26T10:00:04Z", 1, true)] // a placeholder
    public void GetProblem_WrongPlaylist_ReturnsProblem(string date, int segments, bool hasEnd)
        => Assert.NotNull(ArchiveUrlResolver.GetProblem(Playlist(date, segments, hasEnd), _start, _duration));

    [Fact]
    public async Task Resolve_GoodAnswers_ReturnsArchiveUrlWithTokenAfterTwoRequests()
    {
        var handler = new FakeHandler((HttpStatusCode.OK, ShiftedMaster), (HttpStatusCode.OK, Playlist("2026-12-26T10:00:04Z", 4)));

        var url = await Resolve(handler);

        var start = new DateTimeOffset(_start).ToUnixTimeSeconds();
        Assert.Equal($"http://cdn.example.com/ch/tracks-v1a1/archive-{start}-20.ts.m3u8?token=abc", url);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains($"utc={start}", handler.Requests[0].RequestUri!.Query, StringComparison.Ordinal);
        Assert.All(handler.Requests, i => Assert.Equal("agent (x)", i.Headers.UserAgent.ToString()));
    }

    [Fact]
    public async Task Resolve_Forbidden_ThrowsConflict()
        => await Assert.ThrowsAsync<LiveTvConflictException>(() => Resolve(new FakeHandler((HttpStatusCode.OK, ShiftedMaster), (HttpStatusCode.Forbidden, string.Empty))));

    [Fact]
    public async Task Resolve_LiveChannelInsteadOfArchive_ThrowsNotFound()
    {
        var live = new FakeHandler((HttpStatusCode.OK, "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nmono.ts.m3u8\n"));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Resolve(live));
        Assert.Single(live.Requests);

        var noEnd = new FakeHandler((HttpStatusCode.OK, ShiftedMaster), (HttpStatusCode.OK, Playlist("2026-12-26T10:00:04Z", 4, false)));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Resolve(noEnd));
    }

    private static Task<string> Resolve(FakeHandler handler)
        => new ArchiveUrlResolver(new HttpClient(handler), NullLogger.Instance)
            .Resolve("http://example.com/s/secret/ch/video.m3u8", "agent (x)", _start, _duration, TestContext.Current.CancellationToken);

    private static string Playlist(string date, int segments, bool hasEnd = true)
        => "#EXTM3U\n#EXT-X-PROGRAM-DATE-TIME:" + date + "\n"
            + string.Concat(Enumerable.Repeat("#EXTINF:5.000,\nseg.ts\n", segments))
            + (hasEnd ? "#EXT-X-ENDLIST\n" : string.Empty);

    private sealed class FakeHandler(params (HttpStatusCode Status, string Content)[] answers) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, content) = answers[Requests.Count];
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(content), RequestMessage = request });
        }
    }
}
