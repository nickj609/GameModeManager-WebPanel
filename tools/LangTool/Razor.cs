using System.Text;
using System.Text.RegularExpressions;

// The words a Razor page shows as it is, untranslated: text between tags, the words in the attributes people read or hear
// (title, aria-label, placeholder, alt, the confirm pop-up's), strings an @( ) expression puts there, and sentences in
// @{ } code. What goes through T(), F() or N() is skipped, and so are code and comments. A small Razor reader, not the real
// one: it knows markup, @ expressions, @if/@foreach blocks and C#'s strings, which is all the panel's pages use.
internal sealed class Razor
{
    public sealed record Found(int Line, string Where, string Text);

    // Attributes whose words show: on hover, to screen readers, in an empty field, in panel.js's confirm pop-up
    private static readonly HashSet<string> Shown = new(StringComparer.OrdinalIgnoreCase)
    {
        "title", "aria-label", "aria-description", "placeholder", "alt", "label", "data-confirm", "data-confirm-title",
        "data-confirm-yes", "data-label", "data-empty"
    };

    // Code-ish elements, whose text is shown as it is (an embed snippet, a file name)
    private static readonly HashSet<string> Verbatim = new(StringComparer.OrdinalIgnoreCase) { "pre", "code", "kbd", "samp", "script", "style" };

    private static readonly HashSet<string> Void = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"
    };

    private static readonly string[] Directives =
    {
        "model", "page", "inject", "using", "addTagHelper", "removeTagHelper", "tagHelperPrefix", "namespace", "layout", "implements",
        "inherits", "attribute", "typeparam", "preservewhitespace"
    };

    private static readonly string[] Blocks = { "if", "foreach", "for", "while", "switch", "lock", "do", "try", "functions", "code", "section" };

    private static readonly Regex Literal = new("\"((?:[^\"\\\\]|\\\\.)*)\"");

    private readonly string _t;
    private readonly List<Found> _found = new();
    private readonly StringBuilder _text = new();
    private int _i, _textAt, _verbatim;

    private Razor(string page) => _t = page;

    // Words that stay as they are in every language: names (the game's, plugins', sites'), the
    // teams, units and abbreviations the game uses. A text made only of these, numbers, symbols and code (a cvar, a file
    // name, a domain, an address) is fine untranslated
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "GameModeManager", "CounterStrikeSharp", "CS2", "Steam", "SteamID", "SteamID64", "Leetify", "Discord", "MatchZy", "VIPCore",
        "WeaponPaints", "Retakes", "SimpleAdmin", "CS2-SimpleAdmin", "K4-System", "GameArt", "StatTrak", "RCON", "JSON", "CSV", "URL",
        "IP", "ID", "UTC", "CT", "T", "K", "D", "K/D", "HS%", "MVP", "2D", "3D", "px", "Ctrl"
    };

    // Whole texts that stay: console commands as examples, the bundled fonts' names, other sites'
    private static readonly HashSet<string> Kept = new(StringComparer.Ordinal) { "status, css_plugins list, mp_restartgame 1 ...", "Barlow", "Barlow Condensed", "YouTube", "Twitch" };

    public static bool AsIs(string text) => Kept.Contains(text) || Regex.Matches(Regex.Replace(text, @"\S*://\S*", " "), @"[\p{L}\p{N}#@][\p{L}\p{N}_.%/+#@-]*").All(m =>
        Names.Contains(m.Value.TrimEnd('.')) || !m.Value.Any(char.IsLetter) || m.Value.Contains('_') || m.Value[0] is '#' or '@' || Regex.IsMatch(m.Value, @"\w\.\w"));

    public static List<Found> Literals(string page)
    {
        var reader = new Razor(page);
        reader.Markup(element: false);
        return reader._found;
    }

    // Words that reach the page through a variable: string state = x switch { ... => "Loading" }, then <span>@state</span>, or
    // @part in a foreach over it. The same from a helper of the page's own: string Applies(string x) => x switch { ... =>
    // "Applies now" }, then @Applies(...). A capital and small letters, as people read ("Off in Features", not a class or a key)
    public static List<Found> Drawn(string page)
    {
        var words = new Dictionary<string, List<(int At, string Text)>>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(page, @"\b(?:var|string\??|string\??\[\])\s+(\w+)\s*=(?!=)|(?<=[;{}]\s*)(\w+)\s*\??\??=(?![=>])"))
        {
            int from = m.Index + m.Length;
            string value = page[from..End(page, from)];
            var shown = Strings(value).Where(Words).ToList();
            string name = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (shown.Count > 0)
                (words.TryGetValue(name, out var list) ? list : words[name] = new()).AddRange(shown.Select(s => (page.IndexOf($"\"{s}\"", from, StringComparison.Ordinal), s)));
        }
        foreach (Match m in Regex.Matches(page, @"\bforeach\s*\(\s*(?:var|string)\s+(\w+)\s+in\s"))
        {
            int from = m.Index + m.Length;
            string over = page[from..End(page, from)];
            foreach (var (_, list) in words.Where(w => Regex.IsMatch(over, $@"(?<![\w.""]){w.Key}\b(?!\s*(\.|\(|==|!=|\?))")).ToList())
                words[m.Groups[1].Value] = (words.TryGetValue(m.Groups[1].Value, out var own) ? own : new()).Concat(list).ToList();
        }
        var found = words.Where(w => Regex.IsMatch(page, $@"(?<!@)@{w.Key}\b(?!\s*=|[.(\[])")).SelectMany(w => w.Value.Select(v => new Found(1 + page.AsSpan(0, Math.Max(0, v.At)).Count('\n'), "@" + w.Key, v.Text))).ToList();
        foreach (Match m in Regex.Matches(page, @"\bstring\??\s+(\w+)\([^()]*\)\s*=>").Where(m => page.Contains($"@{m.Groups[1].Value}(", StringComparison.Ordinal)))
        {
            int from = m.Index + m.Length;
            found.AddRange(Strings(page[from..End(page, from)]).Where(Words).Select(s => new Found(1 + page.AsSpan(0, Math.Max(0, page.IndexOf($"\"{s}\"", from, StringComparison.Ordinal))).Count('\n'), $"@{m.Groups[1].Value}()", s)));
        }
        return found.Distinct().ToList();

        static bool Words(string s) => Regex.IsMatch(s, @"^[A-Z][a-z]+(,? [\w'’]+)*[.?!]?$") && !AsIs(s);
    }

    // Names from a list in the panel's code, which are English: foreach (var (id, name) in SiteLook.Fonts), then <b>@name</b>, a
    // group's heading (@group.Key), or a key made into a word (@(char.ToUpperInvariant(icon[0]) + icon[1..])). What the page's
    // model has (servers' and players' words) and the languages' own names stay
    public static List<Found> Listed(string page)
    {
        var found = new List<Found>();
        foreach (Match m in Regex.Matches(page, @"\bforeach\s*(?=\(\s*(?:var|string)\s+(\w+|\([^()]*\))\s+in\s+(?!Model\.|Lang\.Languages\b)([A-Z]\w*(?:\.[A-Z]\w*)+)\b(?!\())"))
        {
            var reader = new Razor(page) { _i = m.Index + m.Length };
            reader.Balanced();
            reader.SkipComments();
            int from = reader._i;
            if (from >= page.Length || page[from] != '{')
                continue;
            reader.Balanced();
            string body = page[from..reader._i];
            foreach (string name in Regex.Matches(m.Groups[1].Value, @"\w+").Select(part => part.Value).Where(part => part != "_"))
                foreach (Match shown in Regex.Matches(body, $@"(?<=>\s*)@{name}(\.Key)?(?=\s*<)|@\(\s*char\.ToUpper(Invariant)?\({name}\[0\]"))
                    found.Add(new(1 + page.AsSpan(0, from + shown.Index).Count('\n'), "@" + name, m.Groups[2].Value));
        }
        return found.Distinct().ToList();
    }

    // Where a value ends: its ; or the bracket that closes what it's in
    private static int End(string page, int from)
    {
        var reader = new Razor(page) { _i = from };
        while (reader._i < page.Length && page[reader._i] is not (';' or ')' or '}'))
        {
            if (page[reader._i] is '(' or '[' or '{') reader.Balanced();
            else if (!reader.SkipString()) reader._i++;
        }
        return reader._i;
    }

    private bool At(string s) => string.CompareOrdinal(_t, _i, s, 0, s.Length) == 0;
    private int Line(int at) => 1 + _t.AsSpan(0, Math.Min(at, _t.Length)).Count('\n');
    private void SkipSpace() { while (_i < _t.Length && char.IsWhiteSpace(_t[_i])) _i++; }
    private void SkipPast(string end) { int at = _t.IndexOf(end, _i, StringComparison.Ordinal); _i = at < 0 ? _t.Length : at + end.Length; }

    // Markup until the end of the page, or (element) until the element that starts here closes
    private void Markup(bool element)
    {
        int depth = 0;
        while (_i < _t.Length)
        {
            char c = _t[_i];
            if (c == '@')
            {
                Flush();
                Transition();
                if (element && depth == 0)
                    return;
                continue;
            }
            if (c == '<' && At("<!--"))
            {
                Flush();
                SkipPast("-->");
                continue;
            }
            if (c == '<' && _i + 1 < _t.Length && (char.IsLetter(_t[_i + 1]) || _t[_i + 1] == '/' || _t[_i + 1] == '!'))
            {
                Flush();
                var (name, closing, alone) = Tag();
                bool verbatim = Verbatim.Contains(name);
                if (!closing && !alone && name is "script" or "style")
                {
                    SkipPast($"</{name}>");
                    if (element && depth == 0)
                        return;
                    continue;
                }
                if (closing)
                {
                    if (verbatim) _verbatim = Math.Max(0, _verbatim - 1);
                    if (element && --depth <= 0)
                        return;
                }
                else if (!alone && !Void.Contains(name))
                {
                    if (verbatim) _verbatim++;
                    depth++;
                }
                else if (element && depth == 0)
                    return;
                continue;
            }
            if (_text.Length == 0)
                _textAt = _i;
            _text.Append(c);
            _i++;
        }
        Flush();
    }

    // Text between tags: words, once entities (&middot;) and symbols are left out
    private void Flush()
    {
        if (_text.Length == 0)
            return;
        string text = Regex.Replace(_text.ToString(), @"&#?\w+;", " ").Trim();
        _text.Clear();
        if (_verbatim == 0 && text.Any(char.IsLetter))
            _found.Add(new(Line(_textAt), "text", Regex.Replace(text, @"\s+", " ")));
    }

    // A tag, from its < to its >: its name, whether it closes one, whether it closes itself; the shown attributes' words noted
    private (string Name, bool Closing, bool Alone) Tag()
    {
        _i++;
        bool closing = _i < _t.Length && _t[_i] == '/';
        if (closing) _i++;
        int start = _i;
        while (_i < _t.Length && (char.IsLetterOrDigit(_t[_i]) || _t[_i] is '-' or ':' or '!'))
            _i++;
        string name = _t[start.._i];
        while (_i < _t.Length)
        {
            SkipSpace();
            if (_i >= _t.Length) break;
            if (_t[_i] == '>') { _i++; return (name, closing, false); }
            if (At("/>")) { _i += 2; return (name, closing, true); }
            if (_t[_i] == '@') { Expression(null, _i); continue; }   // @(x ? "disabled" : "") among the attributes
            int from = _i;
            while (_i < _t.Length && !char.IsWhiteSpace(_t[_i]) && _t[_i] is not ('=' or '>' or '/'))
                _i++;
            if (_i == from) { _i++; continue; }
            string attribute = _t[from.._i];
            SkipSpace();
            if (_i < _t.Length && _t[_i] == '=')
            {
                _i++;
                SkipSpace();
                Value(attribute);
            }
        }
        return (name, closing, false);
    }

    // An attribute's value: its literal words, and the strings its @( ) expressions give, when people see or hear it
    private void Value(string attribute)
    {
        bool shown = Shown.Contains(attribute);
        char quote = _i < _t.Length && _t[_i] is '"' or '\'' ? _t[_i++] : ' ';
        var literal = new StringBuilder();
        int at = _i;
        while (_i < _t.Length)
        {
            char c = _t[_i];
            if (c == quote || (quote == ' ' && (char.IsWhiteSpace(c) || c == '>')))
            {
                if (quote != ' ') _i++;
                break;
            }
            if (c == '@' && At("@@")) { literal.Append('@'); _i += 2; continue; }
            if (c == '@') { Expression(shown ? attribute : null, at); continue; }
            literal.Append(c);
            _i++;
        }
        string text = Regex.Replace(literal.ToString(), @"&#?\w+;", " ").Trim();
        if (shown && text.Any(char.IsLetter))
            _found.Add(new(Line(at), attribute, text));
    }

    // After an @ in markup: a comment, an expression, a code block, @if/@foreach ... with their blocks, or a directive line
    private void Transition()
    {
        if (At("@*")) { SkipPast("*@"); return; }
        if (At("@@")) { _text.Append('@'); _i += 2; return; }
        if (At("@{")) { _i += 2; Code(); return; }
        if (At("@:")) { _i += 2; return; }
        int start = _i + 1, end = start;
        while (end < _t.Length && (char.IsLetterOrDigit(_t[end]) || _t[end] == '_'))
            end++;
        string word = _t[start..end];
        if (Directives.Contains(word) && !(word == "using" && _t.AsSpan(end).TrimStart().StartsWith("(")))
        {
            int line = _t.IndexOf('\n', end);
            _i = line < 0 ? _t.Length : line + 1;
            return;
        }
        if (Blocks.Contains(word) || word == "using")
        {
            _i = end;
            Statement();
            return;
        }
        if (word == "await")   // @await Foo(): the expression after it
            _i = end;
        Expression("text", _i);
    }

    // Spaces and @* comments *@, which may sit between a block's parts: } @* ... *@ else {
    private void SkipComments()
    {
        for (SkipSpace(); At("@*"); SkipSpace())
            SkipPast("*@");
    }

    // A keyword at _i, not the start of a longer word ("else", not "elsewhere")
    private bool Word(string word) => At(word) && (_i + word.Length >= _t.Length || !char.IsLetterOrDigit(_t[_i + word.Length]));

    // @if (...) { ... } else if (...) { ... } else { ... }, @foreach, @switch, @try ... catch, @section Name { ... }
    private void Statement()
    {
        while (true)
        {
            SkipSpace();
            while (_i < _t.Length && _t[_i] != '(' && _t[_i] != '{' && !char.IsWhiteSpace(_t[_i]))
                _i++;   // @section's name
            SkipSpace();
            if (_i < _t.Length && _t[_i] == '(')
                Balanced();
            SkipComments();
            if (_i >= _t.Length || _t[_i] != '{')
                return;
            _i++;
            Code();
            int after = _i;
            SkipComments();
            if (Word("else") || Word("catch") || Word("finally"))
            {
                _i += Word("else") ? 4 : Word("catch") ? 5 : 7;
                SkipSpace();
                if (Word("if")) _i += 2;
                continue;
            }
            if (Word("while"))   // @do { } while (...);
            {
                _i += 5;
                SkipSpace();
                if (_i < _t.Length && _t[_i] == '(') Balanced();
                if (_i < _t.Length && _t[_i] == ';') _i++;
                return;
            }
            _i = after;
            return;
        }
    }

    // An expression after @: @(...) whole, or @Model.Name, @T("..."), @x[0]?.Label: names, dots, calls and indexes.
    // For a shown place (an attribute people read, or text), @( )'s own strings are noted: @(x ? "Resume" : "Pause")
    private void Expression(string? shown, int at)
    {
        _i++;   // The @
        if (_i < _t.Length && _t[_i] == '(')
        {
            int from = _i;
            Balanced();
            if (shown != null)
                foreach (string s in Strings(_t[(from + 1)..(_i - 1)]))
                    _found.Add(new(Line(at), shown, s));
            return;
        }
        while (_i < _t.Length)
        {
            if (char.IsLetterOrDigit(_t[_i]) || _t[_i] == '_') { _i++; continue; }
            if (_t[_i] is '(' or '[') { Balanced(); continue; }
            if ((_t[_i] == '.' || At("?.")) && _i + 1 < _t.Length)
            {
                int next = _t[_i] == '.' ? _i + 1 : _i + 2;
                if (next < _t.Length && (char.IsLetter(_t[next]) || _t[next] == '_')) { _i = next; continue; }
            }
            if (_t[_i] == '!' && _i + 1 < _t.Length && _t[_i + 1] is '.' or '[') { _i++; continue; }
            break;
        }
    }

    // From an opening bracket to the one that closes it, past strings and comments
    private void Balanced()
    {
        int depth = 0;
        while (_i < _t.Length)
        {
            if (SkipString())
                continue;
            char c = _t[_i++];
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}' && --depth == 0) return;
        }
    }

    // A C# string, char or comment at _i: skipped whole (an interpolated string's holes too). False when there's none
    private bool SkipString()
    {
        if (At("//")) { int line = _t.IndexOf('\n', _i); _i = line < 0 ? _t.Length : line; return true; }
        if (At("/*")) { SkipPast("*/"); return true; }
        if (At("@*")) { SkipPast("*@"); return true; }
        if (At("\"\"\"")) { _i += 3; SkipPast("\"\"\""); return true; }
        bool verbatim = At("@\"") || At("$@\"") || At("@$\""), interpolated = At("$\"") || At("$@\"") || At("@$\"");
        if (verbatim || interpolated)
            _i += verbatim && interpolated ? 3 : 2;
        else if (_i < _t.Length && _t[_i] == '"')
            _i++;
        else if (_i < _t.Length && _t[_i] == '\'' && (At("'\\") ? _t.IndexOf('\'', _i + 2) is > 0 : _i + 2 < _t.Length && _t[_i + 2] == '\''))
        {
            _i = _t.IndexOf('\'', _i + (At("'\\") ? 3 : 2)) + 1;
            return true;
        }
        else
            return false;
        while (_i < _t.Length)
        {
            char c = _t[_i];
            if (!verbatim && c == '\\') { _i += 2; continue; }
            if (verbatim && At("\"\"")) { _i += 2; continue; }
            if (interpolated && At("{{")) { _i += 2; continue; }
            if (interpolated && c == '{') { Balanced(); continue; }
            _i++;
            if (c == '"') break;
        }
        return true;
    }

    // C# in braces, to the brace that closes it: markup where a statement starts (<span>, @<li>, @: text) is read as
    // markup; sentences in strings are noted ("There's nothing at that address.")
    private void Code()
    {
        int depth = 0;
        char last = '{';
        while (_i < _t.Length)
        {
            int from = _i;
            if (_t[_i] == '"' || At("@\"") || At("$\"") || At("$@\"") || At("@$\""))
            {
                SkipString();
                if (_t[from] == '"' && Sentence(_t, from, _i) is { } sentence)
                    _found.Add(new(Line(from), "code", sentence));
                last = '"';
                continue;
            }
            if (SkipString())
                continue;
            char c = _t[_i];
            if (c == '@' && At("@<")) { _i++; Markup(element: true); last = '>'; continue; }
            if (c == '@' && At("@:"))
            {
                _i += 2;
                int line = _t.IndexOf('\n', _i);
                string text = _t[_i..(line < 0 ? _t.Length : line)];
                if (Regex.Replace(text, @"@\w+(\.\w+|\([^)]*\))*", "").Any(char.IsLetter))
                    _found.Add(new(Line(_i), "text", text.Trim()));
                _i = line < 0 ? _t.Length : line;
                continue;
            }
            if (c == '<' && last is '{' or '}' or ';' or ':' && _i + 1 < _t.Length && (char.IsLetter(_t[_i + 1]) || _t[_i + 1] == '!'))
            {
                Markup(element: true);
                last = '}';
                continue;
            }
            _i++;
            if (c == '{') depth++;
            else if (c == '}' && depth-- == 0) return;
            if (!char.IsWhiteSpace(c)) last = c;
        }
    }

    // A string in code that reads as a sentence someone is shown: a capital, words, and a full stop, ? or !; null for one
    // that's compared (x == "...") or a T(), F() or N() argument
    private static string? Sentence(string t, int from, int to)
    {
        if (to - from < 4 || Literal.Match(t, from) is not { Success: true } m || m.Index != from)
            return null;
        string s = m.Groups[1].Value;
        if (!Regex.IsMatch(s, @"^[A-Z][a-z'’]*( [^ ]+)+[.?!]$"))
            return null;
        string before = t[Math.Max(0, from - 40)..from].TrimEnd();
        if (before.EndsWith("==") || before.EndsWith("!=") || Regex.IsMatch(before, @"\b(T|F|N|Code|Link|Bold|English)\($|\b(T|F|N)\([^()]*,$"))
            return null;
        return s.Replace("\\\"", "\"");
    }

    // The strings in an @( ) expression that are text: not compared (x == "ct"), not a key (=> after), and not an argument
    // of a call (T("..."), Format.X("..."), string.Join(", ", ...))
    private static IEnumerable<string> Strings(string expression)
    {
        if (expression.Contains("$\""))
            yield break;
        foreach (Match m in Literal.Matches(expression))
        {
            string before = expression[..m.Index].TrimEnd(), after = expression[(m.Index + m.Length)..].TrimStart();
            if (before.EndsWith("==") || before.EndsWith("!=") || before.EndsWith(" is") || before.EndsWith(" or") || before.EndsWith(" and")
                || after.StartsWith("=>") || after.StartsWith("==") || after.StartsWith("!=") || after.StartsWith("or ") || after.StartsWith("and ")
                || Pattern(expression, m.Index + m.Length))
                continue;
            if (m.Groups[1].Value.Any(char.IsLetter) && !InCall(expression, m.Index))
                yield return m.Groups[1].Value.Replace("\\\"", "\"");
        }
    }

    // Whether a string ends inside a switch arm's tuple pattern: ("bans", "active") => ...
    private static bool Pattern(string expression, int from)
    {
        int depth = 0;
        for (int i = from; i < expression.Length; i++)
        {
            char c = expression[i];
            if (c == '"')
            {
                for (i++; i < expression.Length && expression[i] != '"'; i++)
                    if (expression[i] == '\\')
                        i++;
            }
            else if (c == '(') depth++;
            else if (c == ')' && depth-- == 0) return expression[(i + 1)..].TrimStart().StartsWith("=>");
            else if (c is ';' or '?' or ':' || (c == ',' && depth < 0)) return false;
        }
        return false;
    }

    // Whether a place in an expression is inside a call's brackets, Name(...), rather than plain brackets, (x ? "a" : "b")
    private static bool InCall(string arg, int index)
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
}
