using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;

namespace GmmPanel.Pages;

// Site settings (panel admins): the site's look for everyone (name, logo, footer, colours, pattern, default language),
// backgrounds, map pictures, the community links and features; and (Site.Panel.cs) the panel admins, permissions,
// servers, Discord, retention and backups. Each person's own theme and motion are in the account menu.
// Restoring a backup can be big (pictures, backgrounds): up to Backup.MaxRestoreBytes on this page
[UploadLimit(Backup.MaxRestoreBytes)]
[RequestSizeLimit(Backup.MaxRestoreBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = Backup.MaxRestoreBytes)]
[GmmPanel.Auth.StepUp]   // Saving needs a Steam sign-in from the last hour
public partial class SiteModel : PanelPage
{
    // The rail's sections, in order (Id = the pane and the #link). Map pictures, not Maps: Manage has a Maps of its own.
    // Connections holds the game servers and Discord, whatever connects to the panel
    public sealed record Section(string Id, string Label, string Icon, string Group);
    public static readonly Section[] Sections =
    {
        new("look", "Appearance", "settings", "Site"), new("pages", "Pages", "edit", "Site"), new("menu", "Menu", "list", "Site"), new("links", "Social", "link", "Site"),
        new("integrations", "Features", "plugins", "Site"),
        new("backgrounds", "Backgrounds", "image", "Pictures"), new("maps", "Map pictures", "crosshair", "Pictures"),
        new("admins", "Panel admins", "shield", "People"), new("permissions", "Permissions", "list", "People"),
        new("servers", "Servers", "server", "Connections"), new("discord", "Discord", "discord", "Connections"),
        new("status", "Status", "check", "Data"), new("retention", "Retention", "clock", "Data"), new("backup", "Backup", "refresh", "Data")
    };

    private readonly PanelStore _store;
    private readonly SiteTheme _theme;
    private readonly AuditLog _audit;
    private readonly Backgrounds _backgrounds;
    private readonly MapPictures _maps;
    private readonly GmmPanel.Agents.AgentRegistry _registry;

    public SiteModel(PanelStore store, SiteTheme theme, AuditLog audit, Backgrounds backgrounds, MapPictures maps, GmmPanel.Agents.AgentRegistry registry,
        AccessService access, Discord discord, DataCleanup cleanup, Backup backup, ScheduledBackups scheduled)
    {
        _scheduled = scheduled;
        _access = access;
        _discord = discord;
        _cleanup = cleanup;
        _backup = backup;
        _registry = registry;
        _backgrounds = backgrounds;
        _maps = maps;
        _store = store;
        _theme = theme;
        _audit = audit;
    }

    public SiteLook Look => _store.Current.Site;
    public PanelData Store => _store.Current;
    // The VIP page's tiers that no VIPCore group is named after, on any server that reports VIPCore's groups (none reporting:
    // nothing to check). Those can be sold on the page but not given in the game, and the admin list can't move anyone to them
    public List<string> VipTiersWithoutGroup
    {
        get
        {
            var groups = _registry.All().SelectMany(v => v.Status?.Data?.FirstOrDefault(d => d.Id == GmmPanel.Agents.Vips.Source)?.Lists
                .FirstOrDefault(l => l.Id == GmmPanel.Agents.Vips.ListId)?.Groups ?? new()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return groups.Count == 0 ? new() : VipModel.Parse(Store.VipPerks, null).Tiers.Select(t => t.Name).Where(n => !groups.Contains(n)).ToList();
        }
    }
    public List<string> ServerNames => _store.Current.Servers.Select(s => s.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
    public List<LinkEntry> Links => _store.Current.Links;
    public string AccentColour => SiteLook.IsColour(Look.Accent) ? Look.Accent : "#d4801a";   // The colour picker starts here for a link without its own
    public string? LogoUrl => _theme.LogoUrl;
    public Microsoft.AspNetCore.Html.HtmlString? LogoSvg => _theme.LogoSvg("preview");
    public string? FooterLogoUrl => _theme.FooterLogoUrl;
    public string? HomeBannerUrl => _theme.HomeBannerUrl;
    public Microsoft.AspNetCore.Html.HtmlString? HomeBannerSvg => _theme.HomeBannerSvg("preview-banner");
    public Microsoft.AspNetCore.Html.HtmlString? FooterLogoSvg => _theme.FooterLogoSvg("preview-foot");
    public string? FaviconUrl => _theme.FaviconUrl;
    public bool Owner => Viewer?.IsPanelAdmin == true;
    public string? Message { get; private set; }
    public bool Failed { get; private set; }
    public List<Background> OwnBackgrounds => _backgrounds.Own();
    public string? DisplayName(string file) => _backgrounds.DisplayName(file);
    // Not the list rows' small copies (GameArt's <map>.thumb.webp): they go with their picture
    public List<string> MapFiles => Directory.EnumerateFiles(_maps.Folder).Select(Path.GetFileName).OfType<string>()
        .Where(f => !Path.GetFileNameWithoutExtension(f).EndsWith(".thumb", StringComparison.OrdinalIgnoreCase)).Order().ToList();
    public const long MaxUpload = 25 * 1024 * 1024;

    // Maps your servers play (their map lists) that have no picture yet, for the upload form
    public List<string> MissingPictures => _store.Current.Servers
        .SelectMany(s => _registry.Find(s.Name)?.Status?.Maps.Select(m => m.Name) ?? Enumerable.Empty<string>())
        .Distinct(StringComparer.OrdinalIgnoreCase).Where(m => _maps.UrlFor(m) == null).Order().ToList();

    public void OnGet()
    {
        if (TempData["Saved"] is string saved)
            Message = saved;
    }

    // page from the form only: without the attribute, a form that has no such field gets the page's own route ("/Site") for it
    public async Task<IActionResult> OnPostSiteAsync(string? name, string? sub, string? footer, string? tagline, string? accent, string? warn, string? bars, string? barslight, string? surface,
        [FromForm] string? page, IFormFile? logo, bool removeLogo, IFormFile? footerLogo, bool removeFooterLogo,
        IFormFile? favicon, bool removeFavicon, IFormFile? bannerPicture, bool removeBannerPicture, bool reset, string? stamp)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        if (Stale(_store.Current.Site, stamp))
            return Fail(StaleForm);
        if (reset)
        {
            using PanelStore.Editing editing = _store.Edit();
            // Colours, pattern and backgrounds only: the name, texts, language, time zone and pictures are the community's own, and a
            // deleted logo can't be brought back (each picture has its own Remove it)
            SiteLook was = editing.Data.Site;
            editing.Data.Site = new SiteLook { Name = was.Name, Sub = was.Sub, Footer = was.Footer, HomeBanner = was.HomeBanner, HomeBannerPicture = was.HomeBannerPicture, Tagline = was.Tagline, HomePlayer = was.HomePlayer, HomeBoard = was.HomeBoard, HomeMissions = was.HomeMissions, HomeTop = was.HomeTop, HomeNew = was.HomeNew, HomeModes = was.HomeModes, HomeModesText = was.HomeModesText, HomeCommands = was.HomeCommands, HomeCommandsText = was.HomeCommandsText, HomeOffers = was.HomeOffers, Logo = was.Logo, FooterLogo = was.FooterLogo, Favicon = was.Favicon, Language = was.Language, TimeZone = was.TimeZone };
            return Saved(editing.Data, Lang.T("Colors and background are back to the panel's own."), audit: "site look reset");
        }
        foreach (var (value, what, max) in new[] { (name, "The site name", 40), (sub, "The line under the logo", 40), (footer, "The footer text", 120), (tagline, "The tagline", 40) })
            if (CommandCatalog.TextProblem(value, max, what, allowEmpty: true) is string bad)
                return Fail(bad);
        string commands = Request.Form["homeCommandsText"].ToString().Replace("\r\n", "\n").Trim();
        string modes = Request.Form["homeModesText"].ToString().Replace("\r\n", "\n").Trim();
        if (commands.Length > CommandGroup.MaxText || modes.Length > CommandGroup.MaxText)
            return Fail(Lang.N(CommandGroup.MaxText, "{1} can be up to {0} character.", "{1} can be up to {0} characters.", Lang.T("The text")));
        if ((commands + modes).Any(c => char.IsControl(c) && c != '\n'))
            return Fail(Lang.F("{0} can't contain control characters.", Lang.T("The text")));
        foreach (string? colour in new[] { accent, warn, bars, barslight, surface, page })
            if (!string.IsNullOrEmpty(colour) && !SiteLook.IsColour(colour))
                return Fail(Lang.T("Colors look like #d83a30."));
        // Colours the light text wouldn't show on are refused, so the site can't be made unreadable
        foreach (var (field, colour) in new[] { ("accent", accent), ("warn", warn), ("bars", bars), ("barslight", barslight), ("surface", surface), ("page", page) })
            if (SiteLook.ColourProblem(field, colour) is string unreadable)
                return Fail(Lang.T(unreadable));

        // New pictures first (an upload is awaited), then the settings read, changed and saved as one
        using var files = new PictureFiles(this);
        var pictures = new[] { (logo, removeLogo, "logo", "The logo", false), (footerLogo, removeFooterLogo, "footer-logo", "The footer logo", false), (favicon, removeFavicon, "favicon", "The favicon", true), (bannerPicture, removeBannerPicture, "home-banner", "The banner picture", false) };
        var uploaded = new Dictionary<string, string>();
        foreach (var (file, remove, name_, what, icon) in pictures)
            if (!remove && file is { Length: > 0 })
            {
                var (stored, problem) = await StorePictureAsync(file, name_, what, icon);
                if (problem != null)
                    return Fail(problem);
                files.Add(uploaded[name_] = stored!);
            }

        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (Stale(data.Site, stamp))
            return Fail(StaleForm);
        SiteLook site = data.Site;
        string zoneBefore = site.TimeZone;
        // Only what the form has: Setup's "Make it yours" asks for four of these, and the rest stays as it is
        void Set(string field, Action<string> to) { if (Request.Form.TryGetValue(field, out var sent)) to(sent.ToString().Trim()); }
        void Number(string field, int min, int max, Action<int> to) => Set(field, v => { if (int.TryParse(v, out int n)) to(Math.Clamp(n, min, max)); });
        void Tick(string field, Action<bool> to) { if (Request.Form.TryGetValue(field, out var sent)) to(sent.Contains("true")); }   // Its box and the hidden "false" beside it
        Set("name", v => site.Name = v);
        Set("sub", v => site.Sub = v);
        Set("footer", v => site.Footer = v);
        Set("tagline", v => site.Tagline = v);
        Tick("homeBanner", on => site.HomeBanner = on);
        Tick("homePlayer", on => site.HomePlayer = on);
        Tick("homeBoard", on => site.HomeBoard = on);
        Tick("homeMissions", on => site.HomeMissions = on);
        Tick("homeTop", on => site.HomeTop = on);
        Tick("homeNew", on => site.HomeNew = on);
        Tick("homeModes", on => site.HomeModes = on);
        Set("homeModesText", _ => site.HomeModesText = modes);
        Tick("homeCommands", on => site.HomeCommands = on);
        Set("homeCommandsText", _ => site.HomeCommandsText = commands);
        Tick("homeOffers", on => site.HomeOffers = on);
        Set("homePlayerBackground", v => site.HomePlayerBackground = Backgrounds.IsRoom(v) || OwnBackgrounds.Any(b => b.Id == v && b.Kind == "still") ? v : "");
        Set("accent", v => site.Accent = v);
        Set("warn", v => site.Warn = v);
        Set("bars", v => site.Bars = v);
        Set("barslight", v => site.BarsLight = v);
        Number("barsOpacity", 70, 100, n => site.BarsOpacity = n);
        Number("pageOpacity", 70, 100, n => site.PageOpacity = n);
        Set("surface", v => { site.Surface = v; site.Solid = site.Panel = site.Notify = ""; });   // The other three: replaced by Surface and the theme's own pop-ups
        Set("page", v => site.Page = v);
        Set("font", v => site.Font = SiteLook.FontOf(v));
        Number("logoHeight", 24, 48, n => site.LogoHeight = n);
        Set("pattern", v => site.Pattern = SiteLook.Patterns.Contains(v) ? v : "none");
        Number("patternStrength", 1, 20, n => site.PatternStrength = n);
        Number("radius", 0, 16, n => site.Radius = n);
        Set("theme", v => site.Theme = SiteLook.ThemeOf(v));
        Set("background", v => site.Background = Backgrounds.IsRoom(v) || OwnBackgrounds.Any(b => b.Id == v) ? v : "");
        Set("banner", v => site.Banner = OwnBackgrounds.Any(b => b.Id == v && b.Kind == "still") ? v : "");
        Tick("motion", on => site.Motion = on);
        Tick("serverMaps", on => site.ServerMaps = on);
        Number("dim", 0, 100, n => site.Dim = n);
        Set("language", v => site.Language = Lang.Languages.Any(l => l.Code == v) ? v : "");
        // A zone this machine has (as the list offers), else the host's own. The one set stays, also when only the machine the
        // backup came from has it. A new one moves the daily tasks' next runs
        Set("timeZone", v => site.TimeZone = v == site.TimeZone ? v : PanelTime.Find(v) is { } found ? found.Id : "");

        foreach (var (_, remove, name_, _, _) in pictures)
        {
            string current = name_ switch { "logo" => site.Logo, "footer-logo" => site.FooterLogo, "home-banner" => site.HomeBannerPicture, _ => site.Favicon };
            string saved = remove ? "" : uploaded.GetValueOrDefault(name_, current);
            files.Add(current);
            switch (name_)
            {
                case "logo": site.Logo = saved; break;
                case "footer-logo": site.FooterLogo = saved; break;
                case "home-banner": site.HomeBannerPicture = saved; break;
                default: site.Favicon = saved; break;
            }
        }
        IActionResult done = Saved(data, Lang.T("Appearance saved. Everyone sees it on their next page."));
        if (site.TimeZone != zoneBefore)
            HttpContext.RequestServices.GetRequiredService<Jobs>().Reschedule();
        return done;
    }

    // A form's stamp: a short hash of the settings it shows, as they were when the page was made. A form posted after
    // someone else saved that section would put back what they changed, so it's refused once: the form comes back as it was
    // typed, with the new stamp, for them to decide (no stamp, as from an older page: allowed)
    private static readonly System.Text.Json.JsonSerializerOptions StampJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    public static string Stamp(object section) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(section, section.GetType(), StampJson)))[..16];

    private static bool Stale(object section, string? stamp) => !string.IsNullOrEmpty(stamp) && stamp != Stamp(section);

    private static string StaleForm => Lang.T("Someone else saved these settings while this page was open. Saving again replaces theirs.");

    // The banner is as wide as the window, so up to 2 MB, and an SVG fills it as a picture does.
    // A logo, footer logo or favicon into data/branding as <name>-<random>.<type>: a new name, so the one it has stays until the
    // settings are saved. PNG, JPEG or WebP as they are; an SVG only as its cleaned shapes and text (no scripts or links), drawn
    // in the page in the theme's colours; an .ico for the favicon.
    private async Task<(string? File, string? Problem)> StorePictureAsync(IFormFile upload, string name, string what, bool icon)
    {
        bool banner = name == "home-banner" || name.StartsWith("page-", StringComparison.Ordinal);
        if (upload.Length > (banner ? 2 * 1024 * 1024 : SiteTheme.MaxLogoBytes))
            return (null, Lang.F(banner ? "{0} can be up to 2 MB." : "{0} can be up to 512 KB.", Lang.T(what)));
        using var memory = new MemoryStream();
        await upload.CopyToAsync(memory);
        byte[] bytes = memory.ToArray();
        string? ext = SiteTheme.PictureType(bytes) ?? (icon && SiteTheme.IsIcon(bytes) ? ".ico" : null);
        string? svg = ext == null ? SvgLogo.Clean(bytes) : null;
        if (ext == null && svg == null)
            return (null, Lang.F(icon ? "{0} has to be a PNG, ICO or SVG picture." : "{0} has to be a PNG, JPEG, WebP or SVG picture.", Lang.T(what)));
        if (banner && svg != null && !svg.Contains(" preserveAspectRatio="))
            svg = svg.Replace("<svg ", "<svg preserveAspectRatio=\"xMidYMid slice\" ");
        string file = $"{name}-{Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3))}{ext ?? ".svg"}";
        await PictureFile.WriteAsync(Path.Combine(_theme.Folder, file), svg != null ? System.Text.Encoding.UTF8.GetBytes(svg) : bytes);
        return (file, null);
    }

    // A background (picture or short video) into data/backgrounds, or a map picture into data/maps named after its map
    public async Task<IActionResult> OnPostUploadAsync(IFormFile? file, string? kind, string? map, string? title)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        if (CommandCatalog.TextProblem(title, 40, "The display name", allowEmpty: true) is string badTitle)
            return Fail(badTitle);
        if (file == null || file.Length == 0)
            return Fail(Lang.T("Choose a file first."));
        bool mapPicture = kind == "map";
        long limit = mapPicture ? 2 * 1024 * 1024 : MaxUpload;
        if (file.Length > limit)
            return Fail(Lang.T(mapPicture ? "Map pictures can be up to 2 MB." : "Backgrounds can be up to 25 MB (keep videos short and loop-friendly)."));
        using var memory = new MemoryStream();
        await file.CopyToAsync(memory);
        byte[] bytes = memory.ToArray();
        string? ext = SiteTheme.PictureType(bytes) ?? (mapPicture ? null : VideoType(bytes));
        if (ext == null)
            return Fail(Lang.T(mapPicture ? "A map picture is a PNG, JPEG or WebP." : "A background is a PNG, JPEG or WebP picture, or a WebM or MP4 video."));
        string name = Clean(mapPicture ? map ?? "" : Path.GetFileNameWithoutExtension(file.FileName));
        if (name.Length == 0)
            return Fail(Lang.T(mapPicture ? "Type the map's name, like de_dust2." : "Give the file a name with letters or digits."));
        string folder = mapPicture ? _maps.Folder : _backgrounds.Folder;
        // The new one first, then the others of its name go: another type, and a map picture's small copy. Not one whose name
        // only starts the same (city.night.png), nor a map's banner (de_dust2.wide.jpg), a picture of its own
        await PictureFile.WriteAsync(Path.Combine(folder, name + ext), bytes);
        foreach (string old in Directory.GetFiles(folder, name + ".*"))
            if (!Path.GetFileName(old).Equals(name + ext, StringComparison.OrdinalIgnoreCase) && (Named(old, name) || (mapPicture && Named(old, name + ".thumb"))))
                System.IO.File.Delete(old);
        if (mapPicture)
            _maps.Changed();
        static bool Named(string path, string name) => Path.GetFileNameWithoutExtension(path).Equals(name, StringComparison.OrdinalIgnoreCase);
        if (!mapPicture && Request.Form.ContainsKey("title"))   // Setup's upload has no such field: a name it already has stays
            SetDisplayName(name + ext, title);
        _audit.Write(Admin.Audit, mapPicture ? $"map picture {name}" : $"background {name}{ext}", null, true, "");
        TempData["Saved"] = mapPicture ? Lang.F("Picture for {0} saved. Its cards show it.", name) : Lang.F("{0} is in the background picker. Named after a map, Auto plays it on that map.", name + ext);
        return RedirectToPage(null, null, null, mapPicture ? "maps" : "backgrounds");
    }

    public IActionResult OnPostDeleteFile(string? kind, string? name)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        string folder = kind == "map" ? _maps.Folder : _backgrounds.Folder;
        name = Path.GetFileName(name ?? "");
        string path = Path.Combine(folder, name);
        if (name.Length == 0 || name == "README.txt" || !System.IO.File.Exists(path))
            return Fail(Lang.T("That file isn't there any more."));
        System.IO.File.Delete(path);
        if (kind == "map")
        {
            foreach (string ext in new[] { ".webp", ".jpg" })
                System.IO.File.Delete(Path.Combine(folder, Path.GetFileNameWithoutExtension(name) + ".thumb" + ext));   // Its small copy for list rows goes with it (none: nothing happens)
            _maps.Changed();
        }
        else
            SetDisplayName(name, null);
        _audit.Write(Admin.Audit, $"delete {(kind == "map" ? "map picture" : "background")} {name}", null, true, "");
        TempData["Saved"] = Lang.F("{0} deleted.", name);
        return RedirectToPage(null, null, null, kind == "map" ? "maps" : "backgrounds");
    }

    // A background's display name in the picker (empty: its scene's or file's own name)
    public IActionResult OnPostRenameBackground(string? name, string? title)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        name = Path.GetFileName(name ?? "");
        if (name.Length == 0 || _backgrounds.Find(name) == null)
            return Fail(Lang.T("That background isn't there any more."));
        if (CommandCatalog.TextProblem(title, 40, "The display name", allowEmpty: true) is string bad)
            return Fail(bad);
        SetDisplayName(name, title);
        _audit.Write(Admin.Audit, $"background name {name}", null, true, (title ?? "").Trim());
        TempData["Saved"] = (title ?? "").Trim().Length > 0 ? Lang.F("{0} shows as {1}.", name, title!.Trim()) : Lang.F("{0} shows under its own name again.", name);
        return RedirectToPage(null, null, null, "backgrounds");
    }

    private void SetDisplayName(string file, string? title)
    {
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        string? key = data.BackgroundNames.Keys.FirstOrDefault(k => k.Equals(file, StringComparison.OrdinalIgnoreCase));
        if (key != null)
            data.BackgroundNames.Remove(key);
        if ((title ?? "").Trim() is { Length: > 0 } clean)
            data.BackgroundNames[file] = clean;
        _store.Save(data);
    }

    // Names that are safe as file names: letters, digits, _ - and dots inside
    private static string Clean(string name) => new string(name.Trim().Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.').ToArray()).Trim('.') is { Length: > 0 and <= 80 } clean ? clean : "";

    private static string? VideoType(byte[] b) =>
        b.Length > 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3 ? ".webm"
        : b.Length > 12 && System.Text.Encoding.ASCII.GetString(b, 4, 4) == "ftyp" ? ".mp4"
        : null;

    // Community links (the footer): a label, an https address and one of the icons
    public IActionResult OnPostAddLink(string? label, string? url, string? icon)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        label = (label ?? "").Trim();
        url = (url ?? "").Trim();
        if (CommandCatalog.TextProblem(label, 24, "The label", allowEmpty: false) is string bad)
            return Fail(bad);
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != "https" || url.Length > 300 || url.Contains('"'))
            return Fail(Lang.T("The address starts with https://, like https://discord.gg/yourcode."));
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (data.Links.Count >= 8)
            return Fail(Lang.N(8, "Up to {0} link. Remove one first.", "Up to {0} links. Remove one first."));
        data.Links.Add(new LinkEntry { Label = label, Url = uri.ToString(), Icon = LinkEntry.Icons.Contains(icon ?? "") ? icon! : "link" });
        return Saved(data, Lang.F("{0} is in the footer.", label), $"link add {label}", "links");
    }

    // A link icon's colour in the footer: one of the owner's own, or back to the site's accent
    public IActionResult OnPostLinkColor(int index, string? color, string? accent)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (index < 0 || index >= data.Links.Count)
            return Fail(Lang.T("That link isn't there any more."));
        if (accent == null && !SiteLook.IsColour(color))
            return Fail(Lang.T("Pick a color."));
        LinkEntry link = data.Links[index];
        link.Color = accent != null ? "" : color!.ToLowerInvariant();
        return Saved(data, Lang.F("{0} is saved.", link.Label), $"link edit {link.Label}", "links");
    }

    // A Discord link's card ("Join our Discord") on the server list, on or off (the link and its icon stay either way)
    public IActionResult OnPostLinkCard(int index, bool card)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (index < 0 || index >= data.Links.Count)
            return Fail(Lang.T("That link isn't there any more."));
        LinkEntry link = data.Links[index];
        link.NoCard = !card;
        return Saved(data, Lang.T(card ? "The Discord card shows on the server list." : "The Discord card is off."), $"link card {link.Label} {card}", "links");
    }

    // Pages: a page's own name, address, heading and description, where it's linked, and for some what's on it. An empty
    // address follows the name
    public async Task<IActionResult> OnPostPageAsync(string? id, string? label, string? slug, string? title, string? about, bool header, bool footer, bool newTab, string? text, string? link, string? terms, string? banner, IFormFile? bannerFile, bool background, bool accentButtons)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        bool adding = id == SitePages.New.Id;
        SitePages.Entry? page = adding ? SitePages.New with { Id = OwnPage.Prefix + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)) }
            : SitePages.Rows(_store.Current).FirstOrDefault(p => p.Id == id);
        if (page == null)
            return Fail(Lang.T("That page isn't there any more."));
        label = (label ?? "").Trim();
        title = (title ?? "").Trim();
        about = string.Join(' ', (about ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        foreach (var (value, max, what) in new[] { (label, 20, "The name"), (title, 60, "The title"), (about, 300, "The description") })
            if (value.Length > 0 && CommandCatalog.TextProblem(value, max, what, allowEmpty: false) is string bad)
                return Fail(bad);
        if (SitePages.IsOwn(page.Id) && CommandCatalog.TextProblem(label, 20, "The name", allowEmpty: false) is string unnamed)
            return Fail(unnamed);   // The panel has no name of its own for it
        if (adding && _store.Current.OwnPages.Count >= OwnPage.Max)
            return Fail(Lang.N(OwnPage.Max, "Up to {0} page. Delete one first.", "Up to {0} pages. Delete one first."));
        // Its own banner picture first (an upload is awaited)
        using var files = new PictureFiles(this);
        string? uploaded = null;
        if (bannerFile is { Length: > 0 })
        {
            var (stored, problem) = await StorePictureAsync(bannerFile, "page-" + page.Id, "The banner picture", false);
            if (problem != null)
                return Fail(problem);
            files.Add(uploaded = stored!);
        }
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (adding)
            data.OwnPages.Add(new OwnPage { Id = page.Id });
        string address = (slug ?? "").Trim().Trim('/').ToLowerInvariant();
        if (page.Path == "/" || page == SitePages.Appeal || "/" + address == page.Path)
            address = "";
        else if (address.Length > 0)
        {
            if (!SitePages.IsSlug(address))
                return Fail(Lang.F("The address takes letters a to z, digits and dashes, up to {0}.", SitePages.MaxSlug));
            if (SitePages.Taken(data, page.Id, address))
                return Fail(Lang.F("/{0} is already a page here. Pick another address.", address));
        }
        else
        {
            // From the name; the built-in one when that isn't possible or is another page's
            address = label.Length > 0 ? SitePages.SlugOf(label) : "";
            if ("/" + address == page.Path || (address.Length > 0 && SitePages.Taken(data, page.Id, address)))
                address = "";
        }
        if (Write(page.Id, data, text, link, terms) is { } wrong)
            return Fail(wrong);
        if (data.OwnPages.FirstOrDefault(p => p.Id == page.Id) is { } its)
            its.Accent = accentButtons;
        string was = SitePages.Href(data, page.Id);
        var own = new PageName { Label = label, Slug = address, Title = title, About = about, Header = header == page.Header ? null : header, Footer = footer == page.Footer ? null : footer, NewTab = newTab, Background = background && SitePages.TakesBackground(page.Id) };
        // The picture just uploaded, else what was picked; its own picture goes once the page shows another or none
        var before = data.Pages.GetValueOrDefault(page.Id);
        own.BannerPicture = uploaded ?? before?.BannerPicture ?? "";
        own.Banner = uploaded != null ? "picture" : banner == null ? before?.Banner ?? "" : banner == "site" || (banner == "picture" && own.BannerPicture.Length > 0)
            || OwnBackgrounds.Any(b => b.Id == banner && b.Kind == "still") ? banner : "";
        files.Add(before?.BannerPicture ?? "");
        if (own.Banner != "picture")
            own.BannerPicture = "";
        if (label.Length + address.Length + title.Length + about.Length == 0 && own.Header == null && own.Footer == null && !newTab && !own.Background && own.Banner.Length == 0)
            data.Pages.Remove(page.Id);
        else
            data.Pages[page.Id] = own;
        // The menu's links to it come along: nothing answers at the address it had
        string now = SitePages.Href(data, page.Id);
        if (was != now && was != "/")
            foreach (MenuLink to in data.MenuLinks.Where(l => l.Url.StartsWith(was, StringComparison.Ordinal) && (l.Url.Length == was.Length || l.Url[was.Length] is '/' or '?' or '#')))
                to.Url = now + to.Url[was.Length..];
        if (page == SitePages.Appeal)
            return Saved(data, Lang.F("{0} is saved.", label.Length > 0 ? label : Lang.T(page.Label)), $"page {page.Id} {label}", "pages");
        string hidden = page.Feature != null && !Features.On(data, page.Feature) ? " " + Lang.T("It shows once it's on in Features.") : !SitePages.On(data, page) ? " " + Lang.T("It's empty, so it's hidden.") : "";
        return Saved(data, Lang.F("{0} is saved at {1}.", label.Length > 0 ? label : Lang.T(page.Label), SitePages.Href(data, page.Id)) + hidden, $"page {page.Id} {label} {SitePages.Href(data, page.Id)}", "pages");
    }

    // One of the owner's own pages, with its text, its banner picture and the menu links that open it
    public IActionResult OnPostDeletePage(string? id)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        using var files = new PictureFiles(this);
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (data.OwnPages.FirstOrDefault(p => p.Id == id) is not { } page)
            return Fail(Lang.T("That page isn't there any more."));
        string label = SitePages.Label(data, page.Id);
        files.Add(data.Pages.GetValueOrDefault(page.Id)?.BannerPicture ?? "");
        data.MenuLinks.RemoveAll(link => SitePages.At(data, link.Url)?.Id == page.Id);
        data.OwnPages.Remove(page);
        data.Pages.Remove(page.Id);
        return Saved(data, Lang.F("{0} is deleted.", label), $"page {page.Id} deleted {label}", "pages");
    }

    public const int MaxRules = 8000;
    public const int MaxVipTerms = 300;

    // What the owner writes on a page: the rules, the VIP tiers with their payment link and terms line, or their own part of
    // Privacy. Plain text, "## " starts a section. Returns what's wrong with it
    private static string? Write(string page, PanelData data, string? text, string? link, string? terms = null)
    {
        bool own = SitePages.IsOwn(page);
        if (!own && page is not ("rules" or "vip" or "privacy"))
            return null;
        string clean = (text ?? "").Replace("\r\n", "\n").Trim();
        if (clean.Length > MaxRules)
            return Lang.N(MaxRules, "{1} can be up to {0} character.", "{1} can be up to {0} characters.", Lang.T("The text"));
        if (clean.Any(c => char.IsControl(c) && c != '\n'))
            return Lang.F("{0} can't contain control characters.", Lang.T("The text"));
        if (own)
        {
            if (data.OwnPages.FirstOrDefault(p => p.Id == page) is not { } mine)
                return Lang.T("That page isn't there any more.");
            mine.Text = clean;
        }
        else if (page == "rules")
        {
            // A rule's punishments after "|" (RuleBook) must read as steps, or staff would be offered the wrong ones
            if (RuleBook.Problem(clean) is string badPreset)
                return badPreset;
            data.Rules = clean;
        }
        else if (page == "privacy")
            data.PrivacyText = clean;
        else
        {
            if (clean.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => VipModel.IsLinkLine(line) && VipModel.LinkOf(line) == null) is { } wrong)
                return Lang.F("{0} isn't a payment link. They start with https://, like https://example.com/pay.", wrong.Length > 80 ? wrong[..80] + "..." : wrong);
            link = (link ?? "").Trim();
            Uri? uri = VipModel.LinkOf(link);
            if (link.Length > 0 && uri == null)
                return Lang.T("The payment link starts with https://, like https://example.com/pay.");
            // The terms line: one line (Markdown, as the tiers), up to 300 characters
            terms = string.Join(' ', (terms ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (terms.Length > 0 && CommandCatalog.TextProblem(terms, MaxVipTerms, "Terms", allowEmpty: false) is string badTerms)
                return badTerms;
            data.VipPerks = clean;
            data.VipLink = uri?.ToString() ?? "";
            data.VipTerms = terms;
        }
        return null;
    }

    // Menu links: text links in the header to other web panels (skins, VIP, a store) or the panel's own pages.
    // index -1 adds one.
    public IActionResult OnPostMenuLink(int index, string? label, string? url, bool newTab, string? icon)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        label = (label ?? "").Trim();
        url = (url ?? "").Trim();
        if (CommandCatalog.TextProblem(label, 20, "The label", allowEmpty: false) is string bad)
            return Fail(bad);
        if (MenuUrl(url) is not string clean)
            return Fail(Lang.T("The address starts with https://, or / for a panel page, like /rules."));
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        bool adding = index < 0;
        if (adding && data.MenuLinks.Count >= MenuLink.Max)
            return Fail(Lang.N(MenuLink.Max, "Up to {0} menu link. Remove one first.", "Up to {0} menu links. Remove one first."));
        if (!adding && index >= data.MenuLinks.Count)
            return Fail(Lang.T("That link isn't there any more."));
        MenuLink link = adding ? new MenuLink() : data.MenuLinks[index];
        link.Label = label;
        link.Url = clean;
        link.NewTab = newTab;
        link.Icon = MenuLink.Icons.Contains(icon ?? "") ? icon! : "link";
        if (adding)
            data.MenuLinks.Add(link);
        return Saved(data, Lang.F(adding ? "{0} is in the menu." : "{0} is saved.", label), $"menu link {(adding ? "add" : "edit")} {label}", "menu");
    }

    public IActionResult OnPostRemoveMenuLink(int index)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (index < 0 || index >= data.MenuLinks.Count)
            return Fail(Lang.T("That link isn't there any more."));
        string label = data.MenuLinks[index].Label;
        data.MenuLinks.RemoveAt(index);
        return Saved(data, Lang.F("{0} is removed.", label), $"menu link remove {label}", "menu");
    }

    public IActionResult OnPostMenuName(string? name)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        name = (name ?? "").Trim();
        if (name.Length > 0 && CommandCatalog.TextProblem(name, 20, "The menu name", allowEmpty: false) is string bad)
            return Fail(bad);
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        data.MenuName = name;
        return Saved(data, Lang.T("Menu name saved."), $"menu name {name}", "menu");
    }

    // https://... or a panel path (/rules); null for anything else
    private static string? MenuUrl(string url)
    {
        if (url.Length is 0 or > 300 || url.Contains('"') || url.Contains('\\'))
            return null;
        if (Markdown.OwnPath(url))
            return url;
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == "https" ? uri.ToString() : null;
    }

    public IActionResult OnPostRemoveLink(int index)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (index < 0 || index >= data.Links.Count)
            return Fail(Lang.T("That link isn't there any more."));
        string label = data.Links[index].Label;
        data.Links.RemoveAt(index);
        return Saved(data, Lang.F("{0} is gone from the footer.", label), $"link remove {label}", "links");
    }

    // Features: the panel's own pages and parts the owner can switch off (off hides them everywhere)
    public IActionResult OnPostIntegrations()
    {
        if (!Owner)
            return LocalRedirect("/denied");
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (Stale(data.Integrations, Request.Form["stamp"]))
            return Fail(StaleForm);
        string before = AuditText.FeatureState(data);   // The audit log says what changed (AuditText.FeatureChanges)
        // Old switches for single plugins (K4, VIPCore, cs2-store) are dropped
        foreach (string old in data.Integrations.Keys.Where(k => !k.StartsWith("feature:")).ToList())
            data.Integrations.Remove(old);
        bool Picked(string id) => Request.Form[$"feature-{id}"] == "true";
        foreach (var (id, _, _) in Features.All)
        {
            if (Features.Saved(id, Picked(id), Picked) is bool on)
                data.Integrations["feature:" + id] = on;
            else
                data.Integrations.Remove("feature:" + id);
        }
        // Stats: the K/D and HS% boards' minimum and the hall of fame's size, from their lists only
        if (int.TryParse(Request.Form["minKills"], out int min) && StatsSettings.MinChoices.Contains(min))
            data.Stats.MinKills = min;
        if (int.TryParse(Request.Form["seasonTop"], out int top) && StatsSettings.TopChoices.Contains(top))
            data.Stats.SeasonTop = top;
        // The public address search engines list the pages under: an https origin, or empty (the form of an older page: kept)
        if (Request.Form.ContainsKey("publicUrl"))
        {
            string typed = Request.Form["publicUrl"].ToString().Trim();
            string? origin = typed.Length > 0 ? SearchEngines.Origin(typed) : "";
            if (origin == null)
                return Fail(Lang.T("The public address is the panel's https address alone, like https://panel.example.gg."));
            data.PublicUrl = origin;
        }
        bool unlisted = Features.On(data, SearchEngines.Feature) && SearchEngines.PublicUrl(data) == null;
        return Saved(data, unlisted ? Lang.T("Features saved. Search engines need the public address.") : Lang.T("Features saved. Pages and links follow on everyone's next page."),
            AuditText.FeatureChanges(before, AuditText.FeatureState(data)), "integrations");
    }

    // The address the panel learnt from panel admins' visits (Discord's), as a hint for the public address
    public string PublicUrlHint => _discord.Settings.PanelUrl is { Length: > 0 } learnt ? learnt : "https://panel.example.gg";

    private IActionResult Saved(PanelData data, string message, string? audit = null, string section = "look")
    {
        _store.Save(data);
        _audit.Write(Admin.Audit, audit ?? "site look", null, true, "");
        TempData["Saved"] = message;
        return RedirectToPage(null, null, null, section);
    }

    // The pictures in data/branding a form brings or replaces. Once it's saved, refused or couldn't be saved, those no setting
    // names go: the old ones, or else the new
    private sealed class PictureFiles(SiteModel site) : IDisposable
    {
        private readonly List<string> _files = new();

        public void Add(string file) => _files.Add(file);

        public void Dispose()
        {
            foreach (string file in _files.Where(file => file.Length > 0 && !site._theme.Serves(file)))
                try { System.IO.File.Delete(Path.Combine(site._theme.Folder, file)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }   // Being read: nothing shows it any more
        }
    }
}
