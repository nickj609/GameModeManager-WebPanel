using System.Collections.Concurrent;

namespace GmmPanel.Data;

// The panel's own time zone (Site settings, Appearance, "Time zone"): what scheduled tasks run by, and how the panel writes
// dates and hours (Lang.Date, the busy hours, the Tasks page). Unset, or a zone this machine doesn't have, is the host's own:
// TZ in Docker (UTC without it), the machine's zone elsewhere. Times are kept in UTC throughout; only showing them and
// reading a time typed for a schedule use the zone. The release image carries the zone data (Dockerfile); a zone is an IANA
// id ("Europe/London"), or a Windows id on a Windows host.
public static class PanelTime
{
    internal static PanelStore? Store;
    private static readonly ConcurrentDictionary<string, TimeZoneInfo?> Found = new(StringComparer.OrdinalIgnoreCase);

    public static TimeZoneInfo Zone => Find(Setting()) ?? TimeZoneInfo.Local;

    // Its id, shown beside schedules and times typed in it
    public static string Name => Zone.Id;

    // The zone of that id on this machine, or null (looked up once per id)
    public static TimeZoneInfo? Find(string? id) => string.IsNullOrWhiteSpace(id) ? null : Found.GetOrAdd(id.Trim(), key =>
        TimeZoneInfo.TryFindSystemTimeZoneById(key, out TimeZoneInfo? zone) ? zone : null);

    // A time as the panel's clock shows it
    public static DateTimeOffset Local(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Zone);

    // The panel's clock now ("this year", today, file names), and the day it shows for a time
    public static DateTime Now => Local(DateTimeOffset.UtcNow).DateTime;
    public static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(Local(at).DateTime);

    // "This week" is from Monday, the same everywhere: the Monday of a day's week, when the panel's clock shows it begin, and the
    // week's name (ISO, "2026-W46": the year is the one most of its days are in)
    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
    public static DateTimeOffset StartOfWeek(DateTimeOffset at) => FromLocal(Monday(Day(at)).ToDateTime(TimeOnly.MinValue));
    public static string WeekOf(DateOnly day)
    {
        DateTime date = day.ToDateTime(TimeOnly.MinValue);
        return $"{System.Globalization.ISOWeek.GetYear(date)}-W{System.Globalization.ISOWeek.GetWeekOfYear(date):D2}";
    }

    // A date and time typed in the panel's zone (a datetime-local field, a daily task's time): when it is. A time a clock
    // change skips (02:30 as clocks go forward at 02:00) is when the gap ends (03:00); one that happens twice (clocks going
    // back), the first
    public static DateTimeOffset FromLocal(DateTime local, TimeZoneInfo? zone = null)
    {
        zone ??= Zone;
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            DateTime end = local.AddTicks(-(local.Ticks % TimeSpan.TicksPerMinute));
            while (zone.IsInvalidTime(end))
                end = end.AddMinutes(1);
            return new DateTimeOffset(end, zone.GetUtcOffset(end));
        }
        TimeSpan offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    // Every zone this machine has, by id, for Site settings
    public static List<string> Choices() => TimeZoneInfo.GetSystemTimeZones().Select(z => z.Id).Order(StringComparer.OrdinalIgnoreCase).ToList();

    private static string? Setting()
    {
        try
        {
            return Store?.Current.Site.TimeZone;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;   // panel.json can't be read just now: the host's zone, so a page (the error page too) can show a time
        }
    }
}
