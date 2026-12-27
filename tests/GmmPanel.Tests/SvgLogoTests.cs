using System.Text;
using System.Xml.Linq;
using GmmPanel.Data;

namespace GmmPanel.Tests;

// The uploaded SVG logo, drawn inside every page: only shapes and text may survive (Data/SvgLogo.cs)
public class SvgLogoTests
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    private static string? Clean(string svg) => SvgLogo.Clean(Encoding.UTF8.GetBytes(svg));

    [Fact]
    public void KeepsShapesAndSizesThemByViewBox()
    {
        XElement svg = XElement.Parse(Clean("""<svg xmlns="http://www.w3.org/2000/svg" width="64px" height="32"><path d="M0 0h10v10z" fill="currentColor"/></svg>""")!);
        Assert.Equal("0 0 64 32", (string?)svg.Attribute("viewBox"));
        Assert.Null(svg.Attribute("width"));
        Assert.Null(svg.Attribute("height"));
        Assert.Equal("img", (string?)svg.Attribute("role"));
        XElement path = Assert.Single(svg.Elements(Svg + "path"));
        Assert.Equal("M0 0h10v10z", (string?)path.Attribute("d"));
        Assert.Equal("currentColor", (string?)path.Attribute("fill"));
    }

    [Fact]
    public void DropsScriptsHandlersStylesAndOutsideLinks()
    {
        string? clean = Clean("""
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 10 10" onload="alert(1)">
              <script>alert(1)</script>
              <style>path { fill: red }</style>
              <foreignObject><div xmlns="http://www.w3.org/1999/xhtml">x</div></foreignObject>
              <image href="https://example.com/a.png" width="10" height="10"/>
              <a href="javascript:alert(1)"><path d="M0 0h1v1z"/></a>
              <path d="M0 0h5v5z" style="fill:red" onclick="alert(1)" fill="url(https://example.com/x)"/>
              <use xlink:href="https://example.com/x.svg#a"/>
              <use xlink:href="#shape"/>
            </svg>
            """);
        Assert.NotNull(clean);
        foreach (string gone in new[] { "script", "alert", "style", "foreignObject", "image", "example.com", "<a ", "onclick", "onload" })
            Assert.DoesNotContain(gone, clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"#shape\"", clean);
    }

    // A few hundred bytes that each draw the one before ten times are billions of shapes for a visitor's browser: refused, as a
    // reference that leads back to itself is. A drawing that repeats a shape as drawing programs do is fine, and so is a large one
    [Fact]
    public void RefusesADrawingThatRepeatsItselfEndlessly()
    {
        const string Start = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10">""";
        string Row(string reference, int levels, int times) => Start + """<g id="a0"><path d="M0 0h1v1z"/></g>"""
            + string.Concat(Enumerable.Range(1, levels).Select(i => $"<g id=\"a{i}\">{string.Concat(Enumerable.Repeat(string.Format(reference, i - 1), times))}</g>")) + "</svg>";
        Assert.Null(Clean(Row("""<use href="#a{0}"/>""", 10, 10)));
        Assert.Null(Clean(Row("""<path d="M0 0h1v1z" mask="url(#a{0})"/>""", 10, 10)));
        Assert.Null(Clean(Row("""<path d="M0 0h1v1z" clip-path="url(#a{0})"/>""", 10, 10)));
        Assert.Null(Clean(Row("""<use href="#a{0}"/>""", 20000, 1)));   // Not out of stack either
        Assert.Null(Clean(Start + """<g id="a"><use href="#b"/></g><g id="b"><use href="#a"/></g></svg>"""));
        Assert.NotNull(Clean(Row("""<use href="#a{0}"/>""", 3, 10)));
        Assert.NotNull(Clean(Start + """<path id="a" d="M0 0h1v1z"/>""" + string.Concat(Enumerable.Repeat("""<use href="#a"/>""", 500)) + "</svg>"));
        Assert.NotNull(Clean(Start + string.Concat(Enumerable.Repeat("""<path d="M0 0h1v1z"/>""", 15000)) + "</svg>"));
    }

    // Gradients and clip paths by id stay: url(#id) is the only url allowed
    [Fact]
    public void KeepsLocalReferences()
    {
        string? clean = Clean("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1 1"><defs><linearGradient id="glow"><stop offset="0" stop-color="#fff"/></linearGradient></defs><path d="M0 0h1v1z" fill="url(#glow)"/></svg>""");
        Assert.Contains("fill=\"url(#glow)\"", clean);
        Assert.Contains("id=\"glow\"", clean);
    }

    // Only the theme's two classes stay, so a logo can't borrow the page's own styles
    [Fact]
    public void KeepsOnlyTheAccentClasses()
    {
        XElement svg = XElement.Parse(Clean("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1 1"><path class="accent btn hidden" d="M0 0h1v1z"/><path class="sr-only" d="M0 0h1v1z"/></svg>""")!);
        Assert.Equal(new string?[] { "accent", null }, svg.Elements().Select(path => (string?)path.Attribute("class")));
    }

    // Entities could read files or use up memory: a DTD isn't read at all
    [Fact]
    public void RefusesADoctype() =>
        Assert.Null(Clean("""<?xml version="1.0"?><!DOCTYPE svg [<!ENTITY x "boom">]><svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1 1"><text>&x;</text></svg>"""));

    // Thousands of groups in each other ran the panel out of stack, which ends it for everyone: refused before any is walked.
    // As many as a drawing program could make stay
    [Fact]
    public void RefusesGroupsNestedWithoutEnd()
    {
        static string Nested(int groups) => $"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1 1">{string.Concat(Enumerable.Repeat("<g>", groups))}<path d="M0 0h1v1z"/>{string.Concat(Enumerable.Repeat("</g>", groups))}</svg>""";
        Assert.Contains("<path", Clean(Nested(90)));
        Assert.Null(Clean(Nested(101)));
        Assert.Null(Clean(Nested(100_000)));
    }

    [Theory]
    [InlineData("not xml")]
    [InlineData("""<html><body/></html>""")]
    [InlineData("""<svg viewBox="0 0 1 1"><path d="M0 0h1v1z"/></svg>""")]                                      // Not in the SVG namespace
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><path d="M0 0h1v1z"/></svg>""")]                     // No size: no viewBox, width or height
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1 1"><title>Only a title</title></svg>""")]   // Nothing to draw
    public void RefusesWhatIsntALogo(string svg) => Assert.Null(Clean(svg));

    // The header's and the footer's copy of a logo each get their own ids
    [Fact]
    public void WithIdsPrefixesIdsAndReferences() =>
        Assert.Equal("""<svg><linearGradient id="top-g"/><path fill="url(#top-g)"/><use href="#top-g"/></svg>""",
            SvgLogo.WithIds("""<svg><linearGradient id="g"/><path fill="url(#g)"/><use href="#g"/></svg>""", "top"));
}
