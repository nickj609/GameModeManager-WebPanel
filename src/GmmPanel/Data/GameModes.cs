using GmmPanel.Agents;

namespace GmmPanel.Data;

// Every game mode of the servers, for the Servers page and the Game modes page: how many maps it has, a picture of one of them
// (each mode its own, while there are enough; another mode's map when none of its own has one), how long it was played, and the busiest server that's playing it now. Those
// come first, then the most played, then the servers' own order. Maps: how many different ones they have together. Switches:
// a server has more than one mode
public sealed record GameModes(List<GameModes.Mode> All, int Maps, bool Switches)
{
    // Maps: the picture's first. Shown: the map in the picture, which can be another mode's. Played: in seconds (History.ModeTimes)
    public sealed record Mode(string Label, List<string> Maps, string? Picture = null, ServerView? On = null, long Played = 0, Dictionary<string, string>? Rules = null, string? Shown = null);

    public static GameModes Of(IEnumerable<ServerView> servers, MapPictures pictures, Dictionary<string, long> played, Backgrounds? scenes = null)
    {
        bool switches = false;
        var found = new Dictionary<string, (string Label, List<string> Maps, ServerView? On, Dictionary<string, string>? Rules)>(StringComparer.OrdinalIgnoreCase);
        foreach (ServerView view in servers)
        {
            if (view.Status is not { } status)
                continue;
            switches |= status.Modes.Count > 1;
            var modes = status.Modes.Select(m => (m.Name, m.Label, m.Rules, Maps: (m.DefaultMap is { Length: > 0 } first ? new[] { first } : []).Concat(m.Maps)));
            if (status.Mode.Name.Length > 0 && !status.Modes.Any(m => m.Name.Equals(status.Mode.Name, StringComparison.OrdinalIgnoreCase)))
                modes = modes.Append((status.Mode.Name, status.Mode.Label, null, new[] { status.Map.Name }));   // A mode its list leaves out
            foreach (var (name, label, rules, maps) in modes)
            {
                var (kept, all, on, set) = found.GetValueOrDefault(name, (label, new(), null, null));
                all.AddRange(maps.Where(map => map.Length > 0).Except(all, StringComparer.OrdinalIgnoreCase).ToList());
                if (view.Online && name.Equals(status.Mode.Name, StringComparison.OrdinalIgnoreCase) && status.Players > (on?.Status?.Players ?? -1))
                {
                    on = view;
                    set = rules ?? set;   // Servers can set a mode up differently: as on the one it's linked to
                }
                found[name] = (kept, all, on, set ?? rules);
            }
        }
        var used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // How many modes show a map
        var list = found.Values.OrderByDescending(m => m.On?.Status?.Players ?? -1).ThenByDescending(m => played.GetValueOrDefault(m.Label)).Select(m =>
        {
            string? map = m.Maps.FirstOrDefault(map => !used.ContainsKey(map) && pictures.UrlFor(map) != null) ?? m.Maps.FirstOrDefault(map => pictures.UrlFor(map) != null);
            if (map != null)
                used[map] = used.GetValueOrDefault(map) + 1;
            return new Mode(m.Label, m.Maps.OrderByDescending(other => other == map).ToList(), pictures.UrlFor(map), m.On, played.GetValueOrDefault(m.Label), m.Rules, map);
        }).ToList();
        if (list.Any(m => m.Shown == null))
        {
            // One that fills the mode's banner before one that's only small, then the one the fewest modes show
            var scenic = (scenes?.Pictures() ?? []).Select(b => b.Map).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var spare = found.Values.SelectMany(m => m.Maps).Concat(WellKnown).Distinct(StringComparer.OrdinalIgnoreCase).Where(map => pictures.UrlFor(map) != null)
                .Select(map => (Map: map, Small: !scenic.Contains(map) && pictures.BannerFor(map) == null)).ToList();
            list = list.Select(m =>
            {
                if (m.Shown != null || spare.Count == 0)
                    return m;
                string map = spare.MinBy(s => (s.Small, used.GetValueOrDefault(s.Map))).Map;
                used[map] = used.GetValueOrDefault(map) + 1;
                return m with { Picture = pictures.UrlFor(map), Shown = map };
            }).ToList();
        }
        return new(list, found.Values.SelectMany(m => m.Maps).Distinct(StringComparer.OrdinalIgnoreCase).Count(), switches);
    }

    private static readonly string[] WellKnown = ["de_dust2", "de_mirage", "de_inferno", "de_nuke", "de_ancient", "de_anubis", "de_overpass", "de_vertigo"];

    // The modes a group of commands is for, by its title: "Surf, Bhop" has the modes Surf and Bhop, and Surf Easy too when no
    // group is called that. None for one that's for every mode, or that names none of them. Each mode is in one group
    public static List<(CommandGroup Group, List<Mode> Modes)> Grouped(List<CommandGroup> groups, List<Mode> modes)
    {
        var parts = groups.Select(g => g.ForAll ? [] : g.Title.Split(new[] { ',', '/' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToList();
        int In(Mode mode, Func<string, bool> fits) => parts.FindIndex(p => p.Any(fits));
        var placed = modes.ToLookup(mode => In(mode, p => p.Equals(mode.Label, StringComparison.OrdinalIgnoreCase)) is >= 0 and var same ? same
            : In(mode, p => mode.Label.StartsWith(p + " ", StringComparison.OrdinalIgnoreCase)));
        return groups.Select((g, i) => (g, placed[i].ToList())).ToList();
    }

    // For where only a few fit: what works in every mode, then the commands of the most played modes, then groups of no mode in
    // particular, and last the ones that are only words
    public static List<CommandGroup> MostPlayed(List<CommandGroup> groups, List<Mode> modes) => Grouped(groups, modes)
        .OrderBy(g => !g.Group.Typed ? 3 : g.Group.ForAll ? 0 : g.Modes.Count > 0 ? 1 : 2).ThenByDescending(g => g.Modes.Select(m => m.Played).DefaultIfEmpty().Max())
        .Select(g => g.Group).ToList();
}
