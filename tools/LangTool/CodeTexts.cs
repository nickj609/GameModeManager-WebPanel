using System.Text;
using System.Text.RegularExpressions;

// English that a page's C# (Pages/**/*.cs) hands to the page without T(), F() or N(), so it shows in English in every
// language. A hint, not a proof, so check only warns. It looks at strings where they reach a page:
//   - a member or argument named for what people read: Label, Title, Text, Hint, Error, Message, Problem ... = "..."
//   - TempData["..."] and ViewData["Title"]
//   - a command's or a form's answer: CommandResult(ok, "..."), Done("..."), Refused("...")
//   - two words or more given to a new record or object: new Hit("/", "Manage Game", $"Page · {server}", "crosshair")
// A string that's one of en.json's keys counts as translated where it's shown (T(item.Label)), as the sidebar's labels
// are; names and code (Razor.AsIs) stay as they are
internal static class CodeTexts
{
    public sealed record Found(int Line, string Text);

    private sealed class Frame
    {
        public char Open;
        public string Name = "";   // The call before "(": "T", "Done", "new Hit", "new" for a target-typed new(...)
        public int Arg;            // Which argument the reader is in
    }

    private static readonly HashSet<string> Translators = new(StringComparer.Ordinal) { "T", "F", "N", "Code", "Link", "Bold" };
    private static readonly HashSet<string> Answers = new(StringComparer.Ordinal) { "CommandResult", "Done", "Refused" };
    private static readonly Regex Member = new(@"\b(label|title|text|hint|error|message|problem|detail|note|tooltip|placeholder|empty|reason|summary|description|heading|caption|sent|toast)\s*[:=]\s*$", RegexOptions.IgnoreCase);
    private static readonly Regex Data = new(@"\b(TempData\[[^\]]*\]|ViewData\[""Title""\])\s*=\s*$");

    public static List<Found> Find(string code, Func<string, bool> isKey)
    {
        var found = new List<Found>();
        var frames = new List<Frame>();
        int n = code.Length;
        for (int i = 0; i < n;)
        {
            char c = code[i];
            if (c == '/' && i + 1 < n && code[i + 1] == '/')
            {
                while (i < n && code[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < n && code[i + 1] == '*')
            {
                int end = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                continue;
            }
            if (c == '\'')   // A char, which may be '"'
            {
                for (i++; i < n && code[i] != '\''; i++)
                    if (code[i] == '\\')
                        i++;
                i++;
                continue;
            }
            if (c == '"' || (c is '$' or '@' && Opens(code, i)))
            {
                int start = i;
                string text = Read(code, ref i, out bool holes);
                if (Shown(code, start, i, text, holes, frames, isKey))
                    found.Add(new(1 + code.AsSpan(0, start).Count('\n'), text));
                continue;
            }
            if (c is '(' or '[' or '{')
                frames.Add(new Frame { Open = c, Name = c == '(' ? NameBefore(code, i) : "" });
            else if (c is ')' or ']' or '}')
            {
                if (frames.Count > 0)
                    frames.RemoveAt(frames.Count - 1);
            }
            else if (c == ',' && frames.Count > 0)
                frames[^1].Arg++;
            i++;
        }
        return found;
    }

    // A string's prefix ($, @, $@, @$) and its quote
    private static bool Opens(string code, int i)
    {
        int j = i;
        while (j < code.Length && code[j] is '$' or '@')
            j++;
        return j > i && j - i <= 2 && j < code.Length && code[j] == '"';
    }

    // A string from its prefix to past its closing quote; an interpolated one with each {hole} as "{}"
    private static string Read(string code, ref int i, out bool holes)
    {
        bool interpolated = false, verbatim = false;
        for (; code[i] != '"'; i++)
        {
            interpolated |= code[i] == '$';
            verbatim |= code[i] == '@';
        }
        holes = interpolated;
        var text = new StringBuilder();
        int n = code.Length;
        for (i++; i < n; i++)
        {
            char c = code[i];
            if (c == '"')
            {
                if (verbatim && i + 1 < n && code[i + 1] == '"') { text.Append('"'); i++; continue; }
                i++;
                break;
            }
            if (c == '\\' && !verbatim && i + 1 < n) { text.Append(code[++i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', var e => e }); continue; }
            if (interpolated && c == '{')
            {
                if (i + 1 < n && code[i + 1] == '{') { text.Append('{'); i++; continue; }
                // The hole's expression, to its own closing brace: brackets and strings inside it are skipped over
                int depth = 0;
                for (i++; i < n; i++)
                {
                    char h = code[i];
                    if (h == '"' || (h is '$' or '@' && Opens(code, i))) { Read(code, ref i, out _); i--; continue; }
                    if (h == '\'') { for (i++; i < n && code[i] != '\''; i++) if (code[i] == '\\') i++; continue; }
                    if (h is '(' or '[' or '{') depth++;
                    else if (h is ')' or ']') depth--;
                    else if (h == '}' && depth-- == 0) break;
                }
                text.Append("{}");
                continue;
            }
            if (interpolated && c == '}' && i + 1 < n && code[i + 1] == '}') { text.Append('}'); i++; continue; }
            text.Append(c);
        }
        return text.ToString();
    }

    // The name of the call whose "(" is at i: "Done", "Lang.T" as "T", "new Hit", or "new" for new(...)
    private static string NameBefore(string code, int i)
    {
        int end = i;
        while (end > 0 && char.IsWhiteSpace(code[end - 1])) end--;
        int start = end;
        while (start > 0 && (char.IsLetterOrDigit(code[start - 1]) || code[start - 1] is '_' or '.')) start--;
        string name = code[start..end];
        name = name[(name.LastIndexOf('.') + 1)..];
        if (name == "new")
            return "new";
        int before = start;
        while (before > 0 && char.IsWhiteSpace(code[before - 1])) before--;
        return before >= 3 && code.AsSpan(before - 3, 3).SequenceEqual("new") ? "new " + name : name;
    }

    // Whether a string reaches the page as it is
    private static bool Shown(string code, int start, int end, string text, bool holes, List<Frame> frames, Func<string, bool> isKey)
    {
        if (frames.Any(f => f.Open == '(' && Translators.Contains(f.Name)) || !Words(text) || isKey(text))
            return false;
        string before = code[Math.Max(0, start - 160)..start];
        string after = code[end..Math.Min(code.Length, end + 4)].TrimStart();
        if (after.StartsWith("=>") || after.StartsWith("==") || after.StartsWith("!="))
            return false;   // A value compared or switched on, not shown
        if (Data.IsMatch(before) || Member.IsMatch(before))
            return true;
        Frame? call = frames.LastOrDefault(f => f.Open == '(');
        if (call == null || !ReferenceEquals(call, frames[^1]))
            return false;
        if (Answers.Contains(call.Name))
            return call.Name != "CommandResult" || call.Arg >= 1;
        // Built from words: a label of two words or more, or words with values in them
        bool built = call.Name == "new" || (call.Name.StartsWith("new ") && !call.Name.EndsWith("Exception") && call.Name is not ("new Regex" or "new StringBuilder" or "new Uri"));
        return built && (holes || Regex.IsMatch(text, @"\p{L}[\p{L}'’]*[ ,]+[\p{L}{]"));
    }

    // Words people read: a capital first, as the panel's texts have (not a key, a class, a path or an icon), and not only
    // names and code
    private static bool Words(string text)
    {
        string plain = text.Replace("{}", " ").Trim();
        return plain.Length > 1 && !plain.StartsWith('/') && !plain.Contains("://") && Regex.IsMatch(plain, @"^[^\p{L}]*\p{Lu}\p{Ll}")
            && !Razor.AsIs(plain);
    }
}
