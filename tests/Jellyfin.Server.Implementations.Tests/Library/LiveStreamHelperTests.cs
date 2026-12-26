using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class LiveStreamHelperTests
{
    [Theory]
    [InlineData(100L, null, 100L)] // a finite source stays finite if the probe finds no duration
    [InlineData(100L, 90L, 90L)]
    [InlineData(null, 90L, null)] // a live channel stays live
    public async Task AddMediaInfoWithProbe_RunTime_ReturnsExpected(long? original, long? probed, long? expected)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaInfo { RunTimeTicks = probed });
        var helper = new LiveStreamHelper(encoder.Object, NullLogger.Instance, Mock.Of<IApplicationPaths>());
        var source = new MediaSourceInfo { Protocol = MediaProtocol.Http, Path = "http://localhost/a.m3u8", RunTimeTicks = original };

        await helper.AddMediaInfoWithProbe(source, false, false, TestContext.Current.CancellationToken);

        Assert.Equal(expected, source.RunTimeTicks);
    }
}
