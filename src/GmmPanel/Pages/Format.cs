using System.Text.RegularExpressions;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// Times and lengths in the request's language (Lang.cs)
public static class Format
{
    // Gold, silver or bronze for a top-3 place on a board (both profiles), else nothing
    public static string? Medal(int? place) => place switch { 1 => "medal gold", 2 => "medal silver", 3 => "medal bronze", _ => null };
    public static string? Medal(string? place) => Medal(int.TryParse(place, System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : null);

    // A list's count under its pager: "1,234 in all", or "Over 10,000" for a search that stopped counting (PanelDb.CountCap)
    public static string Total(int total) => total > GmmPanel.Data.PanelDb.CountCap
        ? F("Over {0}", Num(GmmPanel.Data.PanelDb.CountCap))
        : F("{0} in all", Num(total));

    // "2 minutes ago", for status and events, in the form each language needs for the count (Lang.N). After 30 days the day,
    // as Day writes it ("Nov 20", "20.11."; the year only when it isn't this one), so one list never mixes "12 days ago" with
    // a date and a time. From 24 hours on it counts days of the calendar, in the panel's time zone (PanelTime) as the dates
    // beside it are: "yesterday" is the day before today, however late or early it is now
    public static string Ago(DateTimeOffset? at) => Ago(at, DateTimeOffset.UtcNow);

    internal static string Ago(DateTimeOffset? at, DateTimeOffset now)
    {
        if (at == null)
            return T("never");
        TimeSpan age = now - at.Value;
        if (age < TimeSpan.FromSeconds(10)) return T("just now");
        if (age < TimeSpan.FromMinutes(1)) return N((int)age.TotalSeconds, "{0} second ago", "{0} seconds ago");
        if (age < TimeSpan.FromHours(1)) return N((int)age.TotalMinutes, "{0} minute ago", "{0} minutes ago");
        int days = DaysBetween(at.Value, now);
        if (age < TimeSpan.FromDays(1) || days == 0) return N((int)age.TotalHours, "{0} hour ago", "{0} hours ago");
        if (days == 1) return T("yesterday");
        if (age < TimeSpan.FromDays(30)) return N(days, "{0} day ago", "{0} days ago");
        return Day(GmmPanel.Data.PanelTime.Day(at.Value));
    }

    // Midnights between two moments. 24 hours later can still be the same day (0), the day clocks go back
    private static int DaysBetween(DateTimeOffset from, DateTimeOffset to) => GmmPanel.Data.PanelTime.Day(to).DayNumber - GmmPanel.Data.PanelTime.Day(from).DayNumber;

    // How long until: "in 5 minutes", "in 3 hours", "tomorrow", "in 4 days" (a task's next run), in days of the calendar as Ago
    public static string In(DateTimeOffset at) => In(at, DateTimeOffset.UtcNow);

    internal static string In(DateTimeOffset at, DateTimeOffset now)
    {
        TimeSpan wait = at - now;
        if (wait < TimeSpan.FromMinutes(1)) return T("under a minute");
        if (wait < TimeSpan.FromHours(1)) return N((int)Math.Ceiling(wait.TotalMinutes), "in {0} minute", "in {0} minutes");
        int days = DaysBetween(now, at);
        if (wait < TimeSpan.FromDays(1) || days == 0) return N((int)wait.TotalHours, "in {0} hour", "in {0} hours");
        return days == 1 ? T("tomorrow") : N(days, "in {0} day", "in {0} days");
    }

    // CS2-SimpleAdmin's MUTE (voice), GAG (chat) and SILENCE (both) as words
    public static string Sanction(string? type) => type?.ToUpperInvariant() switch { "MUTE" => T("Mute"), "GAG" => T("Gag"), "SILENCE" => T("Mute and gag"), _ => type ?? "" };

    // How a plugin's list writes a time
    private static readonly string[] Written = { "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss" };

    // When a list's time was, or null when there's none ("Never"): the moment sent with it ("<key>.at"), else the plugin's own
    // time, which GameModeManager writes in UTC. Pages show it as every other time (Ago, Short), in the panel's time zone
    public static DateTimeOffset? Moment(IReadOnlyDictionary<string, string?> row, string key) =>
        GmmPanel.Protocol.UnixTime.Read(row.GetValueOrDefault(key + ".at"))
        ?? (DateTimeOffset.TryParseExact(row.GetValueOrDefault(key), Written, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? at : null);

    // A moment on the panel's clock, short: "Nov 13, 18:38"
    public static string Short(DateTimeOffset at) => Short(GmmPanel.Data.PanelTime.Local(at).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));

    // A date and time as written on the panel's clock ("yyyy-MM-dd HH:mm"): short, as "Nov 13, 18:38" in the page's language,
    // with the year when it isn't this year. Anything else as it came.
    public static string Short(string? value)
    {
        if (!DateTime.TryParseExact(value, Written, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime at))
            return value ?? "";
        // The panel runs in invariant-globalization mode (no culture data), so the day's order is written out per language,
        // like Lang.Date; only English gets a month name
        bool thisYear = at.Year == GmmPanel.Data.PanelTime.Now.Year;
        string day = Current switch
        {
            "de" or "pl" or "ru" or "uk" or "lv" or "tr" => thisYear ? "dd.MM." : "dd.MM.yyyy",
            "fr" or "es" or "pt-BR" => thisYear ? "dd/MM" : "dd/MM/yyyy",
            "nl" => thisYear ? "dd-MM" : "dd-MM-yyyy",
            "hu" => thisYear ? "MM. dd." : "yyyy. MM. dd.",
            "zh-Hans" => thisYear ? "MM/dd" : "yyyy/MM/dd",
            _ => thisYear ? "MMM d" : "MMM d yyyy"
        };
        return at.ToString(day + ", HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    // A date and time: yyyy-MM-dd HH:mm:ss in English, else in the language's own short format
    // A day alone, as Short writes it
    public static string Day(DateOnly day) => Short(day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + " 00:00").Replace("00:00", "").TrimEnd(' ', ',');
    public static string Time(DateTimeOffset at) => Date(at, seconds: true);
    // The same in UTC, for logs (the Audit log says "Time (UTC)")
    public static string TimeUtc(DateTimeOffset at) => Date(at, seconds: true, utc: true);

    // Play time: "45 minutes", "12 hours", "3 days 4 hours"
    public static string Hours(long seconds)
    {
        if (seconds < 3600) return Minutes(Math.Max(0, seconds / 60));
        if (seconds < 86400 * 2) return HoursOf(seconds / 3600);
        return Both(DaysOf(seconds / 86400), seconds % 86400 / 3600, HoursOf);
    }

    // The same in short units, where a line is narrow (a phone's tiles): "45 min", "12 h", "9 d 23 h"; German "9 T. 23 Std.",
    // Russian "9 д 23 ч". Units, not words, so no plural forms
    public static string HoursShort(long seconds)
    {
        if (seconds < 3600) return F("{0} min", Num(Math.Max(0, seconds / 60)));
        if (seconds < 86400 * 2) return F("{0} h", Num(seconds / 3600));
        long hours = seconds % 86400 / 3600;
        string days = F("{0} d", Num(seconds / 86400));
        return hours > 0 ? days + " " + F("{0} h", Num(hours)) : days;
    }

    // A map's length on a narrow row, in the same units: "1 h 47 min", "35 min"
    public static string SpanShort(TimeSpan span) => span.TotalMinutes < 1 ? F("{0} min", "<1")
        : span.TotalDays >= 1 ? HoursShort((long)span.TotalSeconds)
        : string.Join(" ", new[] { span.Hours > 0 ? F("{0} h", Num(span.Hours)) : "", span.Minutes > 0 ? F("{0} min", Num(span.Minutes)) : "" }.Where(part => part.Length > 0));

    // A count of each unit in its words ("1 day", "5 days"; Polish "2 dni", Russian "2 дня"), and two of them as one length,
    // without a part that's 0 ("3 days", not "3 days 0 hours"). Every language here writes the two side by side
    private static string Minutes(long n) => N(n, "{0} minute", "{0} minutes");
    private static string HoursOf(long n) => N(n, "{0} hour", "{0} hours");
    private static string DaysOf(long n) => N(n, "{0} day", "{0} days");
    private static string Both(string first, long second, Func<long, string> words) => second > 0 ? first + " " + words(second) : first;

    // When a ban or mute ends, from its Issued time and Length as the agent writes them ("2026-12-17 22:52", "1 day", "3 hours",
    // "30 min", "Permanent"): the date and how long is left while it's on, "Never" for a permanent one, "Expired" once it's over.
    // Brief, for a list's column beside the status: "in 3 hours", "Dec 24" once it's over (the pop-up and the cell's tooltip
    // have the time too). Nothing when it was lifted early (its status says so) or the values can't be read
    public static string Ends(string? created, string? length, string? status, bool brief = false)
    {
        string state = (status ?? "").ToUpperInvariant();
        if (state is "UNBANNED" or "UNMUTED" or "REMOVED") return "";
        if (string.Equals(length, "Permanent", StringComparison.OrdinalIgnoreCase)) return state is "" or "ACTIVE" ? T("Never") : "";
        if (EndOf(created, length) is not { } end) return "";
        var ends = new DateTimeOffset(end, TimeSpan.Zero);
        string when = Short(ends);
        TimeSpan left = end - DateTime.UtcNow;
        if (state is "" or "ACTIVE" && left > TimeSpan.Zero)
        {
            // Whole phrases ("in 3 days"): a length put after "in" has the wrong ending in German, Latvian, Polish and Russian
            string wait = In(ends);
            return brief ? wait : $"{when} ({wait})";
        }
        return brief ? Day(GmmPanel.Data.PanelTime.Day(ends)) : F("Expired {0}", when);
    }

    // A ban's, mute's or warning's status as it is now. SimpleAdmin keeps one ACTIVE until it next cleans up, so one whose end
    // has passed reads EXPIRED, as SimpleAdmin will mark it. A list's status, its Appeal button and any count of what's in
    // force read the status through this, so they agree with Ends
    public static string? StatusNow(string? status, string? created, string? length) =>
        string.Equals(status, "ACTIVE", StringComparison.OrdinalIgnoreCase) && EndOf(created, length) is { } end && end <= DateTime.UtcNow ? "EXPIRED" : status;

    public static string? StatusNow(IReadOnlyDictionary<string, string?> row) =>
        StatusNow(row.GetValueOrDefault("status"), row.GetValueOrDefault("created"), row.GetValueOrDefault("length"));

    // Still in force: ACTIVE, and its end not passed
    public static bool InForce(IReadOnlyDictionary<string, string?> row) => string.Equals(StatusNow(row), "ACTIVE", StringComparison.OrdinalIgnoreCase);

    // Why a server's list or plugin can't be read, as GameModeManager puts it (its Panel/PanelData.cs) in English
    private static readonly (string Text, Regex Said)[] ServerReasons = new[]
    {
        "{0} isn't loaded.",
        "{0}'s database can't be reached. The server's log says why.",
        "{0}'s settings couldn't be read. The server's log says why.",
        "{0} is off in GameModeManager.json."
    }.Select(text => (text, new Regex($"^{Regex.Escape(text).Replace(@"\{0}", @"(\S+)")}$"))).ToArray();

    public static string? ServerReason(string? reason)
    {
        foreach (var (text, said) in ServerReasons)
            if (reason != null && said.Match(reason) is { Success: true } match)
                return F(text, match.Groups[1].Value);
        return reason == null ? null : T(reason);
    }

    // A rank as K4-System names it. Its first rank, before anyone has points, is "None", which reads as nothing set
    public static string Rank(string? name) => string.Equals(name?.Trim(), "None", StringComparison.OrdinalIgnoreCase) ? T("Unranked") : name ?? "";

    // Its Length in the page's language: "Permanent", "1 day", "3 hours", "30 minutes" (Polish "3 godziny")
    public static string Length(string? length)
    {
        if (string.Equals(length, "Permanent", StringComparison.OrdinalIgnoreCase)) return T("Permanent");
        var match = LengthWords.Match(length ?? "");
        if (!match.Success || !long.TryParse(match.Groups[1].Value, out long count)) return length ?? "";
        return match.Groups[2].Value.StartsWith("day") ? DaysOf(count) : match.Groups[2].Value.StartsWith("hour") ? HoursOf(count) : Minutes(count);
    }

    // As the agent writes a length (GameModeManager's PluginDatabase.Minutes): "1 day", "2 days", "3 hours", "30 min"
    private static readonly System.Text.RegularExpressions.Regex LengthWords = new(@"^(\d+) (day|days|hour|hours|min)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // When it ends, in UTC as SimpleAdmin writes its times (its Timezone setting, UTC unless changed); null for a permanent
    // one or values that can't be read
    private static DateTime? EndOf(string? created, string? length)
    {
        var match = LengthWords.Match(length ?? "");
        if (!match.Success || !long.TryParse(match.Groups[1].Value, out long count) || !DateTime.TryParseExact(created, Written,
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTime from))
            return null;
        long minutes = count * (match.Groups[2].Value.StartsWith("day") ? 1440 : match.Groups[2].Value.StartsWith("hour") ? 60 : 1);
        return minutes > 5_256_000 ? null : from.AddMinutes(minutes);   // Ten years at most: past that it's as good as permanent
    }

    // A file's size: "340 KB", "12.5 MB" (Retention, Status), with the language's decimal mark and units (French Ko, Mo)
    public static string Bytes(long bytes) => bytes < 1024 * 1024 ? F("{0} KB", Num(Math.Max(1, bytes / 1024))) : F("{0} MB", Num(bytes / 1024.0 / 1024, "#,0.#"));

    // How long: "2 hours 5 minutes"
    public static string Span(TimeSpan span) => span.TotalMinutes < 1 ? T("under a minute")
        : span.TotalHours < 1 ? Minutes((int)span.TotalMinutes)
        : span.TotalDays < 1 ? Both(HoursOf((int)span.TotalHours), span.Minutes, Minutes)
        : Both(DaysOf((int)span.TotalDays), span.Hours, HoursOf);

    // A country's flag (wwwroot/img/flags, flag-icons, MIT), or nothing for an unknown code. panel.js adds the country's
    // name in the page's language as the tooltip (data-region)
    private static readonly HashSet<string> FlagCodes = new(StringComparer.OrdinalIgnoreCase) { "AD", "AE", "AF", "AG", "AI", "AL", "AM", "AO", "AQ", "AR", "AS", "AT", "AU", "AW", "AX", "AZ", "BA", "BB", "BD", "BE", "BF", "BG", "BH", "BI", "BJ", "BL", "BM", "BN", "BO", "BQ", "BR", "BS", "BT", "BV", "BW", "BY", "BZ", "CA", "CC", "CD", "CF", "CG", "CH", "CI", "CK", "CL", "CM", "CN", "CO", "CP", "CR", "CU", "CV", "CW", "CX", "CY", "CZ", "DE", "DG", "DJ", "DK", "DM", "DO", "DZ", "EC", "EE", "EG", "EH", "ER", "ES", "ET", "EU", "FI", "FJ", "FK", "FM", "FO", "FR", "GA", "GB", "GD", "GE", "GF", "GG", "GH", "GI", "GL", "GM", "GN", "GP", "GQ", "GR", "GS", "GT", "GU", "GW", "GY", "HK", "HM", "HN", "HR", "HT", "HU", "IC", "ID", "IE", "IL", "IM", "IN", "IO", "IQ", "IR", "IS", "IT", "JE", "JM", "JO", "JP", "KE", "KG", "KH", "KI", "KM", "KN", "KP", "KR", "KW", "KY", "KZ", "LA", "LB", "LC", "LI", "LK", "LR", "LS", "LT", "LU", "LV", "LY", "MA", "MC", "MD", "ME", "MF", "MG", "MH", "MK", "ML", "MM", "MN", "MO", "MP", "MQ", "MR", "MS", "MT", "MU", "MV", "MW", "MX", "MY", "MZ", "NA", "NC", "NE", "NF", "NG", "NI", "NL", "NO", "NP", "NR", "NU", "NZ", "OM", "PA", "PC", "PE", "PF", "PG", "PH", "PK", "PL", "PM", "PN", "PR", "PS", "PT", "PW", "PY", "QA", "RE", "RO", "RS", "RU", "RW", "SA", "SB", "SC", "SD", "SE", "SG", "SH", "SI", "SJ", "SK", "SL", "SM", "SN", "SO", "SR", "SS", "ST", "SV", "SX", "SY", "SZ", "TC", "TD", "TF", "TG", "TH", "TJ", "TK", "TL", "TM", "TN", "TO", "TR", "TT", "TV", "TW", "TZ", "UA", "UG", "UM", "UN", "US", "UY", "UZ", "VA", "VC", "VE", "VG", "VI", "VN", "VU", "WF", "WS", "XK", "XX", "YE", "YT", "ZA", "ZM", "ZW" };
    public static Microsoft.AspNetCore.Html.IHtmlContent Flag(string? country) => country is { Length: 2 } && FlagCodes.Contains(country)
        ? new Microsoft.AspNetCore.Html.HtmlString($"<img class=\"flag\" src=\"/img/flags/{country.ToLowerInvariant()}.svg\" alt=\"{country.ToUpperInvariant()}\" title=\"{country.ToUpperInvariant()}\" data-region=\"{country.ToUpperInvariant()}\" width=\"20\" height=\"15\" loading=\"lazy\">")
        : Microsoft.AspNetCore.Html.HtmlString.Empty;

    // A profile's name with its flag: the last word and the flag held together, so a long name wraps a word with the flag
    // rather than leaving the flag alone on a line (a narrow phone header)
    public static Microsoft.AspNetCore.Html.IHtmlContent NameWithFlag(string name, string? country)
    {
        var flag = Flag(country);
        string encoded = System.Net.WebUtility.HtmlEncode(name);
        if (ReferenceEquals(flag, Microsoft.AspNetCore.Html.HtmlString.Empty))
            return new Microsoft.AspNetCore.Html.HtmlString(encoded);
        int cut = name.TrimEnd().LastIndexOf(' ') + 1;
        string head = System.Net.WebUtility.HtmlEncode(name[..cut]), last = System.Net.WebUtility.HtmlEncode(name[cut..]);
        string img = ((Microsoft.AspNetCore.Html.HtmlString)flag).Value ?? "";
        return new Microsoft.AspNetCore.Html.HtmlString($"{head}<span class=\"name-end\">{last}{img}</span>");
    }
}
