using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Jellyfin.LiveTv.TunerHosts;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.LiveTv.Tests;

public class ArchiveTests
{
    private static readonly DateTime _start = new(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    // Type in the header, days on the channel
    [InlineData("#EXTM3U catchup-type=\"shift\"", "catchup-days=\"7\"", 7)]
    [InlineData("#EXTM3U catchup-type=\"shift\"", "tvg-rec=\"5\"", 5)]
    [InlineData("#EXTM3U catchup-type=\"shift\"", "tvg-rec=\"5\" catchup-days=\"0\"", 0)]
    [InlineData("#EXTM3U catchup=\"shift\" catchup-days=\"3\"", "", 3)]
    // The channel wins over the header
    [InlineData("#EXTM3U catchup=\"shift\" catchup-days=\"3\"", "catchup-days=\"2\"", 2)]
    [InlineData("#EXTM3U catchup=\"shift\"", "catchup=\"append\" catchup-days=\"2\"", 0)]
    // Nothing to work with
    [InlineData("#EXTM3U", "catchup-days=\"7\"", 0)]
    [InlineData("#EXTM3U catchup-type=\"shift\"", "", 0)]
    [InlineData("#EXTM3U catchup-type=\"shift\"", "catchup-days=\"x\"", 0)]
    public async Task Parse_CatchupAttributes_ReturnsDays(string header, string attributes, int expected)
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, header + "\n#EXTINF:0 tvg-id=\"a\" " + attributes + ",Name\nhttp://example.com/a/video.m3u8\n", TestContext.Current.CancellationToken);

            var result = await new M3uParser(NullLogger.Instance, Mock.Of<IHttpClientFactory>())
                .Parse(new TunerHostInfo { Id = "t", Url = file }, "m3u_", TestContext.Current.CancellationToken);

            var channel = Assert.Single(result.Channels);
            Assert.Equal("Name", channel.Name);
            Assert.Equal(expected, result.CatchupDays[channel.Id]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("7", -120, -60, true)]
    [InlineData("7", -60, 0, false)] // just ended
    [InlineData("7", -30, 30, false)] // on air
    [InlineData("7", -60 * 24 * 7, (-60 * 24 * 7) + 60, false)] // about to leave the archive
    [InlineData("7", (-60 * 24 * 7) + 30, (-60 * 24 * 7) + 60, true)]
    [InlineData(null, -120, -60, false)]
    [InlineData("0", -120, -60, false)]
    public void IsPlayable_ReturnsExpected(string? days, int startMinutes, int endMinutes, bool expected)
    {
        var channel = new LiveTvChannel();
        if (days is not null)
        {
            channel.SetProviderId(LiveTvArchive.CatchupDaysKey, days);
        }

        var program = new LiveTvProgram { StartDate = _start.AddMinutes(startMinutes), EndDate = _start.AddMinutes(endMinutes) };

        Assert.Equal(expected, LiveTvArchive.IsPlayable(program, channel, _start));
    }

    [Fact]
    public void GetPeriod_PadsButNeverAsksForTheFuture()
    {
        Assert.Equal((_start.AddMinutes(-61), _start.AddMinutes(-25)), LiveTvArchive.GetPeriod(_start.AddMinutes(-60), _start.AddMinutes(-30), _start));
        Assert.Equal((_start.AddMinutes(-61), _start.AddSeconds(-30)), LiveTvArchive.GetPeriod(_start.AddMinutes(-60), _start.AddMinutes(-2), _start));
    }

    [Fact]
    public void GetGuideStart_OnlyChannelsWithArchiveGoBack()
    {
        Assert.Equal(_start.AddDays(-7), LiveTvArchive.GetGuideStart(7, _start));
        Assert.Equal(_start.AddHours(-1), LiveTvArchive.GetGuideStart(0, _start));
    }
}
