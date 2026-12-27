using System.Text.Encodings.Web;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// The owner's rules lines: a little Markdown, and never HTML (Data/Markdown.cs)
public class MarkdownTests
{
    private static string Html(string? text)
    {
        using var writer = new StringWriter();
        Markdown.Inline(text).WriteTo(writer, HtmlEncoder.Default);
        return writer.ToString();
    }

    [Fact]
    public void EncodesHtml() =>
        Assert.Equal("&lt;script&gt;alert(1)&lt;/script&gt; &amp; &lt;img src=x onerror=alert(1)&gt;", Html("<script>alert(1)</script> & <img src=x onerror=alert(1)>"));

    [Fact]
    public void FormatsEmphasisAndCode() =>
        Assert.Equal("<strong>bold</strong>, <em>it</em>, <em>it</em>, <s>gone</s> and <code>&lt;b&gt;</code>", Html("**bold**, *it*, _it_, ~~gone~~ and `<b>`"));

    [Fact]
    public void LinksToPanelPagesAndOutsideSites() =>
        Assert.Equal("""<a href="/rules">Rules</a> and <a href="https://example.com/a?b=1&amp;c=2" target="_blank" rel="noopener noreferrer nofollow">site</a>""",
            Html("[Rules](/rules) and [site](https://example.com/a?b=1&c=2)"));

    // Only http(s) and the panel's own paths are links; anything else stays as typed
    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](data:text/html,hi)")]
    [InlineData("[x](//example.com)")]
    [InlineData("[x](/\\example.com)")]
    [InlineData("[x](/\\/example.com)")]
    [InlineData("[x](file:///etc/passwd)")]
    public void OtherLinksStayText(string text)
    {
        string html = Html(text);
        Assert.DoesNotContain("<a", html);
        Assert.StartsWith("[x](", html);
    }

    // What a browser takes for another site isn't one of the panel's paths, however it's written: it leaves tabs and line
    // breaks out, and reads a backslash as a slash. An encoded one is a character like any other
    [Theory]
    [InlineData("/", true)]
    [InlineData("/rules", true)]
    [InlineData("/stats?show=maps#top", true)]
    [InlineData("/%5Cexample.com", true)]
    [InlineData("/%2Fexample.com", true)]
    [InlineData("//example.com", false)]
    [InlineData("/\\example.com", false)]
    [InlineData("/\t/example.com", false)]
    [InlineData("/\r\n\\example.com", false)]
    [InlineData("\t//example.com", false)]
    [InlineData("\\\\example.com", false)]
    [InlineData("rules", false)]
    [InlineData("~/rules", false)]
    [InlineData("https://example.com", false)]
    [InlineData("", false)]
    public void OnlyAPathHereIsThePanelsOwn(string href, bool own) => Assert.Equal(own, Markdown.OwnPath(href));

    [Fact]
    public void LinksBareAddresses() =>
        Assert.Equal("""See <a href="https://example.com/x" target="_blank" rel="noopener noreferrer nofollow">https://example.com/x</a>.""", Html("See https://example.com/x."));

    // A quote in a bare address can't end the href and add an attribute
    [Fact]
    public void QuotesStayInsideTheHref()
    {
        string html = Html("https://example.com/\"onmouseover=\"alert(1)");
        Assert.DoesNotContain("\"onmouseover", html);
        Assert.Contains("&quot;onmouseover", html);
    }

    // The characters it uses as placeholders are dropped from the text first
    [Fact]
    public void IgnoresPlaceholderCharacters() => Assert.Equal("0", Html("\u00020\u0002"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void EmptyIsNothing(string? text) => Assert.Equal("", Html(text));
}
