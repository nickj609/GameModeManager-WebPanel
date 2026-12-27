using GmmPanel.Data;
using GmmPanel.Pages;

namespace GmmPanel.Tests;

// Format.Ago ("5 min ago") and Format.In ("in 5 min"): which form each length gets, and the number in it. The words
// themselves are the lang files' (LangTool checks those), so the counted forms are matched by their number and unit only.
public class FormatTests
{
    private static DateTimeOffset Ago(TimeSpan span) => DateTimeOffset.UtcNow - span;
    private static DateTimeOffset From(TimeSpan span) => DateTimeOffset.UtcNow + span;

    // A moment on the panel's clock, for what goes by the day
    private static DateTimeOffset On(string local) => PanelTime.FromLocal(DateTime.Parse(local, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void NeverForNoTime() => Assert.Equal("never", Format.Ago(null));

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void JustNowUnderTenSeconds(int seconds) => Assert.Equal("just now", Format.Ago(Ago(TimeSpan.FromSeconds(seconds))));

    // A clock a little ahead on the server's side is still "just now", never "-3 s ago"
    [Fact]
    public void JustNowForATimeAhead() => Assert.Equal("just now", Format.Ago(From(TimeSpan.FromSeconds(3))));

    [Theory]
    [InlineData(12, @"^12 s")]
    [InlineData(59, @"^59 s")]
    [InlineData(60, @"^1 min")]
    [InlineData(59 * 60 + 30, @"^59 min")]
    [InlineData(60 * 60, @"^1 h")]
    [InlineData(23 * 3600 + 1800, @"^23 h")]
    public void CountsInTheLargestWholeUnit(int seconds, string start)
    {
        string text = Format.Ago(Ago(TimeSpan.FromSeconds(seconds)));
        Assert.Matches(start, text);
        Assert.EndsWith("ago", text);
    }

    // By the calendar, not by 24 hours: the evening of the 24th is 2 days ago on the 26th, however early
    [Theory]
    [InlineData("2026-01-25 23:00", "2026-01-26 22:30", "23 hours ago")]
    [InlineData("2026-01-25 23:00", "2026-01-26 23:30", "yesterday")]
    [InlineData("2026-01-25 00:10", "2026-01-26 23:50", "yesterday")]
    [InlineData("2026-01-24 23:50", "2026-01-26 00:10", "2 days ago")]
    [InlineData("2026-01-24 19:19", "2026-01-26 12:00", "2 days ago")]
    [InlineData("2026-01-24 12:00", "2026-01-26 19:19", "2 days ago")]
    [InlineData("2026-01-02 09:00", "2026-01-31 12:00", "29 days ago")]
    public void DaysAgoByTheCalendar(string at, string now, string text) => Assert.Equal(text, Format.Ago(On(at), On(now)));

    [Theory]
    [InlineData("2026-01-26 19:19", "2026-01-27 18:30", "in 23 hours")]
    [InlineData("2026-01-26 19:19", "2026-01-27 19:30", "tomorrow")]
    [InlineData("2026-01-26 00:10", "2026-01-27 23:50", "tomorrow")]
    [InlineData("2026-01-26 19:20", "2026-01-28 19:19", "in 2 days")]   // A ban of 2 days, just given
    [InlineData("2026-01-26 23:50", "2026-01-28 00:10", "in 2 days")]
    [InlineData("2026-01-26 23:50", "2026-01-30 00:10", "in 4 days")]
    public void DaysAheadByTheCalendar(string now, string at, string text) => Assert.Equal(text, Format.In(On(at), On(now)));

    // A month or more: the day as Format.Day writes it, not "45 days ago" nor a date and time
    [Fact]
    public void TheDayAfterAMonth()
    {
        DateTimeOffset at = Ago(TimeSpan.FromDays(45));
        string text = Format.Ago(at);
        Assert.DoesNotContain("ago", text);
        Assert.DoesNotContain(":", text);
        Assert.Equal(Format.Day(PanelTime.Day(at)), text);
    }

    // "Nov 20" this year, "Nov 20 2025" before it; German writes the day first, with the year only when it isn't this one
    [Fact]
    public void TheYearOnlyWhenItIsntThisOne()
    {
        DateTimeOffset old = Ago(TimeSpan.FromDays(400));
        DateTime local = PanelTime.Local(old).DateTime;
        Assert.Equal(local.ToString("MMM d yyyy", System.Globalization.CultureInfo.InvariantCulture), Format.Ago(old));
        DateTimeOffset recent = Ago(TimeSpan.FromDays(31));
        Assert.Matches(PanelTime.Local(recent).Year == PanelTime.Now.Year ? @"^[A-Z][a-z]{2} \d{1,2}$" : @"^[A-Z][a-z]{2} \d{1,2} \d{4}$", Format.Ago(recent));
        string before = Lang.Current;
        Lang.Current = "de";
        try
        {
            Assert.Equal(local.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture), Format.Ago(old));
        }
        finally
        {
            Lang.Current = before;
        }
    }

    [Theory]
    [InlineData(-60)]
    [InlineData(0)]
    [InlineData(59)]
    public void UnderAMinute(int seconds) => Assert.Equal("under a minute", Format.In(From(TimeSpan.FromSeconds(seconds))));

    // Rounded up: a task due in 4 min 10 s runs "in 5 min", never "in 4 min" after it
    [Theory]
    [InlineData(4 * 60 + 10, @"^in 5 min")]
    [InlineData(59 * 60 + 10, @"^in 60 min")]
    [InlineData(3600 + 60, @"^in 1 h")]
    [InlineData(23 * 3600 + 1800, @"^in 23 h")]
    public void InTheLargestUnit(int seconds, string start) => Assert.Matches(start, Format.In(From(TimeSpan.FromSeconds(seconds))));

    // Another language: the same forms, worded by its lang file
    [Fact]
    public void WordedInTheRequestsLanguage()
    {
        string before = Lang.Current;
        Lang.Current = "de";
        try
        {
            Assert.Equal(Lang.T("just now"), Format.Ago(Ago(TimeSpan.Zero)));
            Assert.NotEqual("just now", Format.Ago(Ago(TimeSpan.Zero)));
            Assert.Equal(Lang.T("tomorrow"), Format.In(On("2026-01-27 23:50"), On("2026-01-26 09:00")));
            Assert.Contains("5", Format.Ago(Ago(TimeSpan.FromMinutes(5))));
        }
        finally
        {
            Lang.Current = before;
        }
    }

    // GameModeManager says in English why a list can't be read; the page says it in its own language, with the plugin's name
    [Theory]
    [InlineData("CS2-SimpleAdmin isn't loaded.", "CS2-SimpleAdmin ist nicht geladen.")]
    [InlineData("Panel.Store is off in GameModeManager.json.", "Panel.Store ist in der GameModeManager.json ausgeschaltet.")]
    [InlineData("Checking the database.", "Die Datenbank wird geprüft.")]
    [InlineData("Something newer.", "Something newer.")]
    [InlineData(null, null)]
    public void AServersReasonIsTranslated(string? sent, string? expected)
    {
        string before = Lang.Current;
        Lang.Current = "de";
        try { Assert.Equal(expected, Format.ServerReason(sent)); }
        finally { Lang.Current = before; }
    }

    // K4-System's first rank, for a player without points, is "None"; other ranks stay as the server names them
    [Theory]
    [InlineData("None", "en", "Unranked")]
    [InlineData("none", "en", "Unranked")]
    [InlineData("None", "de", "Kein Rang")]
    [InlineData("Silver I", "de", "Silver I")]
    [InlineData(null, "en", "")]
    public void NoRankIsUnranked(string? name, string code, string expected)
    {
        string before = Lang.Current;
        Lang.Current = code;
        try { Assert.Equal(expected, Format.Rank(name)); }
        finally { Lang.Current = before; }
    }

    // ---------- Times in a plugin's list ----------

    // The moment sent with it, else the plugin's own time as UTC; no time ("Never") is none
    [Fact]
    public void APluginsTimeIsTheMomentItWas()
    {
        static DateTimeOffset? Moment(string? value, string? at = null) => Format.Moment(new Dictionary<string, string?> { ["created"] = value, ["created.at"] = at }, "created");
        var evening = new DateTimeOffset(2027, 3, 9, 23, 30, 0, TimeSpan.Zero);
        Assert.Equal(evening, Moment("2027-03-09 23:30"));
        Assert.Equal(evening.AddSeconds(5), Moment("2027-03-09 23:30:05"));
        Assert.Equal(evening, Moment("2027-03-10 08:30", evening.ToUnixTimeSeconds().ToString()));   // Sent with the server's own clock beside it
        Assert.Null(Moment("Never"));
        Assert.Null(Moment(""));
        Assert.Null(Moment(null, "0"));
        Assert.Equal(Format.Short(PanelTime.Local(evening).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)), Format.Short(evening));
    }

    // ---------- Bans and mutes: Ends, and the status as it is now ----------

    // Issued as SimpleAdmin writes it (UTC), a span before now
    private static string Issued(TimeSpan before) => (DateTime.UtcNow - before).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    // SimpleAdmin keeps a ban ACTIVE until it cleans up: once its end has passed, it reads Expired, and isn't in force
    [Fact]
    public void AnActiveBanWhoseEndHasPassedIsExpired()
    {
        var ended = new Dictionary<string, string?> { ["status"] = "ACTIVE", ["created"] = Issued(TimeSpan.FromHours(3)), ["length"] = "2 hours" };
        Assert.Equal("EXPIRED", Format.StatusNow(ended));
        Assert.False(Format.InForce(ended));
        Assert.StartsWith("Expired ", Format.Ends(ended["created"], ended["length"], ended["status"]));
        Assert.Matches(@"^\w{3} \d{1,2}$", Format.Ends(ended["created"], ended["length"], ended["status"], brief: true));
    }

    [Theory]
    [InlineData("ACTIVE", 1, "2 hours", "ACTIVE")]       // Still on
    [InlineData("ACTIVE", 900, "Permanent", "ACTIVE")]   // Never ends
    [InlineData("UNBANNED", 3, "2 hours", "UNBANNED")]   // Lifted: as it is
    [InlineData("EXPIRED", 3, "2 hours", "EXPIRED")]
    [InlineData("ACTIVE", 3, "soon", "ACTIVE")]          // A length it can't read: as it is
    public void OtherStatusesStayAsTheyAre(string status, int hoursAgo, string length, string now) =>
        Assert.Equal(now, Format.StatusNow(status, Issued(TimeSpan.FromHours(hoursAgo)), length));

    [Fact]
    public void BriefEndsSayHowLongIsLeft()
    {
        string created = Issued(TimeSpan.FromMinutes(30));
        Assert.Matches(@"^in 3 h", Format.Ends(created, "4 hours", "ACTIVE", brief: true));
        Assert.Matches(@"\(in 3 h", Format.Ends(created, "4 hours", "ACTIVE"));   // The pop-up: the date, then how long
        Assert.Equal("Never", Format.Ends(created, "Permanent", "ACTIVE", brief: true));
        Assert.Equal("", Format.Ends(created, "4 hours", "UNMUTED", brief: true));
    }

    [Theory]
    [InlineData("Permanent", "Permanent")]
    [InlineData("1 day", "1 day")]
    [InlineData("3 hours", "3 hours")]
    [InlineData("30 min", "30 minutes")]
    [InlineData("whenever", "whenever")]
    public void LengthsInWords(string length, string words) => Assert.Equal(words, Format.Length(length));
}
