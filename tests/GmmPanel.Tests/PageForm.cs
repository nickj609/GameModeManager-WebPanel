using System.Net;
using System.Text.RegularExpressions;

namespace GmmPanel.Tests;

// A form as a page drew it, filled in and sent as a browser would: the fields it has, what each holds, and nothing it
// doesn't have. So a test finds out when a form and the handler it posts to don't agree
internal sealed partial class PageForm
{
    private readonly List<(string Name, string Value)> _fields = new();
    public string Html { get; }
    public string Action { get; }

    // The form whose tag has all of the marks (part of its action, its id), and what's outside it with form="its id".
    // has: something in the form itself, where several are alike (one per server, one per link)
    public PageForm(string page, string mark, string has = "")
    {
        Match form = Form().Matches(page).FirstOrDefault(f => f.Groups["tag"].Value.Contains(mark) && f.Value.Contains(has))
            ?? throw new InvalidOperationException($"No form with {mark} and {has}");
        Html = form.Value;
        Action = WebUtility.HtmlDecode(Attribute(form.Groups["tag"].Value, "action") ?? "");
        string id = Attribute(form.Groups["tag"].Value, "id") ?? "";
        IEnumerable<Match> controls = Control().Matches(Html);
        if (id.Length > 0)
            controls = controls.Concat(Control().Matches(page).Where(c => Attribute(c.Groups["tag"].Value, "form") == id));
        foreach (Match control in controls)
        {
            string tag = control.Groups["tag"].Value;
            if (Attribute(tag, "name") is not { Length: > 0 } name || name.StartsWith("__") || tag.StartsWith("button"))
                continue;
            string type = Attribute(tag, "type") ?? "";
            string? value = tag.StartsWith("textarea") ? WebUtility.HtmlDecode(control.Groups["inside"].Value).TrimStart('\r', '\n')
                : tag.StartsWith("select") ? Picked(control.Groups["inside"].Value)
                : type is "file" || (type is "checkbox" or "radio" && !Checked().IsMatch(tag)) ? null
                : WebUtility.HtmlDecode(Attribute(tag, "value") ?? (type is "checkbox" ? "on" : ""));
            if (value != null)
                _fields.Add((name, value));
        }
    }

    public string? this[string name] => _fields.Where(f => f.Name == name).Select(f => f.Value).FirstOrDefault();
    public bool Has(string name) => _fields.Any(f => f.Name == name);

    // A field typed into, a list picked from, a box ticked; null: the box unticked
    public PageForm With(string name, string? value)
    {
        int at = _fields.FindIndex(f => f.Name == name);
        if (at >= 0)
            _fields.RemoveAt(at);
        if (value != null)
            _fields.Insert(Math.Max(at, 0), (name, value));
        return this;
    }

    public string Body => string.Join('&', _fields.Select(f => $"{Uri.EscapeDataString(f.Name)}={Uri.EscapeDataString(f.Value)}"));

    private static string Picked(string options)
    {
        var all = Option().Matches(options);
        Match? picked = all.FirstOrDefault(o => Selected().IsMatch(o.Groups["tag"].Value)) ?? all.FirstOrDefault();
        return picked == null ? "" : WebUtility.HtmlDecode(Attribute(picked.Groups["tag"].Value, "value") ?? picked.Groups["text"].Value);
    }

    private static string? Attribute(string tag, string name) =>
        Regex.Match(tag, $"\\s{name}=\"([^\"]*)\"") is { Success: true } found ? found.Groups[1].Value : null;

    [GeneratedRegex("<(?<tag>form\\b[^>]*)>.*?</form>", RegexOptions.Singleline)]
    private static partial Regex Form();
    [GeneratedRegex("<(?<tag>(?:textarea|select)\\b[^>]*)>(?<inside>.*?)</(?:textarea|select)>|<(?<tag>input\\b[^>]*)>", RegexOptions.Singleline)]
    private static partial Regex Control();
    [GeneratedRegex("<(?<tag>option\\b[^>]*)>(?<text>[^<]*)")]
    private static partial Regex Option();
    [GeneratedRegex("\\schecked\\b")]
    private static partial Regex Checked();
    [GeneratedRegex("\\sselected\\b")]
    private static partial Regex Selected();
}
