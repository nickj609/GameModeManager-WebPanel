using GmmPanel.Data;
using GmmPanel.Pages;

namespace GmmPanel.Tests;

// Format.Ago ("5 min ago") and Format.In ("in 5 min"): which form each length gets, and the number in it. The words
// themselves are the lang files' (LangTool checks those), so the counted forms are matched by their number and unit only.
public class FormatTests
{
    private static DateTimeOffset Ago(TimeSpan span) => DateTimeOffset.UtcNow - span;
    private static DateTimeOffset From(TimeSpan span) => DateTimeOffset.UtcNow + span;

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
    [InlineData(3 * 86400, @"^3 d")]
    [InlineData(29 * 86400 + 3600, @"^29 d")]
    public void CountsInTheLargestWholeUnit(int seconds, string start)
    {
        string text = Format.Ago(Ago(TimeSpan.FromSeconds(seconds)));
        Assert.Matches(start, text);
        Assert.EndsWith("ago", text);
    }

    [Theory]
    [InlineData(24)]
    [InlineData(47)]
    public void YesterdayForADayAgo(int hours) => Assert.Equal("yesterday", Format.Ago(Ago(TimeSpan.FromHours(hours))));

    // A month or more: the date, not "45 days ago"
    [Fact]
    public void TheDateAfterAMonth()
    {
        DateTimeOffset at = Ago(TimeSpan.FromDays(45));
        string text = Format.Ago(at);
        Assert.DoesNotContain("ago", text);
        Assert.Equal(Lang.Date(at, seconds: false), text);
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
    [InlineData(3 * 86400 + 60, @"^in 3 d")]
    public void InTheLargestUnit(int seconds, string start) => Assert.Matches(start, Format.In(From(TimeSpan.FromSeconds(seconds))));

    [Fact]
    public void TomorrowForADayAhead() => Assert.Equal("tomorrow", Format.In(From(TimeSpan.FromHours(30))));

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
            Assert.Equal(Lang.T("tomorrow"), Format.In(From(TimeSpan.FromHours(30))));
            Assert.Contains("5", Format.Ago(Ago(TimeSpan.FromMinutes(5))));
        }
        finally
        {
            Lang.Current = before;
        }
    }
}
