using System.Globalization;

namespace GmmPanel.Protocol;

// A moment as a game server sends it, in seconds since 1970. Null for anything that isn't one: a number no date has would
// throw, and take the page with it
public static class UnixTime
{
    private static readonly long Last = new DateTimeOffset(9999, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();   // Room for any time zone

    public static DateTimeOffset? Read(string? seconds) =>
        long.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out long at) && at > 0 && at <= Last ? DateTimeOffset.FromUnixTimeSeconds(at) : null;
}
