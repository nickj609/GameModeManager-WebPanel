using System.Text.Json;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// Site settings, Appearance: the look as a theme file, to keep a copy or share it with another panel. Only how it looks:
// not the site's name, texts, logos, backgrounds (they're files of its own) or language.
public partial class SiteModel
{
    // Version 1. Unknown fields are ignored and missing ones keep the panel's own, so later versions still load here
    public sealed class ThemeFile
    {
        public int Version { get; set; } = 1;
        public string Theme { get; set; } = "auto";
        public string Accent { get; set; } = "";
        public string Warn { get; set; } = "";
        public string Surface { get; set; } = "";
        public string Bars { get; set; } = "";
        public string BarsLight { get; set; } = "";
        public string Page { get; set; } = "";
        public int BarsOpacity { get; set; } = 100;
        public int PageOpacity { get; set; } = 90;
        public string Font { get; set; } = "condensed";
        public int LogoHeight { get; set; } = 31;
        public int Radius { get; set; } = 8;
        public string Pattern { get; set; } = "dots";
        public int PatternStrength { get; set; } = 6;
        public int Dim { get; set; } = 5;
        public bool Motion { get; set; } = true;
        public bool ServerMaps { get; set; } = true;
    }

    private static readonly JsonSerializerOptions ThemeJson = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    public IActionResult OnGetTheme()
    {
        if (!Owner)
            return LocalRedirect("/denied");
        SiteLook look = _store.Current.Site;
        var file = new ThemeFile
        {
            Theme = SiteLook.ThemeOf(look.Theme), Accent = look.Accent, Warn = look.Warn, Surface = look.SurfaceColour, Bars = look.Bars,
            BarsLight = look.BarsLight, Page = look.Page, BarsOpacity = look.BarsOpacity, PageOpacity = look.PageOpacity,
            Font = SiteLook.FontOf(look.Font), LogoHeight = look.LogoSize, Radius = look.Radius, Pattern = look.Pattern,
            PatternStrength = look.PatternStrength, Dim = look.Dim, Motion = look.Motion, ServerMaps = look.ServerMaps
        };
        string name = new string((look.Name.Length > 0 ? look.Name : "gmmpanel").ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        return File(JsonSerializer.SerializeToUtf8Bytes(file, ThemeJson), "application/json", $"{(name.Length > 0 ? name : "gmmpanel")}-theme.json");
    }

    // A theme file in: checked like the form (colours that would be unreadable are refused), then saved over the look
    public async Task<IActionResult> OnPostThemeAsync(IFormFile? theme)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        if (theme is not { Length: > 0 } || theme.Length > 64 * 1024)
            return Fail(Lang.T("Pick a theme file (.json, from Export theme)."));
        ThemeFile? file;
        try
        {
            await using Stream read = theme.OpenReadStream();
            file = await JsonSerializer.DeserializeAsync<ThemeFile>(read, ThemeJson);
        }
        catch (JsonException)
        {
            file = null;
        }
        if (file == null)
            return Fail(Lang.T("That isn't a theme file. Use one saved with Export theme."));
        foreach (var (field, colour) in new[] { ("accent", file.Accent), ("warn", file.Warn), ("surface", file.Surface), ("bars", file.Bars), ("barslight", file.BarsLight), ("page", file.Page) })
        {
            if (!string.IsNullOrEmpty(colour) && !SiteLook.IsColour(colour))
                return Fail(Lang.T("That theme file has a colour that isn't like #d83a30."));
            if (SiteLook.ColourProblem(field, colour) is string unreadable)
                return Fail(Lang.F("That theme can't be used here. {0}", Lang.T(unreadable)));
        }

        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        SiteLook site = data.Site;
        site.Theme = SiteLook.ThemeOf(file.Theme);
        site.Accent = file.Accent ?? "";
        site.Warn = file.Warn ?? "";
        site.Surface = file.Surface ?? "";
        site.Solid = site.Panel = site.Notify = "";
        site.Bars = file.Bars ?? "";
        site.BarsLight = file.BarsLight ?? "";
        site.Page = file.Page ?? "";
        site.BarsOpacity = Math.Clamp(file.BarsOpacity, 70, 100);
        site.PageOpacity = Math.Clamp(file.PageOpacity, 70, 100);
        site.Font = SiteLook.FontOf(file.Font);
        site.LogoHeight = file.LogoHeight is >= 24 and <= 48 ? file.LogoHeight : 31;
        site.Radius = Math.Clamp(file.Radius, 0, 16);
        site.Pattern = SiteLook.Patterns.Contains(file.Pattern) ? file.Pattern : "none";
        site.PatternStrength = Math.Clamp(file.PatternStrength, 1, 20);
        site.Dim = Math.Clamp(file.Dim, 0, 100);
        site.Motion = file.Motion;
        site.ServerMaps = file.ServerMaps;
        return Saved(data, Lang.T("Theme loaded. Everyone sees it on their next page."), audit: "site theme imported");
    }
}
