using GmmPanel.Agents;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// Every game mode the servers have, each group of them with its chat commands (Site settings, Appearance), for everyone. It's
// there while the Servers page shows modes or commands: "All modes" on those opens it
[EnableRateLimiting("public")]
public class ModesModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly MapPictures _maps;

    public ModesModel(PanelStore store, AgentRegistry registry, MapPictures maps)
    {
        _store = store;
        _registry = registry;
        _maps = maps;
    }

    public GameModes Modes { get; private set; } = new(new(), 0, false);
    public List<CommandGroup> General { get; private set; } = new();   // Commands of no mode in particular
    public List<(CommandGroup Group, List<GameModes.Mode> Modes)> Groups { get; private set; } = new();
    public List<GameModes.Mode> Others { get; private set; } = new();

    public IActionResult OnGet()
    {
        PanelData data = _store.Current;
        if (!SitePages.On(data, SitePages.Find("modes")))
            return NotFound();
        Modes = GameModes.Of(data.Servers.Where(s => Viewer == null || Viewer.CanUse(s.Name)).Select(s => _registry.Get(s.Name)), _maps);
        var groups = data.Site.HomeCommands ? CommandGroup.Read(data.Site.HomeCommandsText) : new();
        var found = GameModes.Grouped(groups, Modes.All, out var others);
        General = found.Where(g => g.Modes.Count == 0).Select(g => g.Group).ToList();
        Groups = found.Where(g => g.Modes.Count > 0).ToList();
        Others = others;
        return Page();
    }
}
