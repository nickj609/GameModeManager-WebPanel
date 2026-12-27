using System.Text.Json;
using System.Text.RegularExpressions;
using GmmPanel.Data;
using Microsoft.Extensions.FileProviders;

namespace GmmPanel.Tests;

// Plurals (Data/Plurals.cs, Lang.N) and panel.js's texts (Data/ScriptTexts.cs)
public class LangTests
{
    [Theory]
    [InlineData("pl", 0, "many")]
    [InlineData("pl", 1, "one")]
    [InlineData("pl", 2, "few")]
    [InlineData("pl", 4, "few")]
    [InlineData("pl", 5, "many")]
    [InlineData("pl", 12, "many")]
    [InlineData("pl", 21, "many")]
    [InlineData("pl", 22, "few")]
    [InlineData("pl", 25, "many")]
    [InlineData("pl", 112, "many")]
    [InlineData("ru", 1, "one")]
    [InlineData("ru", 2, "few")]
    [InlineData("ru", 5, "many")]
    [InlineData("ru", 11, "many")]
    [InlineData("ru", 21, "one")]
    [InlineData("ru", 111, "many")]
    [InlineData("uk", 21, "one")]
    [InlineData("uk", 23, "few")]
    [InlineData("uk", 13, "many")]
    [InlineData("lv", 0, "zero")]
    [InlineData("lv", 1, "one")]
    [InlineData("lv", 2, "other")]
    [InlineData("lv", 10, "zero")]
    [InlineData("lv", 11, "zero")]
    [InlineData("lv", 21, "one")]
    [InlineData("fr", 0, "one")]
    [InlineData("fr", 2, "other")]
    [InlineData("fr", 1000000, "many")]
    [InlineData("pt-BR", 0, "one")]
    [InlineData("es", 0, "other")]
    [InlineData("es", 1000000, "many")]
    [InlineData("en", 0, "other")]
    [InlineData("en", 1, "one")]
    [InlineData("de", 21, "other")]
    [InlineData("zh-Hans", 1, "other")]
    public void Category(string code, long n, string category) => Assert.Equal(category, Plurals.Category(code, n));

    [Theory]
    [InlineData(1, "1 nowy gracz")]
    [InlineData(2, "2 nowi gracze")]
    [InlineData(5, "5 nowych graczy")]
    [InlineData(12, "12 nowych graczy")]
    [InlineData(22, "22 nowi gracze")]
    [InlineData(25, "25 nowych graczy")]
    public void PolishNewPlayers(long n, string expected) => Assert.Equal(expected, In("pl", () => Lang.N(n, "{0} new player", "{0} new players")));

    [Theory]
    [InlineData("ru", 21, "21 новый игрок")]
    [InlineData("ru", 3, "3 новых игрока")]
    [InlineData("ru", 11, "11 новых игроков")]
    [InlineData("lv", 10, "10 jaunu spēlētāju")]
    [InlineData("lv", 21, "21 jauns spēlētājs")]
    [InlineData("lv", 2, "2 jauni spēlētāji")]
    [InlineData("en", 1, "1 new player")]
    [InlineData("en", 0, "0 new players")]
    public void NewPlayers(string code, long n, string expected) => Assert.Equal(expected, In(code, () => Lang.N(n, "{0} new player", "{0} new players")));

    // More values after the count ({1} ...), in each form
    [Fact]
    public void MoreValues()
    {
        const string One = "{0} server runs an older GameModeManager than this panel expects ({1}). See below.";
        const string Many = "{0} servers run an older GameModeManager than this panel expects ({1}). See below.";
        Assert.Equal("2 servers run an older GameModeManager than this panel expects (2.5.0). See below.", In("en", () => Lang.N(2, One, Many, "2.5.0")));
        Assert.StartsWith("3 serwery mają", In("pl", () => Lang.N(3, One, Many, "2.5.0")));
        Assert.Contains("(2.5.0)", In("pl", () => Lang.N(3, One, Many, "2.5.0")));
    }

    // A sentence with a link or a bold name in it is one text: each language puts it where its own word order has it, and
    // what's put in can't be read as markup or as another placeholder
    [Fact]
    public void LinksAndBoldInASentence()
    {
        Assert.Equal("""Panel admins and servers are in <a href="/site#admins">Site settings</a>.""",
            In("en", () => Lang.Link(Lang.T("Panel admins and servers are in {0}."), ("/site#admins", Lang.T("Site settings")))).Value);
        Assert.EndsWith("""<a href="/site#admins">Site ayarları</a> bölümünde.""",
            In("tr", () => Lang.Link(Lang.T("Panel adminleri ve sunucular {0} bölümünde."), ("/site#admins", "Site ayarları"))).Value?.Replace("&#305;", "ı").Replace("&#246;", "ö").Replace("&#252;", "ü"));
        Assert.Equal("Closed by <b>&lt;i&gt;{1}</b>", In("en", () => Lang.Bold(Lang.T("Closed by {0}"), "<i>{1}", "x")).Value);
        Assert.Equal("a <code>{1}</code> b <code>c</code> {2}", Lang.Code("a {0} b {1} {2}", "{1}", "c").Value);
    }

    // One player and more read right with the same words
    [Theory]
    [InlineData("de", "1 im Spiel")]
    [InlineData("nl", "1 in het spel")]
    [InlineData("pl", "1 w grze")]
    public void OnePlayingNow(string code, string expected) => Assert.Equal(expected, In(code, () => Lang.F("{0} playing now", 1)));

    // "Playing" beside a count of players isn't the column that says which server someone's on
    [Fact]
    public void PlayingAsACount()
    {
        Assert.Equal("Playing", In("en", () => Lang.T("Playing", "count")));
        Assert.Equal("Im Spiel", In("de", () => Lang.T("Playing", "count")));
        Assert.Equal("Spielt auf", In("de", () => Lang.T("Playing")));
    }

    // A word with a use of its own: the next map and the next run aren't the next page, and a button's OK isn't a status
    [Theory]
    [InlineData("de", "Next", null, "Weiter")]
    [InlineData("de", "Next", "map", "Als Nächstes")]
    [InlineData("pt-BR", "Next", "map", "Próximo")]
    [InlineData("zh-Hans", "Next", null, "下一页")]
    [InlineData("zh-Hans", "Next", "run", "下次运行")]
    [InlineData("zh-Hans", "OK", null, "确定")]
    [InlineData("zh-Hans", "OK", "status", "正常")]
    [InlineData("en", "OK", "status", "OK")]
    public void AWordByItsUse(string code, string english, string? use, string expected) =>
        Assert.Equal(expected, In(code, () => use == null ? Lang.T(english) : Lang.T(english, use)));

    // en.json says what each key says, without the use after its "|". A "|" that belongs to the text has a space before it
    [Fact]
    public void EnglishIsItsKey()
    {
        Assert.Equal("Open", Plurals.English("Open|state"));
        Assert.Equal("Perk | explanation", Plurals.English("Perk | explanation"));
        Assert.Equal("## Tier 1 | $5\nChat tag", Plurals.English("## Tier 1 | $5\nChat tag"));
        Assert.All(Read("en"), text => Assert.Equal(Plurals.English(text.Key), text.Value));
    }

    // Text no file has stays English, in English's form
    [Fact]
    public void Untranslated()
    {
        Assert.Equal("2 widgets", In("pl", () => Lang.N(2, "{0} widget", "{0} widgets")));
        Assert.Equal("21 widget", In("ru", () => Lang.N(21, "{0} widget", "{0} widgets")));
    }

    // A mission's reward (Missions page): Polish 2 kredyty, 5 kredytów
    [Theory]
    [InlineData(1, "+1 kredyt")]
    [InlineData(3, "+3 kredyty")]
    [InlineData(5, "+5 kredytów")]
    [InlineData(22, "+22 kredyty")]
    [InlineData(25, "+25 kredytów")]
    public void PolishCredits(long n, string expected) => Assert.Equal(expected, In("pl", () => Lang.N(n, "+{0} credit", "+{0} credits")));

    // A refusal names its field in the page's language, through the hand-added labels
    [Fact]
    public void FieldProblems()
    {
        Assert.Equal("Der Hostname darf nicht leer sein.", In("de", () => GmmPanel.Commands.CommandCatalog.TextProblem("", 64, "The hostname", allowEmpty: false)));
        Assert.Equal("Pole „Powód” może mieć do 3 znaków.", In("pl", () => GmmPanel.Commands.CommandCatalog.TextProblem("abcd", 3, "The reason", allowEmpty: true)));
        Assert.Equal("Поле «Причина» может быть до 21 символа.", In("ru", () => GmmPanel.Commands.CommandCatalog.TextProblem(new string('x', 22), 21, "The reason", allowEmpty: true)));
        Assert.Equal("The name can't be empty.", In("en", () => GmmPanel.Commands.CommandCatalog.TextProblem(" ", 64, "The name", allowEmpty: false)));
    }

    // A task's schedule in the page's language, Monday first; the audit's copy stays English (Lang.English)
    [Fact]
    public void Schedule()
    {
        var job = new Jobs.Job { When = "daily", Time = "20:00", Days = new() { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Wednesday } };
        Assert.Equal("Mo, Mi, So um 20:00", In("de", () => Jobs.Schedule(job)));
        Assert.Equal("Mon, Wed, Sun at 20:00", In("de", () => Lang.English(() => Jobs.Schedule(job))));
        Assert.Equal("de", In("de", () => { Lang.English(() => ""); return Lang.Current; }));
        Assert.Equal("Every 2 h", Jobs.Schedule(new Jobs.Job { When = "every", Every = 120 }));
    }

    // panel.js gets the forms too, under "<plural>|<category>"
    [Fact]
    public void ScriptHasForms()
    {
        var polish = In("pl", Lang.Script);
        Assert.Equal("minut", polish["minutes"]);
        Assert.Equal("minuty", polish["minutes|few"]);
        Assert.Equal("minūšu", In("lv", Lang.Script)["minutes|zero"]);
        Assert.Empty(In("en", Lang.Script));
    }

    // Every t("...") and tn(n, "...", "...") in panel.js and staff.js is listed in ScriptTexts.cs, or it shows in English
    [Fact]
    public void ScriptTextsListed()
    {
        var files = new ManifestEmbeddedFileProvider(typeof(Lang).Assembly, "wwwroot");
        string script = string.Concat(new[] { "js/panel.js", "js/staff.js" }.Select(path =>
        {
            using var reader = new StreamReader(files.GetFileInfo(path).CreateReadStream());
            return reader.ReadToEnd() + "\n";
        }));
        var listed = ScriptTexts.Texts.Concat(ScriptTexts.Plurals.SelectMany(p => new[] { p.One, p.Many })).ToHashSet();
        var texts = Regex.Matches(script, @"(?<![A-Za-z0-9_$.])t\(""((?:[^""\\]|\\.)*)""\)").Select(m => m.Groups[1].Value).ToList();
        var plurals = Regex.Matches(script, @"\btn\([^,()]+,\s*""((?:[^""\\]|\\.)*)"",\s*""((?:[^""\\]|\\.)*)""\)").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        Assert.NotEmpty(texts);
        Assert.NotEmpty(plurals);
        Assert.All(texts, text => Assert.Contains(text, listed));
        Assert.All(plurals, plural => Assert.Contains(plural, ScriptTexts.Plurals));
    }

    // A plural with its own forms anywhere has them in every language that needs them (Polish few, Latvian zero ...)
    [Fact]
    public void FormsComplete()
    {
        var files = Lang.Languages.ToDictionary(l => l.Code, l => Read(l.Code));
        var plurals = files.Values.SelectMany(f => f.Keys).Select(Plurals.Form).OfType<(string Plural, string Category)>().Select(f => f.Plural)
            .Concat(ScriptTexts.Plurals.Select(p => p.Many)).ToHashSet();
        var missing = from code in files.Keys
                      from plural in plurals
                      from category in Plurals.Needed(code)
                      where !files[code].ContainsKey(plural + Plurals.Mark + category)
                      select $"{code}: {plural}|{category}";
        Assert.Empty(missing);
        Assert.All(plurals, plural => Assert.True(files["en"].ContainsKey(plural), plural));
    }

    private static T In<T>(string code, Func<T> run)
    {
        string before = Lang.Current;
        Lang.Current = code;
        try { return run(); }
        finally { Lang.Current = before; }
    }

    private static Dictionary<string, string> Read(string code)
    {
        using Stream stream = typeof(Lang).Assembly.GetManifestResourceStream($"lang.{code}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }
}
