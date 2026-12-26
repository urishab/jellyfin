using System.Collections.Generic;
using MediaBrowser.Controller.LiveTv;

namespace Jellyfin.LiveTv.TunerHosts;

/// <summary>
/// The content of an M3U playlist.
/// </summary>
/// <param name="Channels">The channels.</param>
/// <param name="CatchupDays">How many days back the provider's archive goes, by channel id.</param>
internal sealed record M3uParseResult(List<ChannelInfo> Channels, IReadOnlyDictionary<string, int> CatchupDays);
