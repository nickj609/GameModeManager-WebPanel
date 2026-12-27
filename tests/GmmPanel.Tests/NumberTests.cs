using GmmPanel.Data;
using GmmPanel.Pages;

namespace GmmPanel.Tests;

// Numbers in each language's marks (Lang.Num, Percent, Format.Bytes) and lengths of time in each language's plural forms
// (Format.Ago, In, Hours, Span)
public class NumberTests
{
    [Theory]
    [InlineData("en", 1234, "1,234")]
    [InlineData("de", 1234, "1.234")]
    [InlineData("nl", 1234567, "1.234.567")]
    [InlineData("pt-BR", 1234, "1.234")]
    [InlineData("tr", 1234, "1.234")]
    [InlineData("fr", 1234, "1\u202f234")]
    [InlineData("ru", 1234, "1\u00a0234")]
    [InlineData("uk", 1234, "1\u00a0234")]
    [InlineData("hu", 1234, "1\u00a0234")]
    [InlineData("lv", 1234, "1\u00a0234")]
    [InlineData("zh-Hans", 1234, "1,234")]
    [InlineData("es", 1234, "1234")]
    [InlineData("es", 12345, "12.345")]
    [InlineData("pl", 1234, "1234")]
    [InlineData("pl", 12345, "12\u00a0345")]
    [InlineData("pl", -1234, "-1234")]
    [InlineData("en", 12, "12")]
    public void Grouped(string code, long n, string text) => Assert.Equal(text, In(code, () => Lang.Num(n)));

    [Theory]
    [InlineData("en", 1234.5, "1,234.5")]
    [InlineData("de", 1234.5, "1.234,5")]
    [InlineData("fr", 1234.5, "1\u202f234,5")]
    [InlineData("es", 1234.5, "1234,5")]
    [InlineData("es", 12345.5, "12.345,5")]
    [InlineData("ru", 0.5, "0,5")]
    public void Decimals(string code, double n, string text) => Assert.Equal(text, In(code, () => Lang.Num(n, "#,0.#")));

    [Theory]
    [InlineData("en", 42.4, "42%")]
    [InlineData("en", 42.5, "43%")]
    [InlineData("de", 42, "42\u00a0%")]
    [InlineData("fr", 42, "42\u202f%")]
    [InlineData("ru", 42, "42\u00a0%")]
    [InlineData("tr", 42, "%42")]
    [InlineData("pl", 42, "42%")]
    public void Percents(string code, double share, string text) => Assert.Equal(text, In(code, () => Lang.Percent(share)));

    // K/D's two decimals through Lang.Numbers
    [Fact]
    public void Ratio()
    {
        Assert.Equal("1.25", In("en", () => 1.25.ToString("0.00", Lang.Numbers)));
        Assert.Equal("1,25", In("de", () => 1.25.ToString("0.00", Lang.Numbers)));
        Assert.Equal("1.25", In("xx", () => 1.25.ToString("0.00", Lang.Numbers)));
    }

    // The count in N is grouped too, and units are words of the language
    [Fact]
    public void CountsAndUnits()
    {
        Assert.Equal("1.234 Spieler", In("de", () => Lang.N(1234, "{0} player", "{0} players")));
        Assert.Equal("12\u00a0345 graczy", In("pl", () => Lang.N(12345, "{0} player", "{0} players")));
        Assert.Equal("2 KB", In("en", () => Format.Bytes(2048)));
        Assert.Equal("1 KB", In("en", () => Format.Bytes(10)));
        Assert.Equal("5,5 Mo", In("fr", () => Format.Bytes(5 * 1024 * 1024 + 512 * 1024)));
        Assert.Equal("5,5 МБ", In("ru", () => Format.Bytes(5 * 1024 * 1024 + 512 * 1024)));
        Assert.Equal("12 ms", In("en", () => Lang.F("{0} ms", 12)));
    }

    [Theory]
    [InlineData("en", 1, "1 minute ago")]
    [InlineData("en", 5, "5 minutes ago")]
    [InlineData("pl", 3, "3 minuty temu")]
    [InlineData("pl", 5, "5 minut temu")]
    [InlineData("pl", 22, "22 minuty temu")]
    [InlineData("ru", 1, "1 минуту назад")]
    [InlineData("ru", 21, "21 минуту назад")]
    [InlineData("ru", 3, "3 минуты назад")]
    [InlineData("ru", 11, "11 минут назад")]
    [InlineData("uk", 2, "2 хвилини тому")]
    [InlineData("lv", 10, "pirms 10 minūtēm")]
    [InlineData("lv", 21, "pirms 21 minūtes")]
    [InlineData("de", 1, "vor 1 Minute")]
    [InlineData("fr", 1, "il y a 1 minute")]
    public void MinutesAgo(string code, int minutes, string text) =>
        Assert.Equal(text, In(code, () => Format.Ago(DateTimeOffset.UtcNow.AddMinutes(-minutes).AddSeconds(-20))));

    [Theory]
    [InlineData("en", 3, "3 days ago")]
    [InlineData("ru", 5, "5 дней назад")]
    [InlineData("ru", 22, "22 дня назад")]
    [InlineData("uk", 21, "21 день тому")]
    [InlineData("pl", 2, "2 dni temu")]
    [InlineData("lv", 21, "pirms 21 dienas")]
    public void DaysAgo(string code, int days, string text) =>
        Assert.Equal(text, In(code, () => Format.Ago(PanelTime.FromLocal(Noon.AddDays(-days)), PanelTime.FromLocal(Noon))));

    private static readonly DateTime Noon = new(2026, 1, 26, 12, 0, 0);

    [Theory]
    [InlineData("en", 2, "in 2 hours")]
    [InlineData("pl", 3, "za 3 godziny")]
    [InlineData("pl", 5, "za 5 godzin")]
    [InlineData("ru", 1, "через 1 час")]
    [InlineData("uk", 4, "через 4 години")]
    public void HoursFromNow(string code, int hours, string text) =>
        Assert.Equal(text, In(code, () => Format.In(DateTimeOffset.UtcNow.AddHours(hours).AddMinutes(5))));

    [Theory]
    [InlineData("en", 59, "0 minutes")]
    [InlineData("en", 60, "1 minute")]
    [InlineData("en", 5 * 3600, "5 hours")]
    [InlineData("en", 3 * 86400 + 2 * 3600, "3 days 2 hours")]
    [InlineData("en", 3 * 86400, "3 days")]
    [InlineData("ru", 3 * 86400 + 2 * 3600, "3 дня 2 часа")]
    [InlineData("ru", 5 * 86400 + 21 * 3600, "5 дней 21 час")]
    [InlineData("pl", 2 * 86400 + 5 * 3600, "2 dni 5 godzin")]
    [InlineData("uk", 25 * 3600, "25 годин")]
    [InlineData("de", 30 * 60, "30 Minuten")]
    public void PlayTime(string code, long seconds, string text) => Assert.Equal(text, In(code, () => Format.Hours(seconds)));

    // The same in short units, for a phone's tiles
    [Theory]
    [InlineData("en", 45 * 60, "45 min")]
    [InlineData("en", 5 * 3600, "5 h")]
    [InlineData("en", 9 * 86400 + 23 * 3600, "9 d 23 h")]
    [InlineData("en", 3 * 86400, "3 d")]
    [InlineData("de", 9 * 86400 + 23 * 3600, "9 T. 23 Std.")]
    [InlineData("ru", 9 * 86400 + 23 * 3600, "9 д 23 ч")]
    public void PlayTimeShort(string code, long seconds, string text) => Assert.Equal(text, In(code, () => Format.HoursShort(seconds)));

    [Theory]
    [InlineData("en", 0, 0, 0, "under a minute")]
    [InlineData("en", 0, 0, 30, "30 minutes")]
    [InlineData("en", 0, 2, 5, "2 hours 5 minutes")]
    [InlineData("de", 0, 2, 5, "2 Stunden 5 Minuten")]
    [InlineData("ru", 1, 1, 0, "1 день 1 час")]
    [InlineData("pl", 0, 0, 24, "24 minuty")]
    [InlineData("uk", 2, 0, 0, "2 дні")]
    public void Spans(string code, int days, int hours, int minutes, string text) =>
        Assert.Equal(text, In(code, () => Format.Span(new TimeSpan(days, hours, minutes, 0))));

    // Recent maps' narrow row: units, so German's length and peak fit beside when it was played
    [Theory]
    [InlineData("en", 0, 0, 0, "<1 min")]
    [InlineData("en", 0, 0, 30, "30 min")]
    [InlineData("en", 0, 2, 0, "2 h")]
    [InlineData("de", 0, 1, 47, "1 Std. 47 Min.")]
    [InlineData("pl", 0, 1, 47, "1 godz. 47 min")]
    [InlineData("en", 1, 1, 5, "25 h")]
    [InlineData("en", 2, 1, 5, "2 d 1 h")]
    public void ShortSpans(string code, int days, int hours, int minutes, string text) =>
        Assert.Equal(text, In(code, () => Format.SpanShort(new TimeSpan(days, hours, minutes, 0))));

    // A server's answer kept for every visitor is worked out in English, and the request's language comes back after
    [Fact]
    public async Task EnglishWhileAwaited()
    {
        string before = Lang.Current;
        Lang.Current = "de";
        try
        {
            Assert.Equal("Done.", await Lang.English(async () => { await Task.Yield(); return Lang.T("Done."); }));
            Assert.Equal("de", Lang.Current);
            Assert.Equal("Erledigt.", Lang.T("Done."));
        }
        finally
        {
            Lang.Current = before;
        }
    }

    private static T In<T>(string code, Func<T> run)
    {
        string before = Lang.Current;
        Lang.Current = code;
        try { return run(); }
        finally { Lang.Current = before; }
    }
}
