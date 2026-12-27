using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GmmPanel.Data;

// The panel's translations (src/GmmPanel/lang/<code>.json), from the repo root:
//   dotnet run --project tools/LangTool -- missing                         English strings the code uses that en.json lacks
//   dotnet run --project tools/LangTool -- check                           missing, plus every language has en.json's keys,
//                                                                          placeholders and plural forms, en.json's texts are its keys, and the
//                                                                          scripts' texts reach the page;
//                                                                          no page shows words without T(); labels fit their place
//   dotnet run --project tools/LangTool -- unused <folder> ...             texts nothing shows any more: not in the panel, its
//                                                                          tools or samples, or the folders given. Give it
//                                                                          GameModeManager's src: the panel translates what it sends
//   dotnet run --project tools/LangTool -- add rows.json [--after "Key"]   adds new strings to every language file
// rows.json: { "English text": { "de": "...", "es": "...", ... every other language }, ... }. A key already there is
// skipped. New strings go at the end, or after --after's key. A plural's own form ("{0} maps|few", Data/Plurals.cs) needs
// only the languages that have that form, and goes after its plural.
// Exit code 0 when all is well, 1 when something's wrong (one line each), 2 when it can't run.
//
// What it finds: T("..."), F("...") and N(n, "...", "...") in the app's .cshtml and .cs files, the strings inside
// T(x ? "a" : "b") or T(x switch { ... => "a" }); lists' column, list and action labels (Col("key", "Label"),
// Label = "...", and for the agent's lists FakeAgent's and docs/samples/status.json's); the features' names and hints
// (Features.All), the fonts' (SiteLook.Fonts) and the icons' (IconNames.All); the sidebar's, the section rails' and the header's
// labels (Places below); and panel.js's and staff.js's t("...") and tn(n, "...", "..."). Strings passed through another
// variable (T(Model.Note)) still need adding by hand.
//
// What check also flags, as each would show in English or cut short:
//   - a page's words outside T(), F() and N() (Razor.cs): text between tags, title, aria-label, placeholder, alt and the
//     confirm pop-up's attributes, strings an @( ) expression shows, sentences in @{ } code. Names and code stay (AsIs)
//   - words a page puts in a variable or a helper of its own and draws from it (string state = "Loading", then @state)
//   - names a page draws from a list in the panel's code (foreach (var (id, name) in SiteLook.Fonts), then @name)
//   - CSS content with words (it can't be translated: a data- attribute and attr() can)
//   - F() with a count before a plural ("{0} days"): every count gets the plural's words, so Russian can't say 2 дня and
//     5 дней. N() picks the form
//   - a label wider than its place in any language (Places): the admin sidebar, a page's section rail, the header
//   - a colon or semicolon in a translation whose English has none (ui-rules: none in UI text, in any language)
// and warns (printed, not counted) about:
//   - a word the glossary replaces in en.json's English (Glossary.cs; a problem once Glossary.Enforced is on)
//   - English that a page's C# hands to the page without T() (CodeTexts.cs: Label = "...", Done("..."), new Hit(..., "Two words"))
//   - a translation with the wrong form of address, a second word for one thing, or straight quotes (Words.cs)

string root = Directory.GetCurrentDirectory();
string app = Path.Combine(root, "src", "GmmPanel");
string langDir = Path.Combine(app, "lang");
if (!Directory.Exists(langDir))
{
    Console.Error.WriteLine("Run this from the repository root (src/GmmPanel/lang not found).");
    return 2;
}

var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
JsonObject Load(string code) => JsonNode.Parse(File.ReadAllText(Path.Combine(langDir, code + ".json")))!.AsObject();
string[] codes = Directory.GetFiles(langDir, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order().ToArray();
var literal = new Regex("\"((?:[^\"\\\\]|\\\\.)*)\"");

switch (args.FirstOrDefault())
{
    case "missing":
        var missing = Missing(Load("en"), Scan());
        missing.ForEach(Console.WriteLine);
        return missing.Count == 0 ? 0 : 1;
    case "check":
        return Check();
    case "unused" when args.Length > 1 && args.Skip(1).All(Directory.Exists):
        var unused = Unused(Load("en"), args.Skip(1));
        unused.ForEach(Console.WriteLine);
        Console.WriteLine($"{unused.Count} unused of {Load("en").Count}");
        return unused.Count == 0 ? 0 : 1;
    case "add" when args.Length == 2 || (args.Length == 4 && args[2] == "--after"):
        return Add(args[1], args.Length == 4 ? args[3] : null);
    default:
        Console.WriteLine("Usage: missing | check | unused <GameModeManager's src> ... | add <rows.json> [--after <key>]");
        return 2;
}

// What the code shows: every text it looks up, the plurals among them (N's and tn's plural), and mistakes found on the way
(SortedSet<string> Keys, SortedSet<string> Plurals, List<string> Problems) Scan()
{
    var keys = new SortedSet<string>(StringComparer.Ordinal);
    var plurals = new SortedSet<string>(StringComparer.Ordinal);
    var problems = new List<string>();
    // A count before a plural noun in F(): the words don't change with the count ("{0} days", "Peak {0} players")
    var counted = new Regex(@"\{\d\}\s+(?:[a-z]+\s+)?(?:days|hours|minutes|seconds|weeks|months|years|players|servers|points|credits|maps|items|times|kills|deaths|reports|appeals|comments|replies|bans|mutes|messages|entries|rows|characters|votes|rounds)\b");

    // T, F and N, or Lang.T ... in code without the page's usings. Lang.cs defines them
    var call = new Regex(@"(?:(?<![A-Za-z0-9_.])|(?<=\bLang\.))(T|F|N)\(");
    string[] skip = { Path.Combine("Data", "Lang.cs") };
    foreach (string file in Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories)
                 .Where(f => (f.EndsWith(".cshtml") || f.EndsWith(".cs")) && !skip.Any(s => f.EndsWith(s)))
                 .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
    {
        string text = File.ReadAllText(file);
        foreach (Match m in call.Matches(text))
        {
            if (Args(text, m.Index + m.Length) is not { } parts)
                continue;
            if (m.Groups[1].Value == "F" && parts.Count > 1)
                foreach (string s in Texts(parts[0]).Where(s => counted.IsMatch(s)))
                    problems.Add($"{Path.GetRelativePath(root, file)}:{1 + text.AsSpan(0, m.Index).Count('\n')}: F(\"{s}\") has a count before a plural: use N(n, one, many)");
            // T("Open", "state"): the word's own key for that use (Lang.T), "Open|state"
            if (m.Groups[1].Value == "T" && parts.Count == 2 && Only(parts[1]) is { } use)
                keys.UnionWith(Texts(parts[0]).Select(word => word + Plurals.Mark + use));
            if (m.Groups[1].Value != "N")
                keys.UnionWith(Texts(parts[0]));
            else if (parts.Count >= 3)
            {
                keys.UnionWith(Texts(parts[1]).Concat(Texts(parts[2])));
                if (Only(parts[2]) is { } many)
                    plurals.Add(many);
                // Russian says 21 with the one-form too: a one-form with "1" written in would say 1
                if (Only(parts[1]) is { } one && one.Any(char.IsDigit) && !one.Contains("{0}"))
                    problems.Add($"{Path.GetRelativePath(root, file)}: N's one-form \"{one}\" writes the count: use {{0}}");
            }
        }
        // The panel's own lists' column, list and action labels (PanelLists, Stats ...): the tables translate them
        if (file.EndsWith(".cs"))
            keys.UnionWith(Labels(text, "Label"));
    }

    // The sidebar's, the section rails' and the header's labels, which go through a variable (T(item.Label))
    keys.UnionWith(Fit.Places.SelectMany(place => Fit.Labels(app, place)));

    // Lists whose names Site settings shows through a variable (T(label)): the features with their hints, the title fonts and
    // the icons. Each one's place in PanelStore.cs, and the texts in its rows
    string store = File.ReadAllText(Path.Combine(app, "Data", "PanelStore.cs"));
    foreach (var (name, place, texts) in new[]
             {
                 ("Features.All", @"string Label, string What\)\[\] All =\s*\{(.*?)\n\s*\};", @"\(""\w+"", (""[^""]*""), (""[^""]*"")\)"),
                 ("SiteLook.Fonts", @"string Name\)\[\] Fonts =\s*\{(.*?)\};", @"\(""\w+"", (""[^""]*"")\)"),
                 ("IconNames.All", @"class IconNames\b.*?\bAll = new\(\)\s*\{(.*?)\n\s*\};", @"\[""\w+""\] = (""[^""]*"")")
             })
    {
        var rows = Regex.Matches(Regex.Match(store, place, RegexOptions.Singleline).Groups[1].Value, texts);
        if (rows.Count == 0)
            problems.Add($"Data/PanelStore.cs: {name} isn't where LangTool reads its names from");
        keys.UnionWith(rows.SelectMany(row => row.Groups.Values.Skip(1)).Select(text => Only(text.Value)).OfType<string>().Where(text => !Razor.AsIs(text)));
    }

    // The agent's lists, as FakeAgent and the sample status send them (GameModeManager's agent sends the same labels)
    string fake = Path.Combine(root, "tools", "FakeAgent", "Program.cs");
    if (File.Exists(fake))
        keys.UnionWith(Labels(File.ReadAllText(fake), "label"));
    string sample = Path.Combine(root, "docs", "samples", "status.json");
    if (File.Exists(sample))
        keys.UnionWith(SampleLabels(JsonNode.Parse(File.ReadAllText(sample)), false));

    // panel.js and staff.js: their t() and tn() texts reach the page only through Data/ScriptTexts.cs (meta i18n)
    var listed = ScriptTexts.Texts.Concat(ScriptTexts.Plurals.SelectMany(p => new[] { p.One, p.Many })).ToHashSet();
    var scriptCall = new Regex(@"(?:(?<![A-Za-z0-9_$.])|(?<=GmmText\.))(t|tn)\(");
    foreach (string name in new[] { "panel.js", "staff.js" })
    {
        string script = File.ReadAllText(Path.Combine(app, "wwwroot", "js", name));
        foreach (Match m in scriptCall.Matches(script))
        {
            if (Args(script, m.Index + m.Length) is not { } parts)
                continue;
            if (m.Groups[1].Value == "t")
            {
                foreach (string s in Texts(parts[0]).Where(s => !listed.Contains(s)))
                    problems.Add($"{name}: t(\"{s}\") isn't in Data/ScriptTexts.cs, so it shows in English");
            }
            else if (parts.Count >= 3 && Only(parts[1]) is { } one && Only(parts[2]) is { } many && !ScriptTexts.Plurals.Contains((one, many)))
                problems.Add($"{name}: tn(n, \"{one}\", \"{many}\") isn't in Data/ScriptTexts.cs's Plurals, so it shows in English");
        }
    }
    string scripts = string.Concat(new[] { "panel.js", "staff.js" }.Select(name => File.ReadAllText(Path.Combine(app, "wwwroot", "js", name))));
    // "Off" comes from the page: the setting's old value, t(f.from)
    problems.AddRange(listed.Where(text => text != "Off" && !scripts.Contains($"\"{text}\"", StringComparison.Ordinal)).Select(text => $"Data/ScriptTexts.cs lists \"{text}\", which neither script has any more"));
    keys.UnionWith(listed);
    plurals.UnionWith(ScriptTexts.Plurals.Select(p => p.Many));
    return (keys, plurals, problems);
}

// A call's arguments, from just after its "(" to the ")" that closes it; null when it doesn't close within a few lines
static List<string>? Args(string text, int start)
{
    var parts = new List<string>();
    int depth = 0, from = start;
    for (int i = start; i < text.Length && i < start + 4000; i++)
    {
        char c = text[i];
        if (c is '"' or '\'' or '`')
        {
            for (i++; i < text.Length && text[i] != c; i++)   // A string, to its closing quote
                if (text[i] == '\\')
                    i++;
            continue;
        }
        if (c is '(' or '[' or '{')
            depth++;
        else if (c is ')' or ']' or '}')
        {
            if (depth-- == 0)
            {
                parts.Add(text[from..i]);
                return parts;
            }
        }
        else if (c == ',' && depth == 0)
        {
            parts.Add(text[from..i]);
            from = i + 1;
        }
    }
    return null;
}

// The strings in an argument that are text, not values compared or matched (x == "appeal" ? ..., "bans" => ...) or another
// call's arguments (fields.GetValueOrDefault("on"))
IEnumerable<string> Texts(string arg)
{
    foreach (Match m in literal.Matches(arg))
    {
        string before = arg[..m.Index].TrimEnd(), after = arg[(m.Index + m.Length)..].TrimStart();
        if (before.EndsWith("==") || before.EndsWith("!=") || before.EndsWith(" is") || after.StartsWith("=>") || after.StartsWith("==") || after.StartsWith("!="))
            continue;
        if (m.Groups[1].Value.Length > 0 && !InCall(arg, m.Index))
            yield return Unescape(m.Groups[1].Value);
    }
}

// Whether a place in an argument is inside a call's brackets, Name(...), rather than plain brackets, (x ? "a" : "b")
static bool InCall(string arg, int index)
{
    var calls = new Stack<bool>();
    for (int i = 0; i < index; i++)
    {
        char c = arg[i];
        if (c is '"' or '\'')
        {
            for (i++; i < index && arg[i] != c; i++)
                if (arg[i] == '\\')
                    i++;
        }
        else if (c == '(')
            calls.Push(i > 0 && (char.IsLetterOrDigit(arg[i - 1]) || arg[i - 1] == '_'));
        else if (c == ')' && calls.Count > 0)
            calls.Pop();
    }
    return calls.Contains(true);
}

// The argument's text when it's just one string
string? Only(string arg)
{
    string trimmed = arg.Trim();
    Match m = literal.Match(trimmed);
    return m.Success && m.Index == 0 && m.Length == trimmed.Length ? Unescape(m.Groups[1].Value) : null;
}

// A C# string literal's text: \" \\ \n \t as the characters they stand for
static string Unescape(string s) => Regex.Replace(s, @"\\(.)", m => m.Groups[1].Value switch { "n" => "\n", "t" => "\t", "r" => "\r", "b" => "\b", "0" => "\0", var c => c });

// Column, list and action labels: Col("key", "Label") and Label = "..." (property: "Label" in the panel, "label" in FakeAgent's
// anonymous objects). Ones without a letter ("#") aren't words
static IEnumerable<string> Labels(string code, string property) =>
    Regex.Matches(code, "\\bCol\\(\"[^\"]*\",\\s*\"((?:[^\"\\\\]|\\\\.)*)\"").Concat(Regex.Matches(code, $"\\b{property}\\s*=\\s*\"((?:[^\"\\\\]|\\\\.)*)\""))
        .Select(m => Unescape(m.Groups[1].Value)).Where(s => s.Any(char.IsLetter));

// The sample status's lists, their actions and columns: each one's label
static IEnumerable<string> SampleLabels(JsonNode? node, bool listed)
{
    if (node is JsonArray array)
        return array.SelectMany(child => SampleLabels(child, listed));
    if (node is not JsonObject item)
        return Enumerable.Empty<string>();
    var own = listed && item["label"] is JsonValue value && value.TryGetValue(out string? label) && label.Any(char.IsLetter) ? new[] { label } : Array.Empty<string>();
    return own.Concat(item.SelectMany(p => SampleLabels(p.Value, p.Key is "lists" or "actions" or "columns")));
}

// Strings that look like keys to the scan but are values compared in code, not text shown
static bool NotText(string s) => s is "ACCEPTED" or "OPEN" or "REJECTED" or "CLOSED" or "appeal" or "report" or "role" or "en" or "...";

List<string> Missing(JsonObject en, (SortedSet<string> Keys, SortedSet<string> Plurals, List<string> Problems) scan) =>
    scan.Keys.Where(k => !NotText(k) && !en.ContainsKey(k)).Select(k => $"en.json lacks: {k}").ToList();

// en.json's texts that no source has in quotes, as it is or with its {0} as an interpolated string's {name}. Not part of check:
// GameModeManager's words ("Kill messages", "Low gravity") reach the panel from its own repository, which a build doesn't have
List<string> Unused(JsonObject en, IEnumerable<string> folders)
{
    var separator = Path.DirectorySeparatorChar;
    string all = string.Join('\n', new[] { app, Path.Combine(root, "tools", "FakeAgent"), Path.Combine(root, "docs", "samples") }.Concat(folders).Where(Directory.Exists)
        .SelectMany(folder => Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
        .Where(f => Path.GetExtension(f) is ".cs" or ".cshtml" or ".js" or ".json" && !Path.GetFullPath(f).StartsWith(langDir + separator)
            && !f.Contains($"{separator}bin{separator}") && !f.Contains($"{separator}obj{separator}"))
        .Select(File.ReadAllText));
    static string Holes(string s) => Regex.Replace(s, @"\{[^{}]*\}", "{}");
    var filled = Regex.Matches(all, "\\$@?\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => Holes(Unescape(m.Groups[1].Value))).ToHashSet(StringComparer.Ordinal);
    var used = Scan().Keys;
    return en.Select(p => p.Key).Where(key => !used.Contains(key) && !Older.Labels.Contains(key) && !filled.Contains(Holes(key))
        && !new[] { key, key.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") }.Any(form => all.Contains($"\"{form}\"", StringComparison.Ordinal))).ToList();
}

int Check()
{
    JsonObject en = Load("en");
    var scan = Scan();
    var lines = Missing(en, scan);
    lines.AddRange(scan.Problems);
    lines.AddRange(en.Where(p => Plurals.Form(p.Key) != null).Select(p => $"en.json: '{p.Key}' is a plural form, which only the other languages have"));
    // en.json holds each key's own English, so what a page shows in English is what the file says
    lines.AddRange(en.Where(p => p.Value is not JsonValue value || !value.TryGetValue(out string? text) || text != Plurals.English(p.Key))
        .Select(p => $"en.json: '{p.Key}' has another text, '{p.Value}'"));
    // One line per problem with the languages it's in: "'Save': missing in de, fr"
    var found = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
    void Note(string problem, string code)
    {
        if (!found.TryGetValue(problem, out var where))
            found[problem] = where = new List<string>();
        where.Add(code);
    }
    string Holes(string s) => string.Join(",", Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Order());
    static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    // No colons or semicolons in UI text (ui-rules), the full-width ones too: a translation keeps none the English doesn't have
    static bool Colon(string s) => s.IndexOfAny(new[] { ':', ';', '：', '；' }) >= 0;

    foreach (string code in codes.Where(c => c != "en"))
    {
        JsonObject t = Load(code);
        foreach (var (key, _) in en)
        {
            if (Text(t[key]) is not { } value)
                Note($"'{key}': missing in", code);
            else if (Holes(key) != Holes(value))
                Note($"'{key}': placeholders differ in", code);
            else if (Colon(value) && !Colon(key))
                Note($"'{key}': a colon or semicolon the English doesn't have, in", code);
        }
        foreach (var (key, node) in t.Where(p => !en.ContainsKey(p.Key)))
        {
            if (Plurals.Form(key) is not { } form)
                Note($"'{key}': not in en.json, but in", code);
            else if (!scan.Plurals.Contains(form.Plural))
                Note($"'{key}': no N() or tn() has the plural \"{form.Plural}\", in", code);
            else if (!Plurals.Allowed(code).Contains(form.Category))
                Note($"'{key}': a form the language doesn't have, in", code);
            else if (Text(node) is not { } value || Holes(form.Plural) != Holes(value))
                Note($"'{key}': placeholders differ in", code);
            else if (Colon(value) && !Colon(form.Plural))
                Note($"'{key}': a colon or semicolon the English doesn't have, in", code);
        }
        // Each plural's forms the language needs (Polish 2 gracze, Latvian 10 spēlētāju)
        foreach (string plural in scan.Plurals.Where(en.ContainsKey))
            foreach (string category in Plurals.Needed(code))
                if (Text(t[plural + Plurals.Mark + category]) == null)
                    Note($"'{plural}{Plurals.Mark}{category}': plural form missing in", code);
    }
    lines.AddRange(found.Select(p => $"{p.Key} {string.Join(", ", p.Value)}"));
    lines.AddRange(Untranslated(en));
    lines.AddRange(TooWide(en));
    var warnings = new List<string>();
    (Glossary.Enforced ? lines : warnings).AddRange(Glossary.Check(en.Select(p => p.Key).ToHashSet(StringComparer.Ordinal)));
    warnings.AddRange(CodeEnglish(en));
    foreach (string code in codes.Where(c => c != "en"))
        warnings.AddRange(Load(code).Where(p => Text(p.Value) != null).SelectMany(p => Words.Check(code, Plurals.Form(p.Key)?.Plural ?? p.Key, Text(p.Value)!)
            .Select(wrong => $"{code}: '{(p.Key.Length <= 60 ? p.Key : p.Key[..57] + "...").Replace("\n", " / ")}' {wrong}")));
    lines.ForEach(Console.WriteLine);
    warnings.ForEach(w => Console.WriteLine("warning: " + w));
    Console.WriteLine($"{lines.Count} problems, {warnings.Count} warnings, {en.Count} keys, {scan.Plurals.Count} plurals, {codes.Length} languages");
    return lines.Count == 0 ? 0 : 1;
}

// English a page's C# hands to the page without T() (CodeTexts.cs), one line each
List<string> CodeEnglish(JsonObject en) => Directory.EnumerateFiles(Path.Combine(app, "Pages"), "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
    .SelectMany(file => CodeTexts.Find(File.ReadAllText(file), en.ContainsKey).Select(f => $"{Path.GetRelativePath(root, file)}:{f.Line}: \"{f.Text.Replace("\n", "\\n")}\" reaches the page without T()"))
    .ToList();

// Words the pages show without T(), F() or N() (Razor.cs), and CSS content with words: each shows in English
List<string> Untranslated(JsonObject en)
{
    var lines = new List<string>();
    foreach (string file in Directory.EnumerateFiles(Path.Combine(app, "Pages"), "*.cshtml", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        foreach (var found in Razor.Literals(File.ReadAllText(file)).Where(f => !Razor.AsIs(f.Text) && !(f.Where == "code" && en.ContainsKey(f.Text))))
        {
            string what = found.Where switch { "text" => "text", "code" => "a sentence in code", var attribute => attribute + "=" };
            lines.Add($"{Path.GetRelativePath(root, file)}:{found.Line}: {what} \"{found.Text}\" isn't translated: T(\"...\")");
        }
    foreach (string file in Directory.EnumerateFiles(Path.Combine(app, "Pages"), "*.cshtml", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        lines.AddRange(Razor.Drawn(File.ReadAllText(file)).Concat(Razor.Listed(File.ReadAllText(file))).Select(found => $"{Path.GetRelativePath(root, file)}:{found.Line}: \"{found.Text}\" is drawn by {found.Where} without T()"));
    foreach (string file in Directory.EnumerateFiles(Path.Combine(app, "wwwroot", "css"), "*.css").Order(StringComparer.Ordinal))
    {
        // Comments out, keeping the lines' count
        string css = Regex.Replace(File.ReadAllText(file), @"/\*.*?\*/", m => new string('\n', m.Value.Count(c => c == '\n')), RegexOptions.Singleline);
        foreach (Match m in Regex.Matches(css, @"content:\s*(""[^""]*""|'[^']*')"))
            if (m.Groups[1].Value.Any(char.IsLetter))
                lines.Add($"{Path.GetRelativePath(root, file)}:{1 + css.AsSpan(0, m.Index).Count('\n')}: content {m.Groups[1].Value} can't be translated: put the words in the page, content: attr(data-...)");
    }
    return lines;
}

// Labels wider than their place in some language (Fit.cs), one line each with the languages: "'Mutes & gags' is wider
// than the admin sidebar's 164 px in pt-BR (245 px), es (201 px)"
List<string> TooWide(JsonObject en)
{
    var files = codes.ToDictionary(code => code, code => code == "en" ? en : Load(code));
    var lines = new List<string>();
    foreach (var place in Fit.Places)
        foreach (string label in Fit.Labels(app, place).Where(en.ContainsKey))
        {
            var wide = codes.Select(code => (code, text: files[code][label] is JsonValue v && v.TryGetValue(out string? s) ? s : label))
                .Select(x => (x.code, x.text, px: Fit.Width(x.text, place.Size, place.Bold))).Where(x => x.px > place.Px).ToList();
            if (wide.Count > 0)
                lines.Add($"'{label}' is wider than {place.Where}'s {place.Px} px in {string.Join(", ", wide.Select(x => $"{x.code} \"{x.text}\" ({x.px:0} px)"))}");
        }
    return lines.Distinct().ToList();
}

int Add(string rowsFile, string? after)
{
    var rows = JsonNode.Parse(File.ReadAllText(rowsFile))!.AsObject();
    var others = codes.Where(c => c != "en").ToList();
    if (after != null && !Load("en").ContainsKey(after))
    {
        Console.Error.WriteLine($"en.json has no '{after}'");
        return 1;
    }
    // Every row needs every language first (a plural's form: every language that needs that form), so no file ends up
    // with a key the others lack
    foreach (var (english, row) in rows)
    {
        var form = Plurals.Form(english);
        var need = form is { } f ? others.Where(c => Plurals.Needed(c).Contains(f.Category)).ToList() : others;
        var missing = need.Where(c => row?[c] is not JsonValue).ToList();
        if (missing.Count > 0)
        {
            Console.Error.WriteLine($"'{english}' lacks: {string.Join(", ", missing)}");
            return 1;
        }
        var wrong = form is { } g && row is JsonObject given ? given.Select(p => p.Key).Where(c => !Plurals.Allowed(c).Contains(g.Category)).ToList() : new();
        if (wrong.Count > 0)
        {
            Console.Error.WriteLine($"'{english}': {string.Join(", ", wrong)} have no '{form!.Value.Category}' form");
            return 1;
        }
    }
    int added = 0, forms = 0;
    foreach (string code in codes)
    {
        JsonObject file = Load(code);
        int at = after != null ? file.IndexOf(after) + 1 : file.Count;
        while (after != null && at < file.Count && Plurals.Form(file.GetAt(at).Key)?.Plural == after)
            at++;   // After a plural's forms too
        foreach (var (english, row) in rows)
        {
            if (file.ContainsKey(english))
                continue;
            if (Plurals.Form(english) is { } form)
            {
                if (code == "en" || row?[code] is not JsonValue value)
                    continue;
                // After its plural and the plural's other forms
                int place = file.IndexOf(form.Plural);
                if (place < 0)
                    place = file.Count - 1;
                while (place + 1 < file.Count && Plurals.Form(file.GetAt(place + 1).Key)?.Plural == form.Plural)
                    place++;
                file.Insert(place + 1, english, value.GetValue<string>());
                if (place + 1 <= at)   // Before the next new string's place, or at it: that moves on one
                    at++;
                forms++;
            }
            else
            {
                file.Insert(at++, english, code == "en" ? Plurals.English(english) : row![code]!.GetValue<string>());
                if (code == "en")
                    added++;
            }
        }
        File.WriteAllText(Path.Combine(langDir, code + ".json"), file.ToJsonString(options) + Environment.NewLine);
    }
    Console.WriteLine($"{added} added to {codes.Length} languages, {forms} plural forms");
    return Check();
}
