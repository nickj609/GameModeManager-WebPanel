using GmmPanel.Agents;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// Every game mode the servers have, with what players can type in it (Site settings, Appearance), for everyone; a list on top
// picks one (?mode=). It's there while the Servers page shows modes or commands: "All modes" on those opens it
[EnableRateLimiting("public")]
public class ModesModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly MapPictures _maps;
    private readonly History _history;

    public ModesModel(PanelStore store, AgentRegistry registry, MapPictures maps, History history)
    {
        _store = store;
        _registry = registry;
        _maps = maps;
        _history = history;
    }

    // A mode in the list, with the commands of its own group first and then those that work in every mode
    public sealed record Row(GameModes.Mode Mode, CommandGroup? Own, List<(string Command, string Text, bool Own)> Commands);

    public GameModes Modes { get; private set; } = new(new(), 0, false);
    public List<Row> Rows { get; private set; } = new();
    public List<CommandGroup> General { get; private set; } = new();   // For every mode
    public List<CommandGroup> Others { get; private set; } = new();    // Named after none of the modes
    public Row? Picked { get; private set; }

    public IActionResult OnGet(string? mode)
    {
        PanelData data = _store.Current;
        if (!SitePages.On(data, SitePages.Find("modes")))
            return NotFound();
        var servers = data.Servers.Where(s => Viewer == null || Viewer.CanUse(s.Name)).Select(s => _registry.Get(s.Name)).ToList();
        Modes = GameModes.Of(servers, _maps, _history.ModeTimes(servers.Select(s => s.Name)));
        var groups = GameModes.Grouped(data.Site.HomeCommands ? CommandGroup.Read(data.Site.HomeCommandsText) : new(), Modes.All);
        General = groups.Where(g => g.Group.ForAll).Select(g => g.Group).ToList();
        Others = groups.Where(g => !g.Group.ForAll && g.Modes.Count == 0).Select(g => g.Group).ToList();
        var everywhere = General.SelectMany(g => g.Lines).Where(l => l.Command.Length > 0).ToList();
        Rows = Modes.All.Select(m =>
        {
            CommandGroup? own = groups.FirstOrDefault(g => g.Modes.Contains(m)).Group;
            var commands = (own?.Lines ?? new()).Where(l => l.Command.Length > 0).Select(l => (l.Command, l.Text, Own: true)).ToList();
            commands.AddRange(everywhere.Where(l => !commands.Any(c => c.Command.Equals(l.Command, StringComparison.OrdinalIgnoreCase))).Select(l => (l.Command, l.Text, false)).ToList());
            return new Row(m, own, commands);
        }).ToList();
        Picked = Rows.FirstOrDefault(r => r.Mode.Label.Equals(mode, StringComparison.OrdinalIgnoreCase));
        return Page();
    }
}
