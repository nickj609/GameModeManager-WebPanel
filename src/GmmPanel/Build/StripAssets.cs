#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace GmmPanel.Build;

// A build step, not part of the panel (GmmPanel.csproj compiles it while a Release build runs): takes the comments, the
// indentation and the blank lines out of wwwroot's own CSS and JavaScript before they go into the executable, so visitors
// don't download them. The files in wwwroot stay as they are, and Development serves those.
//
// It's no minifier: every string, template, regular expression and name goes through unchanged, and so does each line break
// JavaScript could need between two statements. In JavaScript only comments on lines of their own go. A comment that starts
// with /*! or has @license or @preserve in it stays. A file it can't read for certain goes in as it is.
public static class Assets
{
    private enum Kind { Space, Comment, Code }

    private readonly struct Piece
    {
        public Piece(Kind kind, string text) { Kind = kind; Text = text; }
        public Kind Kind { get; }
        public string Text { get; }
    }

    // Null, with the reason, when the file can't be read for certain
    public static string? Strip(string name, string text, out string? problem)
    {
        // Both languages read every line end as \n, in their strings and templates too
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        try
        {
            problem = null;
            return name.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ? Css(text) : Script(text);
        }
        catch (FormatException unsure)
        {
            problem = unsure.Message;
            return null;
        }
    }

    private static bool Kept(string comment) =>
        comment.StartsWith("/*!", StringComparison.Ordinal) || comment.Contains("@license") || comment.Contains("@preserve");

    private static FormatException Unsure(string text, int at, string what)
    {
        int line = 1;
        for (int i = 0; i < at && i < text.Length; i++)
            if (text[i] == '\n')
                line++;
        return new FormatException($"line {line}: {what}");
    }

    // ---- CSS ----

    private static string Css(string text)
    {
        var result = new StringBuilder(text.Length);
        var gap = new List<Piece>();
        bool started = false;
        foreach (Piece piece in CssPieces(text))
        {
            if (piece.Kind != Kind.Code)
            {
                gap.Add(piece);
                continue;
            }
            if (started)
                result.Append(CssGap(gap));
            gap.Clear();
            started = true;
            result.Append(piece.Text);
        }
        return result.Append('\n').ToString();
    }

    // What goes between two pieces of CSS: one white space where there was any, as a comment itself separates nothing
    // (".a/* */.b" is ".a.b"). A comment with no space beside it can still keep two words apart, so that one stays
    private static string CssGap(List<Piece> gap)
    {
        bool space = false, line = false;
        var comments = new StringBuilder();
        foreach (Piece piece in gap)
        {
            if (piece.Kind == Kind.Comment)
                comments.Append(piece.Text);
            else
            {
                space = true;
                line |= piece.Text.Contains("\n");
            }
        }
        return line ? "\n" : space ? " " : comments.ToString();
    }

    private static IEnumerable<Piece> CssPieces(string text)
    {
        int at = 0;
        while (at < text.Length)
        {
            int start = at;
            char c = text[at];
            if (IsSpace(c))
            {
                while (at < text.Length && IsSpace(text[at]))
                    at++;
                yield return new Piece(Kind.Space, text.Substring(start, at - start));
            }
            else if (c == '/' && At(text, at + 1) == '*')
            {
                at = CommentEnd(text, at);
                string comment = text.Substring(start, at - start);
                yield return new Piece(Kept(comment) ? Kind.Code : Kind.Comment, comment);
            }
            else
            {
                if (c is '"' or '\'')
                    at = StringEnd(text, at);
                else if (c == '\\')
                    at += 2;
                else if (IsWord(c))
                {
                    while (at < text.Length && (IsWord(text[at]) || text[at] is '-' or '\\'))
                        at += text[at] == '\\' ? 2 : 1;
                    // url(...) without quotes: everything up to the bracket is the address, a /* in it too
                    if (text.Substring(start, Math.Min(at, text.Length) - start).Equals("url", StringComparison.OrdinalIgnoreCase) && At(text, at) == '(')
                    {
                        int inside = at + 1;
                        while (inside < text.Length && IsSpace(text[inside]))
                            inside++;
                        if (At(text, inside) is '"' or '\'')
                            at++;
                        else
                        {
                            while (at < text.Length && text[at] != ')')
                                at += text[at] == '\\' ? 2 : 1;
                            at++;
                        }
                    }
                }
                else
                    at++;
                if (at > text.Length)
                    throw Unsure(text, start, "the file ends inside this");
                yield return new Piece(Kind.Code, text.Substring(start, at - start));
            }
        }
    }

    // ---- JavaScript ----

    private static string Script(string text)
    {
        if (text.IndexOf('\u2028') >= 0 || text.IndexOf('\u2029') >= 0)
            throw new FormatException("a U+2028 or U+2029 line end");
        var pieces = new List<Piece>();
        ScriptPieces(text, 0, pieces);

        var result = new StringBuilder(text.Length);
        var gap = new List<Piece>();
        bool started = false;
        foreach (Piece piece in pieces)
        {
            if (piece.Kind != Kind.Code)
            {
                gap.Add(piece);
                continue;
            }
            result.Append(ScriptGap(gap, started, ended: false));
            gap.Clear();
            started = true;
            result.Append(piece.Text);
        }
        return result.Append(ScriptGap(gap, started, ended: true)).Append('\n').ToString();
    }

    // What goes between two pieces of JavaScript: the end of the first one's line (with the comment there), a line break if
    // there was one, and the start of the next one's line without its indentation. The lines between hold only comments
    private static string ScriptGap(List<Piece> gap, bool started, bool ended)
    {
        var lines = new List<string> { "" };
        foreach (Piece piece in gap)
        {
            string[] parts = piece.Kind == Kind.Comment ? new[] { piece.Text } : piece.Text.Split('\n');
            lines[lines.Count - 1] += parts[0];
            for (int i = 1; i < parts.Length; i++)
                lines.Add(parts[i]);
        }
        string first = started ? lines[0] : "", last = ended ? "" : lines[lines.Count - 1];
        if (lines.Count == 1)
            return started && ended ? first.TrimEnd() : started ? first : last.TrimStart();
        return first.TrimEnd() + (started && !ended ? "\n" : "") + last.TrimStart();
    }

    // Reads code from "at" into pieces (null: only finds the end). Inside a template's ${ } it stops at the closing bracket
    // and returns its place; a whole file has no closing bracket left over
    private static int ScriptPieces(string text, int at, List<Piece>? pieces)
    {
        // What a / after the last piece is: the start of a regular expression, or a division
        const int Regex = 0, Divide = 1, Either = 2;
        int slash = Regex;
        int braces = 0;
        var brackets = new Stack<int>();    // For each open "(": what a / after its ")" is. After if (...) a statement follows
        string word = "";                   // The last name or keyword, "" after anything else
        bool member = false;                // It came after a dot: x.return is a name

        while (at < text.Length)
        {
            int start = at;
            char c = text[at], next = At(text, at + 1);
            if (IsScriptSpace(c))
            {
                while (at < text.Length && IsScriptSpace(text[at]))
                    at++;
                pieces?.Add(new Piece(Kind.Space, text.Substring(start, at - start)));
                continue;
            }
            if (c == '/' && next is '/' or '*')
            {
                if (next == '/')
                    at = text.IndexOf('\n', at) is var end and >= 0 ? end : text.Length;
                else
                    at = CommentEnd(text, at);
                string comment = text.Substring(start, at - start);
                pieces?.Add(new Piece(Kept(comment) ? Kind.Code : Kind.Comment, comment));
                continue;
            }

            string before = word;
            word = "";
            if (c is '"' or '\'')
            {
                at = StringEnd(text, at);
                slash = Divide;
            }
            else if (c == '`')
            {
                at = TemplateEnd(text, at);
                slash = Divide;
            }
            else if (c == '/' && slash == Either)
                throw Unsure(text, at, "a / that could be a division or a regular expression");
            else if (c == '/' && slash == Regex)
            {
                at = RegexEnd(text, at);
                slash = Divide;
            }
            else if (char.IsDigit(c) || (c == '.' && char.IsDigit(next)))
            {
                while (at < text.Length && (IsWord(text[at]) || text[at] == '.'))
                    at++;
                slash = Divide;
            }
            else if (IsWord(c) || c is '$' or '#' or '\\')
            {
                while (at < text.Length && (IsWord(text[at]) || text[at] is '$' or '#' or '\\'))
                    at++;
                word = member ? "." : text.Substring(start, at - start);
                slash = word is "return" or "typeof" or "case" or "in" or "of" or "delete" or "void" or "throw" or "new"
                    or "instanceof" or "else" or "do" or "yield" or "await" or "default" or "extends" ? Regex : Divide;
            }
            else
            {
                at++;
                if (c == '<' && string.CompareOrdinal(text, start, "<!--", 0, 4) == 0)
                    throw Unsure(text, start, "a <!-- comment");
                if (c == '.' && next == '.')
                {
                    at = start + 3;   // ...
                    slash = Regex;
                }
                else if (c is '+' or '-' && next == c)
                    at++;   // i++ / 2 is a division: what a / means stays as it was before the ++
                else if (c == '(')
                {
                    brackets.Push(before is "if" or "while" or "for" or "with" ? Regex : before == "await" ? Either : Divide);
                    slash = Regex;
                }
                else if (c == ')')
                    slash = brackets.Count > 0 ? brackets.Pop() : throw Unsure(text, start, "a ) with no (");
                else if (c == ']')
                    slash = Divide;
                else if (c == '{')
                {
                    braces++;
                    slash = Regex;
                }
                else if (c == '}')
                {
                    if (--braces < 0)
                        return pieces == null ? start : throw Unsure(text, start, "a } with no {");
                    slash = Either;
                }
                else
                    slash = Regex;
            }
            member = c == '.' && at == start + 1;
            pieces?.Add(new Piece(Kind.Code, text.Substring(start, at - start)));
        }
        if (pieces == null || braces > 0)
            throw Unsure(text, at, "the file ends before a }");
        return at;
    }

    // `...`, with any code in its ${ }: one piece, as every space in it counts
    private static int TemplateEnd(string text, int start)
    {
        for (int at = start + 1; at < text.Length; at++)
        {
            if (text[at] == '\\')
                at++;
            else if (text[at] == '`')
                return at + 1;
            else if (text[at] == '$' && At(text, at + 1) == '{')
                at = ScriptPieces(text, at + 2, null);
        }
        throw Unsure(text, start, "a template that doesn't end");
    }

    // /.../flags: a / inside [ ] doesn't end it
    private static int RegexEnd(string text, int start)
    {
        bool set = false;
        for (int at = start + 1; at < text.Length && text[at] != '\n'; at++)
        {
            if (text[at] == '\\')
                at++;
            else if (text[at] == '[')
                set = true;
            else if (text[at] == ']')
                set = false;
            else if (text[at] == '/' && !set)
            {
                at++;
                while (at < text.Length && IsWord(text[at]))
                    at++;
                return at;
            }
        }
        throw Unsure(text, start, "a regular expression that doesn't end");
    }

    // ---- Both ----

    private static int StringEnd(string text, int start)
    {
        for (int at = start + 1; at < text.Length && text[at] != '\n'; at++)
        {
            if (text[at] == '\\')
                at++;   // An escaped line end too: the string goes on
            else if (text[at] == text[start])
                return at + 1;
        }
        throw Unsure(text, start, "a string that doesn't end");
    }

    private static int CommentEnd(string text, int start)
    {
        int end = text.IndexOf("*/", start + 2, StringComparison.Ordinal);
        return end < 0 ? throw Unsure(text, start, "a comment that doesn't end") : end + 2;
    }

    private static char At(string text, int at) => at < text.Length ? text[at] : '\0';
    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\f';
    private static bool IsScriptSpace(char c) => IsSpace(c) || c is '\v' or '\u00a0' or '\ufeff';
    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_' || c > '\u007f';
}

#if !TESTS
// The build step itself: writes each file's stripped copy under Folder, and gives the build those to embed instead, under
// the same names
public sealed class StripAssets : Microsoft.Build.Utilities.Task
{
    [Microsoft.Build.Framework.Required]
    public Microsoft.Build.Framework.ITaskItem[] Files { get; set; } = Array.Empty<Microsoft.Build.Framework.ITaskItem>();

    [Microsoft.Build.Framework.Required]
    public string Folder { get; set; } = "";

    [Microsoft.Build.Framework.Output]
    public Microsoft.Build.Framework.ITaskItem[] Stripped { get; set; } = Array.Empty<Microsoft.Build.Framework.ITaskItem>();

    public override bool Execute()
    {
        var stripped = new List<Microsoft.Build.Framework.ITaskItem>();
        foreach (Microsoft.Build.Framework.ITaskItem file in Files)
        {
            string text = File.ReadAllText(file.ItemSpec);
            string? result = Assets.Strip(file.ItemSpec, text, out string? problem);
            if (result == null)
                Log.LogMessage(Microsoft.Build.Framework.MessageImportance.High, "{0} goes in with its comments, {1}", file.ItemSpec, problem);
            string copy = Path.Combine(Folder, file.ItemSpec);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            // Only when it's another text, so a build with nothing new compiles nothing
            if (!File.Exists(copy) || File.ReadAllText(copy) != (result ?? text))
                File.WriteAllText(copy, result ?? text, new UTF8Encoding(false));
            // Link: the address it's served at, as the original's
            stripped.Add(new Microsoft.Build.Utilities.TaskItem(copy, new Dictionary<string, string> { ["Link"] = file.ItemSpec }));
        }
        Stripped = stripped.ToArray();
        return !Log.HasLoggedErrors;
    }
}
#endif
