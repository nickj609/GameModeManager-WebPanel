namespace GmmPanel.Data;

// Which plural form a count takes in each of the panel's languages: CLDR's rules for whole numbers
// (unicode.org/cldr/charts/latest/supplemental/language_plural_rules.html). Lang.N and panel.js pick the form with them, and
// LangTool links this file so its check asks each language for the forms it needs.
//
// A plural's forms in lang/<code>.json: the English one-form's translation is "one", the plural's is "other" and stands in
// for any category without its own key, and "<English plural>|<category>" keys hold the rest:
//   "{0} new players": "{0} nowych graczy",  "{0} new players|few": "{0} nowi gracze"   (Polish: 5 and 2)
public static class Plurals
{
    public const char Mark = '|';

    // The category for a count: one, few, many, zero or other
    public static string Category(string code, long n)
    {
        long i = Math.Abs(n), last = i % 10, lastTwo = i % 100;
        return code switch
        {
            "pl" => i == 1 ? "one" : last is >= 2 and <= 4 && lastTwo is < 12 or > 14 ? "few" : "many",
            "ru" or "uk" => last == 1 && lastTwo != 11 ? "one" : last is >= 2 and <= 4 && lastTwo is < 12 or > 14 ? "few" : "many",
            "lv" => last == 0 || lastTwo is >= 11 and <= 19 ? "zero" : last == 1 && lastTwo != 11 ? "one" : "other",
            "fr" or "pt-BR" => i is 0 or 1 ? "one" : i % 1000000 == 0 ? "many" : "other",
            "es" => i == 1 ? "one" : i != 0 && i % 1000000 == 0 ? "many" : "other",
            "zh-Hans" => "other",
            _ => i == 1 ? "one" : "other"   // en, de, hu, nl, tr
        };
    }

    // The categories a language needs its own key for, besides the one-form and the plural: Polish, Russian and Ukrainian
    // translate the plural in their "many" form (5 graczy) and add "few" (2 gracze); Latvian adds "zero" (10 spēlētāju).
    // French, Spanish and Portuguese have a "many" only for whole millions, which the plural covers
    public static string[] Needed(string code) => code switch
    {
        "pl" or "ru" or "uk" => new[] { "few" },
        "lv" => new[] { "zero" },
        _ => Array.Empty<string>()
    };

    // Every category a language can have a key for (Needed, and "many" where it isn't the plural's own)
    public static string[] Allowed(string code) => code switch
    {
        "pl" or "ru" or "uk" => new[] { "few", "many" },
        "lv" => new[] { "zero" },
        "fr" or "es" or "pt-BR" => new[] { "many" },
        _ => Array.Empty<string>()
    };

    // The English a key stands for. A word with a use of its own (Lang.T) ends in "|" and that use: "Open|state" is "Open".
    // A "|" with a space before it is part of the text, as in the samples the owner's hints show ("Perk | explanation")
    public static string English(string key)
    {
        int at = key.LastIndexOf(Mark);
        return at > 0 && at < key.Length - 1 && !char.IsWhiteSpace(key[at - 1]) && !char.IsWhiteSpace(key[at + 1]) ? key[..at] : key;
    }

    // "{0} new players|few" -> ("{0} new players", "few"); null for a key that isn't a plural form
    public static (string Plural, string Category)? Form(string key)
    {
        int at = key.LastIndexOf(Mark);
        return at > 0 && key[(at + 1)..] is "zero" or "one" or "two" or "few" or "many" or "other" ? (key[..at], key[(at + 1)..]) : null;
    }
}
