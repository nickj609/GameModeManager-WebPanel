using GmmPanel.Agents;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;

namespace GmmPanel.Pages;

// Every game mode the servers have, for everyone, each with what it is (ModeGuide). A list on top picks one (?mode=), as the
// pictures do: its settings (ModeRules) and the commands only it has (Site settings, Appearance) too. Those for every mode are
// on the Servers page. It's there while that page shows modes or commands
[EnableRateLimiting("public")]
public class ModesModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly MapPictures _maps;
    private readonly Backgrounds _backgrounds;
    private readonly History _history;
    private readonly IMemoryCache _cache;

    public ModesModel(PanelStore store, AgentRegistry registry, MapPictures maps, Backgrounds backgrounds, History history, IMemoryCache cache)
    {
        _store = store;
        _registry = registry;
        _maps = maps;
        _backgrounds = backgrounds;
        _history = history;
        _cache = cache;
    }

    // Own: its group of commands. A group of only words says more about the mode, so its words go with the guide's
    public sealed record Row(GameModes.Mode Mode, ModeGuide Guide, CommandGroup? Own);

    public static string PageOf(GameModes.Mode mode) => PageOf(mode.Label);
    public static string PageOf(string mode) => "/modes?mode=" + Uri.EscapeDataString(mode);

    public GameModes Modes { get; private set; } = new(new(), 0, false);
    public List<Row> Rows { get; private set; } = new();
    public List<CommandGroup> Others { get; private set; } = new();    // Named after none of the modes
    public Row? Picked { get; private set; }
    public string? Banner { get; private set; }   // Its picture across the page, of any of its maps, else the one it borrows: as a server's banner, but never a small one stretched
    public List<ModeRules.Rule> Rules { get; private set; } = [];   // The owner's words, else what its cfgs set
    public string? Small { get; private set; }    // Without one: the best small picture
    public List<string> Maps { get; private set; } = [];   // What its maps are called, when there's nothing else to say about it

    public IActionResult OnGet(string? mode)
    {
        PanelData data = _store.Current;
        if (!SitePages.On(data, SitePages.Find("modes")))
            return NotFound();
        var servers = data.Servers.Where(s => Viewer == null || Viewer.CanUse(s.Name)).Select(s => _registry.Get(s.Name)).ToList();
        Modes = GameModes.Of(servers, _maps, GameModes.Times(_cache, _history, servers), _backgrounds);
        var groups = GameModes.Grouped(data.Site.HomeCommands ? CommandGroup.Read(data.Site.HomeCommandsText) : new(), Modes.All);
        Others = groups.Where(g => !g.Group.ForAll && g.Modes.Count == 0).Select(g => g.Group).ToList();
        var guides = ModeGuide.Reader(data.Site.HomeModesText);
        Rows = Modes.All.Select(m =>
        {
            CommandGroup? own = groups.FirstOrDefault(g => g.Modes.Contains(m)).Group;
            ModeGuide guide = guides(m.Label) ?? new(own?.About ?? "", []);
            return own != null && !own.Typed ? new Row(m, guide with { Text = string.Join(' ', own.Lines.Select(l => l.Text).Prepend(guide.Text)).Trim() }, null) : new Row(m, guide, own);
        }).ToList();
        Picked = Rows.FirstOrDefault(r => r.Mode.Label.Equals(mode, StringComparison.OrdinalIgnoreCase));
        if (Picked?.Mode is { } picked)
        {
            Rules = Picked.Guide.Rules?.Select(rule => new ModeRules.Rule("check", rule)).ToList() ?? ModeRules.Of(picked.Rules, picked.Maps.FirstOrDefault() ?? "");
            if (Picked is { Own: null, Guide: { Text: "", Skills: [] } } && Rules.Count == 0)
                Maps = picked.Maps.Select(map => servers.SelectMany(s => s.Status?.Maps ?? []).FirstOrDefault(m => m.Name.Equals(map, StringComparison.OrdinalIgnoreCase))?.Label ?? map)
                    .Order(StringComparer.OrdinalIgnoreCase).ToList();
            var pictures = _maps.Listed();
            var scenes = _backgrounds.Pictures();
            string[] looks = [.. picked.Maps, picked.Shown ?? ""];
            Banner = looks.Select(map => scenes.FirstOrDefault(b => b.Map.Equals(map, StringComparison.OrdinalIgnoreCase))?.Url ?? pictures.BannerFor(map)).FirstOrDefault(url => url != null);
            Small = pictures.WideFor(picked.Shown) ?? picked.Picture;
        }
        return Page();
    }
}
