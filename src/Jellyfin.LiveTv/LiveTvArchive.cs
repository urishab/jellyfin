using System;
using System.Globalization;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Entities;

namespace Jellyfin.LiveTv;

/// <summary>
/// The rules for playing finished programmes from the provider's archive.
/// </summary>
internal static class LiveTvArchive
{
    /// <summary>
    /// The provider id that holds the number of days a channel's archive goes back.
    /// </summary>
    public const string CatchupDaysKey = "CatchupDays";

    // Guide times are not exact, so play a bit more than the guide says.
    private static readonly TimeSpan _paddingBefore = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _paddingAfter = TimeSpan.FromMinutes(5);

    // The archive lags a little behind the live channel.
    private static readonly TimeSpan _archiveDelay = TimeSpan.FromSeconds(30);

    public static int GetCatchupDays(LiveTvChannel? channel)
        => int.TryParse(channel?.GetProviderId(CatchupDaysKey), NumberStyles.None, CultureInfo.InvariantCulture, out var days) ? days : 0;

    public static bool IsPlayable(LiveTvProgram program, LiveTvChannel? channel, DateTime now)
    {
        var days = GetCatchupDays(channel);

        return days > 0
            && program.EndDate is { } end
            && end > program.StartDate
            && end.AddMinutes(1) <= now
            && program.StartDate >= now.AddDays(-days).AddMinutes(10);
    }

    public static (DateTime Start, DateTime End) GetPeriod(DateTime start, DateTime end, DateTime now)
    {
        var paddedEnd = end + _paddingAfter;
        var available = now - _archiveDelay;

        return (start - _paddingBefore, paddedEnd < available ? paddedEnd : available);
    }

    public static DateTime GetGuideStart(int catchupDays, DateTime now)
        => catchupDays > 0 ? now.AddDays(-catchupDays) : now.AddHours(-1);
}
