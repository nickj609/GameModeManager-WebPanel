using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace GmmPanel.Data;

// An SVG logo, kept to shapes and text so it can be drawn inside the page (not as a picture): then it takes the theme's
// colours. currentColor is the text colour (white on dark, black on light); class="accent" fills with the accent colour
// and class="accent-stroke" strokes with it. Everything else is dropped: scripts, event handlers, styles, links out,
// embedded pictures and anything an <svg> doesn't need to draw a logo.
public static partial class SvgLogo
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";

    private static readonly HashSet<string> Elements = new()
    {
        "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "tspan", "title", "desc",
        "defs", "linearGradient", "radialGradient", "stop", "clipPath", "mask", "use", "symbol"
    };

    private static readonly HashSet<string> Attributes = new()
    {
        "id", "class", "viewBox", "preserveAspectRatio", "d", "x", "y", "x1", "y1", "x2", "y2", "cx", "cy", "r", "rx", "ry", "fx", "fy",
        "width", "height", "points", "transform", "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-opacity",
        "stroke-linecap", "stroke-linejoin", "stroke-miterlimit", "stroke-dasharray", "stroke-dashoffset", "opacity", "paint-order",
        "font-family", "font-size", "font-weight", "font-style", "letter-spacing", "word-spacing", "text-anchor",
        "dominant-baseline", "alignment-baseline", "dx", "dy", "textLength", "lengthAdjust", "offset", "stop-color", "stop-opacity",
        "gradientUnits", "gradientTransform", "spreadMethod", "clip-path", "clip-rule", "clipPathUnits", "mask", "maskUnits",
        "maskContentUnits", "href", "visibility", "display"
    };

    // Only a local reference ("url(#glow)", "#shape"); no other url, no script
    [GeneratedRegex(@"url\s*\(|javascript:|data:|expression|@import|<|>", RegexOptions.IgnoreCase)]
    private static partial Regex Unsafe();

    [GeneratedRegex(@"^url\(#[A-Za-z][\w-]*\)$")]
    private static partial Regex LocalUrl();

    [GeneratedRegex(@"^#[A-Za-z][\w-]*$")]
    private static partial Regex LocalHref();

    [GeneratedRegex(@"^[A-Za-z][\w-]*$")]
    private static partial Regex Id();

    // How deep the elements may nest: far more than any drawing program makes. Each level is a call of Element, and thousands
    // of them run out of stack, which nothing can catch: the whole panel would stop
    private const int MaxDepth = 100;

    // How many elements a drawing may repeat through <use>, masks and clip paths: ten in a row that each draw the one before
    // ten times are a few hundred bytes, and ten billion shapes for every visitor's browser
    private const long MaxRepeated = 10_000;

    private static XmlReader Reader(byte[] bytes) => XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true
    });

    // The cleaned SVG markup, or null when it isn't an SVG (or nothing drawable is left), nests deeper than MaxDepth
    // or repeats itself more than MaxRepeated
    public static string? Clean(byte[] bytes)
    {
        XDocument document;
        try
        {
            using (XmlReader levels = Reader(bytes))
                while (levels.Read())
                    if (levels.Depth > MaxDepth)
                        return null;
            using XmlReader reader = Reader(bytes);
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
        if (document.Root is not { } root || root.Name != Svg + "svg")
            return null;
        XElement clean = Element(root)!;
        // Sized by the page: a viewBox is needed to scale it, so make one from the width and height when it has none
        if (clean.Attribute("viewBox") == null && Number(root.Attribute("width")?.Value) is double w && Number(root.Attribute("height")?.Value) is double h)
            clean.SetAttributeValue("viewBox", $"0 0 {w.ToString(CultureInfo.InvariantCulture)} {h.ToString(CultureInfo.InvariantCulture)}");
        clean.SetAttributeValue("width", null);
        clean.SetAttributeValue("height", null);
        if (clean.Attribute("viewBox") == null || !clean.Descendants().Any(e => e.Name.LocalName is not ("title" or "desc" or "defs")))
            return null;
        if (Repeated(clean) is not (>= 0 and <= MaxRepeated))
            return null;
        clean.SetAttributeValue("role", "img");
        return clean.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement? Element(XElement source)
    {
        if (source.Name.Namespace != Svg || !Elements.Contains(source.Name.LocalName))
            return null;
        var element = new XElement(Svg + source.Name.LocalName);
        foreach (XAttribute attribute in source.Attributes())
        {
            string name = attribute.Name == XLink + "href" ? "href" : attribute.Name.Namespace == XNamespace.None ? attribute.Name.LocalName : "";
            if (!Attributes.Contains(name))
                continue;
            string value = attribute.Value.Trim();
            bool ok = name switch
            {
                "href" => LocalHref().IsMatch(value),
                "id" => Id().IsMatch(value),
                "class" => true,
                "fill" or "stroke" or "clip-path" or "mask" => LocalUrl().IsMatch(value) || !Unsafe().IsMatch(value),
                _ => !Unsafe().IsMatch(value)
            };
            if (name == "class")
                value = string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(c => c is "accent" or "accent-stroke"));
            if (ok && value.Length > 0 && value.Length <= 20000)
                element.SetAttributeValue(name, value);
        }
        foreach (XNode node in source.Nodes())
        {
            if (node is XElement child && Element(child) is { } kept)
                element.Add(kept);
            else if (node is XText text && source.Name.LocalName is "text" or "tspan" or "title" or "desc")
                element.Add(new XText(text.Value));
        }
        return element;
    }

    // How many elements are drawn besides the file's own, or null for a reference that leads back to itself, or a longer row of
    // them than any drawing has (each is a call here)
    private static long? Repeated(XElement root)
    {
        var byId = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (XElement element in root.DescendantsAndSelf())
            if ((string?)element.Attribute("id") is { } id)
                byId.TryAdd(id, element);
        var known = new Dictionary<XElement, long?>();   // null while it's being counted
        long? Drawn(XElement element, int depth)
        {
            if (known.TryGetValue(element, out long? before))
                return before;
            if (depth > 2 * MaxDepth)
                return null;
            known[element] = null;
            long all = 1;
            var parts = element.Elements().Concat(new[] { "href", "mask", "clip-path" }.Select(name => LocalId().Match((string?)element.Attribute(name) ?? ""))
                .Where(match => match.Success).Select(match => byId.GetValueOrDefault(match.Groups[1].Value)).OfType<XElement>());
            foreach (XElement part in parts)
            {
                if (Drawn(part, depth + 1) is not { } drawn)
                    return null;
                all = Math.Min(all + drawn, int.MaxValue);   // Far past the limit either way
            }
            known[element] = all;
            return all;
        }
        return Drawn(root, 0) - root.DescendantsAndSelf().LongCount();
    }

    [GeneratedRegex(@"^(?:url\()?#([A-Za-z][\w-]*)\)?$")]
    private static partial Regex LocalId();

    private static double? Number(string? value) =>
        double.TryParse((value ?? "").Replace("px", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && n > 0 ? n : null;

    // The same logo twice on a page (header and footer) needs its own ids each time, or the second's gradients point at the first
    public static string WithIds(string markup, string prefix) =>
        IdRef().Replace(markup, m => m.Groups[1].Value + prefix + "-" + m.Groups[2].Value);

    [GeneratedRegex(@"(id=""|url\(#|href=""#)([A-Za-z][\w-]*)")]
    private static partial Regex IdRef();
}
