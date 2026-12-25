using System.Reflection;
using System.Text.Json;

namespace GmmPanel.Data;

// The panel's languages: GameModeManager's 13. Each lang/<code>.json maps the English text to its translation, so a missing
// line shows in English instead of breaking. The request's language (the gmm.lang cookie, else the site's default, else the
// browser's own, else English) is set once per request by Program.cs; pages and Format then just call T("...") or F("... {0}", n).
// Every page is translated, staff tools too.
public static class Lang
{
    public const string Cookie = "gmm.lang";

    // Code, and the language's own name for the picker
    public static readonly (string Code, string Name)[] Languages =
    {
        ("en", "English"), ("de", "Deutsch"), ("es", "Español"), ("fr", "Français"), ("hu", "Magyar"), ("lv", "Latviešu"),
        ("nl", "Nederlands"), ("pl", "Polski"), ("pt-BR", "Português (Brasil)"), ("ru", "Русский"), ("tr", "Türkçe"),
        ("uk", "Українська"), ("zh-Hans", "简体中文")
    };

    private static readonly Dictionary<string, Dictionary<string, string>> Texts = Load();
    private static readonly AsyncLocal<string?> CurrentCode = new();

    public static string Current
    {
        get => CurrentCode.Value ?? "en";
        set => CurrentCode.Value = value;
    }

    // Text built in English whatever the request's language, for what's stored for everyone, such as the audit's lines
    public static string English(Func<string> text)
    {
        string? code = CurrentCode.Value;
        CurrentCode.Value = "en";
        try
        {
            return text();
        }
        finally
        {
            CurrentCode.Value = code;
        }
    }

    // Text in a language ("" or null, or one the panel doesn't have: the request's own), as what the whole site reads
    public static string In(string? code, Func<string> text)
    {
        if (string.IsNullOrEmpty(code) || !Languages.Any(l => l.Code == code))
            return text();
        string? before = CurrentCode.Value;
        CurrentCode.Value = code;
        try
        {
            return text();
        }
        finally
        {
            CurrentCode.Value = before;
        }
    }

    // English for work that's awaited, as a server's answer kept for every visitor (PublicData): the page translates it
    public static async Task<T> English<T>(Func<Task<T>> work)
    {
        string? code = CurrentCode.Value;
        CurrentCode.Value = "en";
        try
        {
            return await work();
        }
        finally
        {
            CurrentCode.Value = code;
        }
    }

    // The text in the request's language
    public static string T(string english) =>
        Current != "en" && Texts.TryGetValue(Current, out var texts) && texts.TryGetValue(english, out string? text) && text.Length > 0 ? text : english;

    // An English word with two uses that other languages say differently: T("Open", "state") is a ticket's state (German
    // "Offen"), T("Open") the verb ("Öffnen"). Its key is "Open|state"; without one it's translated as the word alone
    public static string T(string english, string use) =>
        Current != "en" && Texts.TryGetValue(Current, out var texts) && texts.TryGetValue(english + Plurals.Mark + use, out string? text) && text.Length > 0 ? text : T(english);

    // A translated sentence with code in it: Code(T("Replace its {0} block."), "Panel") puts each value in <code>, the rest encoded
    public static Microsoft.AspNetCore.Html.HtmlString Code(string translated, params string[] code) =>
        Fill(translated, code.Select(c => $"<code>{System.Net.WebUtility.HtmlEncode(c)}</code>").ToArray());

    // The same with links: Link(T("The panel admins are in {0}."), ("/site#admins", T("Site settings"))). The sentence is one
    // text, so each language puts the link where its own word order has it; pieces around a link can't do that
    public static Microsoft.AspNetCore.Html.HtmlString Link(string translated, params (string Href, string Text)[] links) =>
        Fill(translated, links.Select(l => $"<a href=\"{System.Net.WebUtility.HtmlEncode(l.Href)}\">{System.Net.WebUtility.HtmlEncode(l.Text)}</a>").ToArray());

    // And with a name in bold: Bold(T("Accepted by {0}"), "Alex")
    public static Microsoft.AspNetCore.Html.HtmlString Bold(string translated, params string[] names) =>
        Fill(translated, names.Select(n => $"<b>{System.Net.WebUtility.HtmlEncode(n)}</b>").ToArray());

    // The sentence encoded, with each {0} {1} as the markup given for it. Read once from left to right, so a value that has
    // "{1}" in it stays as it is
    private static Microsoft.AspNetCore.Html.HtmlString Fill(string translated, string[] html) =>
        new(System.Text.RegularExpressions.Regex.Replace(System.Net.WebUtility.HtmlEncode(translated), @"\{(\d)\}",
            hole => hole.Groups[1].Value[0] - '0' is var i && i < html.Length ? html[i] : hole.Value));

    // With values: F("{0} playing now", 5)
    public static string F(string english, params object?[] values)
    {
        try
        {
            return string.Format(T(english), values);
        }
        catch (FormatException)
        {
            return string.Format(english, values);   // A translation with broken placeholders: English
        }
    }

    // panel.js's text (ScriptTexts.cs), for the page's meta name="i18n": only what this language translates, and the plurals'
    // own forms ("minutes|few"), which panel.js's tn() picks as N does
    // As they are, not as \u0416 (six letters for one, in every page). Razor encodes it for the attribute it goes in
    private static readonly System.Text.Json.JsonSerializerOptions AsItIs = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All) };
    public static string ScriptJson() => System.Text.Json.JsonSerializer.Serialize(Script(), AsItIs);

    public static Dictionary<string, string> Script()
    {
        var script = new Dictionary<string, string>();
        foreach (string s in ScriptTexts.Texts.Concat(ScriptTexts.Plurals.SelectMany(p => new[] { p.One, p.Many })))
            if (T(s) is var text && text != s)
                script[s] = text;
        if (Texts.TryGetValue(Current, out var texts))
            foreach (var (_, many) in ScriptTexts.Plurals)
                foreach (string category in Plurals.Allowed(Current))
                    if (texts.TryGetValue(many + Plurals.Mark + category, out string? form) && form.Length > 0)
                        script[many + Plurals.Mark + category] = form;
        return script;
    }

    // A date and time in the request's language's own order (the build is culture-invariant, so the patterns are here):
    // 2026-11-13 21:05 in English, 13.11.2026 21:05 in German ..., in the panel's time zone (PanelTime) unless utc
    public static string Date(DateTimeOffset at, bool seconds, bool utc = false)
    {
        string time = seconds ? "HH:mm:ss" : "HH:mm";
        string pattern = Current switch
        {
            "de" or "pl" or "ru" or "uk" or "lv" or "tr" => "dd.MM.yyyy",
            "fr" or "es" or "pt-BR" => "dd/MM/yyyy",
            "nl" => "dd-MM-yyyy",
            "hu" => "yyyy. MM. dd.",
            "zh-Hans" => "yyyy/MM/dd",
            _ => "yyyy-MM-dd"
        };
        return (utc ? at.ToUniversalTime() : PanelTime.Local(at)).ToString($"{pattern} {time}", System.Globalization.CultureInfo.InvariantCulture);
    }

    // Each language's number marks, as CLDR has them (the build is culture-invariant, so they're here): the thousands
    // separator, the decimal mark, and where the percent sign goes. Spanish and Polish leave four digits ungrouped (CLDR's
    // minimum grouping): 1234 but 12 345. French groups with a narrow no-break space, the others' spaces don't break either
    private static readonly Dictionary<string, (string Group, string Decimal, string Percent, bool GroupFour)> Marks = new()
    {
        ["en"] = (",", ".", "{0}%", true), ["de"] = (".", ",", "{0}\u00a0%", true), ["es"] = (".", ",", "{0}\u00a0%", false),
        ["fr"] = ("\u202f", ",", "{0}\u202f%", true), ["hu"] = ("\u00a0", ",", "{0}%", true), ["lv"] = ("\u00a0", ",", "{0}%", true),
        ["nl"] = (".", ",", "{0}%", true), ["pl"] = ("\u00a0", ",", "{0}%", false), ["pt-BR"] = (".", ",", "{0}%", true),
        ["ru"] = ("\u00a0", ",", "{0}\u00a0%", true), ["tr"] = (".", ",", "%{0}", true), ["uk"] = ("\u00a0", ",", "{0}%", true),
        ["zh-Hans"] = (",", ".", "{0}%", true)
    };

    private static readonly Dictionary<string, System.Globalization.NumberFormatInfo> Formats = Marks.ToDictionary(m => m.Key, m =>
    {
        var format = (System.Globalization.NumberFormatInfo)System.Globalization.NumberFormatInfo.InvariantInfo.Clone();
        format.NumberGroupSeparator = m.Value.Group;
        format.NumberDecimalSeparator = m.Value.Decimal;
        return System.Globalization.NumberFormatInfo.ReadOnly(format);
    });

    // The request's language's marks, for ToString: x.ToString("0.00", Lang.Numbers) is 1.25 in English, 1,25 in German
    public static System.Globalization.NumberFormatInfo Numbers => Formats.GetValueOrDefault(Current) ?? Formats["en"];

    // A whole number grouped as the language writes it: 12,345 in English, 12.345 in German, 12 345 in French and Russian
    public static string Num(long n) => !Marks.GetValueOrDefault(Current, Marks["en"]).GroupFour && n is > -10000 and < 10000
        ? n.ToString("0", Numbers)
        : n.ToString("N0", Numbers);

    // A number with a format of its own: Num(12.5, "0.#") is 12.5 in English, 12,5 in German; a grouped one ("#,0.#") keeps
    // four digits whole where the language does (Spanish 1234,5)
    public static string Num(double n, string format) => n.ToString(
        !Marks.GetValueOrDefault(Current, Marks["en"]).GroupFour && Math.Abs(n) < 10000 ? format.Replace("#,0", "0") : format, Numbers);

    // A share of 100, whole, with the sign where the language puts it: 42% in English, 42 % in German, %42 in Turkish
    public static string Percent(double percent) => Marks.GetValueOrDefault(Current, Marks["en"]).Percent.Replace("{0}", Math.Round(percent, MidpointRounding.AwayFromZero).ToString("0", Numbers));

    // A count with its words: N(1, "{0} new player", "{0} new players"). Each language takes the form its grammar needs for the
    // count (Plurals.cs): Polish "2 nowi gracze" but "5 nowych graczy", Russian "21 новый игрок". {0} is the count, grouped as
    // the language writes numbers (Num); more values are {1} ...: N(2, "{0} server runs {1}", "{0} servers run {1}", version)
    public static string N(long count, string one, string many, params object?[] more)
    {
        object?[] values = [Num(count), .. more];
        try
        {
            return string.Format(Form(count, one, many), values);
        }
        catch (FormatException)
        {
            return string.Format(count == 1 ? one : many, values);   // A translation with broken placeholders: English
        }
    }

    // The words N fills in: the one-form's translation, else the plural's own form for the count's category when the
    // language has one ("{0} new players|few"), else the plural's translation
    internal static string Form(long count, string one, string many)
    {
        string category = Plurals.Category(Current, count);
        if (category == "one")
            return T(one);
        if (category != "other" && Texts.TryGetValue(Current, out var texts) && texts.TryGetValue(many + Plurals.Mark + category, out string? form) && form.Length > 0)
            return form;
        return T(many);
    }

    // The person's own pick (the cookie), else the site's default (Site settings), else the browser's best match, else English
    public static string Pick(string? cookie, string? siteDefault, string? acceptLanguage)
    {
        if (cookie != null && Languages.Any(l => l.Code == cookie))
            return cookie;
        if (!string.IsNullOrEmpty(siteDefault) && Languages.Any(l => l.Code == siteDefault))
            return siteDefault;
        foreach (string part in (acceptLanguage ?? "").Split(','))
        {
            string tag = part.Split(';')[0].Trim();
            if (tag.Length == 0)
                continue;
            if (Languages.FirstOrDefault(l => l.Code.Equals(tag, StringComparison.OrdinalIgnoreCase)).Code is string exact)
                return exact;
            string primary = tag.Split('-')[0].ToLowerInvariant();
            if (primary == "zh")
                return "zh-Hans";
            if (primary == "pt")
                return "pt-BR";
            if (Languages.FirstOrDefault(l => l.Code == primary).Code is string near)
                return near;
        }
        return "en";
    }

    // Embedded lang/<code>.json (the single-file exe carries them)
    private static Dictionary<string, Dictionary<string, string>> Load()
    {
        var all = new Dictionary<string, Dictionary<string, string>>();
        Assembly assembly = typeof(Lang).Assembly;
        foreach (var (code, _) in Languages)
        {
            using Stream? stream = assembly.GetManifestResourceStream($"lang.{code}.json");
            if (stream == null)
                continue;
            all[code] = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new();
        }
        return all;
    }
}
