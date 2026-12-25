using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using GmmPanel.Build;
using Microsoft.Extensions.FileProviders;

namespace GmmPanel.Tests;

// The Release build's own CSS and JavaScript (Build/StripAssets.cs): without comments and indentation, and otherwise the same
public sealed class StripAssetsTests
{
    private static string Strip(string name, string text) => Assets.Strip(name, text, out string? problem) ?? throw new InvalidOperationException(problem);

    [Theory]
    // Comments on their own lines, indentation, blank lines and Windows line ends go
    [InlineData("// one\r\n/* two\r\n   lines */\r\n\r\nvar a = 1;\r\n\tvar b = 2;   \r\n\r\n// end\r\n", "var a = 1;\nvar b = 2;\n")]
    // A comment behind or in front of code stays, and so does the line break a statement may end with
    [InlineData("a = b // why\n    // more\n    (c)", "a = b // why\n(c)\n")]
    [InlineData("return /* a\nb */ x", "return /* a\nb */ x\n")]
    [InlineData("  /* a */ x", "/* a */ x\n")]
    // What looks like a comment in a string, a template or a regular expression isn't one
    [InlineData("a = \"// no\";\n  b = '/* no'; // yes\nc = '*/'", "a = \"// no\";\nb = '/* no'; // yes\nc = '*/'\n")]
    [InlineData("a = 'one \\\n    // two';", "a = 'one \\\n    // two';\n")]
    [InlineData("a = `\n    // no\n\n    ${ b(`  /* no */ }`) }\n  `;\n    c", "a = `\n    // no\n\n    ${ b(`  /* no */ }`) }\n  `;\nc\n")]
    [InlineData("a.replace(/[/*'\"`]/g, '')\n  // yes\n  .b", "a.replace(/[/*'\"`]/g, '')\n.b\n")]
    [InlineData("if (a) /'\\//.test(b)\n  // yes\nreturn /`/", "if (a) /'\\//.test(b)\nreturn /`/\n")]
    // A division isn't a regular expression
    [InlineData("a = (b) / 2; // '\n  // yes\n  c = d[0] / e / f++ / 2;\n  g = x.return / 2; '/'", "a = (b) / 2; // '\nc = d[0] / e / f++ / 2;\ng = x.return / 2; '/'\n")]
    // A licence stays
    [InlineData("/*! MIT */\n  a", "/*! MIT */\na\n")]
    [InlineData("  /**\n   * @license MIT\n   */\n\n  a", "/**\n   * @license MIT\n   */\na\n")]
    public void Script(string text, string stripped) => Assert.Equal(stripped, Strip("a.js", text));

    [Theory]
    [InlineData("/* one */\n.a {\n\tcolor: red;   /* why */\n\n\t/* two\n\t   lines */\n\tmargin: 0 /* x */ 4px;\n}\n", ".a {\ncolor: red;\nmargin: 0 4px;\n}\n")]
    // A comment separates nothing: ".a/**/.b" is one element with both, ".a .b" isn't
    [InlineData(".a/* x */.b /* y */ .c{}", ".a/* x */.b .c{}\n")]
    [InlineData(".a::after { content: \"/* no */  '\"; } /* yes */ .b { content: '\\'/*' }", ".a::after { content: \"/* no */  '\"; } .b { content: '\\'/*' }\n")]
    [InlineData(".a { background: url(data:x/*no) } /* yes */\n.b { background: url( \"/*no*/\" ) }", ".a { background: url(data:x/*no) }\n.b { background: url( \"/*no*/\" ) }\n")]
    public void Css(string text, string stripped) => Assert.Equal(stripped, Strip("a.css", text));

    // Better its comments than a broken page: what can't be read for certain goes in as it is
    [Theory]
    [InlineData("a.js", "function a() {} /b/.test(c)")]
    [InlineData("a.js", "a = 'b\n'")]
    [InlineData("a.js", "a = `b ${ c `")]
    [InlineData("a.js", "a = { b: 1")]
    [InlineData("a.js", "a = 1 /* b")]
    [InlineData("a.js", "a = 1 } b")]
    [InlineData("a.css", ".a { content: \"b\n }")]
    [InlineData("a.css", ".a {} /* b")]
    public void Unsure(string name, string text)
    {
        Assert.Null(Assets.Strip(name, text, out string? problem));
        Assert.StartsWith("line ", problem);
    }

    public static TheoryData<string> Written()
    {
        var files = new TheoryData<string>();
        foreach (string path in Directory.EnumerateFiles(Root(), "*", SearchOption.AllDirectories).Where(p => p.EndsWith(".css") || p.EndsWith(".js")).Where(p => !p.EndsWith(".min.js")))
            files.Add(Path.GetRelativePath(Root(), path).Replace('\\', '/'));
        return files;
    }

    // Every file is read for certain, and keeps each word, mark, string and expression in order, with a space (in CSS) or a
    // line break (in JavaScript) between the same ones. Compared with other code than the build step's own
    [Theory]
    [MemberData(nameof(Written))]
    public void EveryFileSaysTheSame(string file)
    {
        string source = Normal(File.ReadAllText(Path.Combine(Root(), file))), stripped = Strip(file, source);

        Assert.Equal(Words(file, source), Words(file, stripped));
        Assert.True(stripped.Length < source.Length);
        if (!file.Contains("three/") && !source.Contains('`'))
            Assert.DoesNotContain(stripped.Split('\n'), line => Regex.IsMatch(line, @"^(\s|//|/\*)"));
        Assert.Equal(stripped, Strip(file, stripped));
    }

    // The panel serves exactly those, at the same addresses, and every other file byte for byte
    [Fact]
    public void TheBuildEmbedsThem()
    {
        var files = new ManifestEmbeddedFileProvider(typeof(StaticAssets).Assembly, "wwwroot");
#if DEBUG
        const bool release = false;
#else
        const bool release = true;
#endif
        foreach (string path in Directory.EnumerateFiles(Root(), "*", SearchOption.AllDirectories))
        {
            string file = Path.GetRelativePath(Root(), path).Replace('\\', '/');
            IFileInfo embedded = files.GetFileInfo(file);
            Assert.True(embedded.Exists, file);
            using var copy = new MemoryStream();
            using (Stream stream = embedded.CreateReadStream())
                stream.CopyTo(copy);
            bool written = (file.EndsWith(".css") || file.EndsWith(".js")) && !file.EndsWith(".min.js");
            byte[] expected = release && written ? Encoding.UTF8.GetBytes(Strip(file, File.ReadAllText(path))) : File.ReadAllBytes(path);
            Assert.True(expected.AsSpan().SequenceEqual(copy.ToArray()), file);
        }
    }

    // ---- ----

    private static readonly Regex ScriptWord = new("""
        (?<comment>//[^\n]*|/\*.*?\*/)
        |(?<space>\s+)
        |`(?:\\.|[^`\\])*`|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'
        |(?<=(?:^|[(,=:\[!&|?{;+]|\breturn)\s*)/(?:\\.|\[(?:\\.|[^\]\\\n])*\]|[^/\\\n\[])+/[a-z]*
        |[\w$]+|.
        """, RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace | RegexOptions.Compiled);

    private static readonly Regex CssWord = new("""
        (?<comment>/\*.*?\*/)
        |(?<space>\s+)
        |"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'
        |[\w-]+|.
        """, RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace | RegexOptions.Compiled);

    // Each word with what's in front of it: in CSS whether there's a space, in JavaScript whether there's a line break
    private static List<string> Words(string file, string text)
    {
        bool css = file.EndsWith(".css"), apart = false;
        var words = new List<string>();
        foreach (Match match in (css ? CssWord : ScriptWord).Matches(text))
        {
            if (match.Groups["comment"].Success || match.Groups["space"].Success)
                apart |= css ? match.Groups["space"].Success : match.Value.Contains('\n');
            else
            {
                words.Add((apart && words.Count > 0 ? "_" : "") + match.Value);
                apart = false;
            }
        }
        return words;
    }

    private static string Normal(string text) => text.Replace("\r\n", "\n");

    private static string Root()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "GmmPanel.slnx")))
            folder = folder.Parent;
        return Path.Combine(folder?.FullName ?? throw new DirectoryNotFoundException("GmmPanel.slnx isn't above " + AppContext.BaseDirectory), "src", "GmmPanel", "wwwroot");
    }
}
