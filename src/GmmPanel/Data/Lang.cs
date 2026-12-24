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

    // The text in the request's language
    public static string T(string english) =>
        Current != "en" && Texts.TryGetValue(Current, out var texts) && texts.TryGetValue(english, out string? text) && text.Length > 0 ? text : english;

    // A translated sentence with code in it: Code(T("Replace its {0} block."), "Panel") puts each value in <code>, the rest encoded
    public static Microsoft.AspNetCore.Html.HtmlString Code(string translated, params string[] code)
    {
        string html = System.Net.WebUtility.HtmlEncode(translated);
        for (int i = 0; i < code.Length; i++)
            html = html.Replace("{" + i + "}", "<code>" + System.Net.WebUtility.HtmlEncode(code[i]) + "</code>");
        return new Microsoft.AspNetCore.Html.HtmlString(html);
    }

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

    // A count with its words: N(1, "{0} new player", "{0} new players"). Each language takes the form its grammar needs for the
    // count (Plurals.cs): Polish "2 nowi gracze" but "5 nowych graczy", Russian "21 новый игрок". {0} is the count, more
    // values are {1} ...: N(2, "{0} server runs {1}", "{0} servers run {1}", version)
    public static string N(long count, string one, string many, params object?[] more)
    {
        object?[] values = [count.ToString("N0"), .. more];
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
