using System.Text.RegularExpressions;

// How each language speaks, as docs/wiki/Languages.md has it for translators: one form of address (German du, Russian вы ...),
// one word for each thing, and its own quotation marks. A word list, not a grammar: it finds the words that are wrong
// whatever is around them, so check only warns, and a clean run doesn't prove a text is right
internal static class Words
{
    private const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // Words of the other form of address, and the form the panel uses. Dutch's u is also an hour ("24 u"), and German's Sie and Ihr also start a sentence as "they"
    // and "their", so only one inside a sentence counts
    private static readonly Dictionary<string, (string Use, Regex Not)> Address = new()
    {
        ["de"] = ("du", new(@"(?<![.?!]\s*|^|\n)\b(Sie|Ihnen|Ihr(e[mnrs]?)?)\b")),
        ["es"] = ("tú", new(@"\bustede?s?\b", Any)),
        ["fr"] = ("vous", new(@"\b(tu|toi|ton|ta|tes)\b", Any)),
        ["hu"] = ("te", new(@"\bÖn(ök)?(nek|t|é|nél|höz|től|ről)?\b")),
        ["lv"] = ("tu", new(@"\b(jūs|jūsu|jums|lūdzu)\b", Any)),
        ["nl"] = ("je", new(@"(?<![\d}]\s*)\bu\b|\buw\b", Any)),
        ["pl"] = ("ty", new(@"\b(Pana?|Panu|Pani|Panią|Państw[oau])\b")),
        ["pt-BR"] = ("você", new(@"\b(tu|teus?|tuas?|contigo)\b", Any)),
        ["ru"] = ("вы", new(@"\b(ты|тебя|тебе|тобой|тво(й|я|ё|е|и|его|ей|ему|ю|их|им|ими))\b", Any)),
        ["tr"] = ("sen", new(@"\b(siz|sizi|size|sizin|sizden|sizde|lütfen|\w+[ıiuü]n[ıiuü]z|seçin|girin|yazın|deneyin|ekleyin|tıklayın|açın|kapatın|başlatın|kullanın|bakın|yapın)\b", Any)),
        ["uk"] = ("ви", new(@"\b(ти|тебе|тобі|тобою|тв(ій|оя|оє|ої|ого|оєї|оєму|ою|оїх|оїм|оїми))\b", Any)),
        ["zh-Hans"] = ("你", new("您"))
    };

    // The people who run the servers: in a text about staff, not the word for a team in the game (CT or T)
    private static readonly Dictionary<string, (string Use, Regex Not)> Staff = new()
    {
        ["de"] = ("Serverteam", new(@"\bTeams?\b")),
        ["es"] = ("staff", new(@"\bequipo\b", Any)),
        ["fr"] = ("staff", new(@"\béquipe\b", Any)),
        ["hu"] = ("stáb", new(@"csapat|személyzet", Any)),
        ["lv"] = ("administrācija", new(@"\bkomand", Any)),
        ["nl"] = ("staf", new(@"\b(team|staff|personeel)\b", Any)),
        ["pl"] = ("ekipa", new(@"drużyn|zespół|zespoł|personel", Any)),
        ["pt-BR"] = ("equipe", new(@"\b(time|staff)\b", Any)),
        ["ru"] = ("администрация", new(@"команд", Any)),
        ["tr"] = ("ekip", new(@"takım|personel", Any)),
        ["uk"] = ("адміністрація", new(@"команд", Any)),
        ["zh-Hans"] = ("管理团队", new(@"(?<!管理)团队|管理人员|工作人员"))
    };

    // Second words for one thing, wrong in every text
    private static readonly (string Code, string Use, Regex Not)[] Second =
    {
        ("de", "anmelden", new(@"\b(ein|aus)(ge)?logg", Any)), ("de", "Karte", new(@"\bMaps?\b")),
        ("es", "reporte", new(@"\bdenunci", Any)), ("es", "baneo", new(@"\b(prohibici|vetad)", Any)),
        ("fr", "signalement", new(@"\brapports?\b", Any)), ("fr", "ban", new(@"\bbannissement", Any)),
        ("hu", "pálya", new(@"(?<!világ)térkép", Any)),
        ("lv", "administrācija", new(@"personāl", Any)), ("lv", "spams", new(@"surogāt", Any)), ("lv", "tiesības", new(@"karodziņ", Any)), ("lv", "baneris", new(@"reklāmkarog", Any)), ("lv", "ādiņa", new(@"\bskin", Any)),
        ("nl", "commando", new(@"\bopdracht", Any)), ("nl", "warmup", new(@"warming-up", Any)),
        ("pl", "komenda", new(@"\bpolece[nń]", Any)), ("pl", "mapa", new(@"\bplansz", Any)), ("pl", "skórka", new(@"\bskin", Any)),
        ("pt-BR", "recurso", new(@"\bapelaç", Any)), ("pt-BR", "online", new(@"\bon-line\b", Any)),
        ("ru", "администрация", new(@"персонал", Any)), ("ru", "жалоба", new(@"\bрепорт", Any)),
        ("tr", "şikâyet", new(@"\brapor", Any)), ("tr", "ekip", new(@"\byetkili", Any)), ("tr", "admin", new(@"\byönetici", Any)), ("tr", "sohbet", new(@"\bchat\b", Any)), ("tr", "skin", new(@"\bkaplama", Any)),
        ("tr", "raunt", new(@"\braund(?![aeıiuü])", Any)),   // Its t is a d before a vowel only: rauntlar, raundu
        ("uk", "мапа", new(@"\bкарт(а|и|у|ою|і|ах|ам|ами)?\b", Any)), ("uk", "тло", new(@"\bфон(у|ом|и|ів|і)?\b", Any)), ("uk", "адміністрація", new(@"персонал", Any)),
        ("zh-Hans", "账号", new("账户|帐号|帐户")), ("zh-Hans", "禁言", new("禁止聊天")), ("zh-Hans", "命令", new("指令")), ("zh-Hans", "斜坡", new("滑坡"))
    };

    private static readonly Regex AboutStaff = new(@"\bstaff\b", Any), NotOnlyStaff = new(@"\b(team|teams|commands?)\b", Any);

    private static readonly Dictionary<string, string> Quotes = new()
    {
        ["de"] = "„…“", ["es"] = "«…»", ["fr"] = "« … »", ["hu"] = "„…”", ["lv"] = "„…”", ["nl"] = "“…”", ["pl"] = "„…”", ["pt-BR"] = "“…”", ["ru"] = "«…»", ["tr"] = "“…”",
        ["uk"] = "«…»", ["zh-Hans"] = "“…”"
    };

    // What's wrong in one translation, one line each: "says “Ihnen”, where the panel says du"
    public static IEnumerable<string> Check(string code, string english, string text)
    {
        var rules = Second.Where(s => s.Code == code).Select(s => (s.Use, s.Not)).ToList();
        if (Address.TryGetValue(code, out var address))
            rules.Add(address);
        if (Staff.TryGetValue(code, out var staff) && AboutStaff.IsMatch(english) && !NotOnlyStaff.IsMatch(english))
            rules.Add(staff);
        foreach (var (use, not) in rules)
            if (not.Match(text) is { Success: true } found)
                yield return $"says \"{found.Value}\", where the panel says \"{use}\"";
        if (text.Contains('"') && Quotes.TryGetValue(code, out string? quotes))
            yield return $"has straight quotes: {quotes}";
    }
}
