namespace GmmPanel;

// The panel's icons are one file (wwwroot/img/icons.svg) that browsers keep for a year, not 30 KB in every page. A page draws
// one with <use href="@IconsUrl#i-name"/> (_ViewImports brings the name in), a script with iconUrl("name") (panel.js)
public static class IconFile
{
    public static readonly string IconsUrl = $"/img/icons.svg?v={StaticAssets.Version}";
}
