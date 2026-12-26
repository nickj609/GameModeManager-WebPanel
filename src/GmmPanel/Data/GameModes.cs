using GmmPanel.Agents;

namespace GmmPanel.Data;

// Every game mode of the servers, for the Servers page and the Game modes page: how many maps it has, a picture of one of them
// (each mode its own, while there are enough), and the busiest server that's playing it now. Those come first, then the
// servers' own order. Maps: how many different ones they have together. Switches: a server has more than one mode
public sealed record GameModes(List<GameModes.Mode> All, int Maps, bool Switches)
{
    public sealed record Mode(string Label, int Maps, string? Picture, string? Wide, ServerView? On);   // Wide: the same picture at full size, when there is one

    public static GameModes Of(IEnumerable<ServerView> servers, MapPictures pictures)
    {
        bool switches = false;
        var found = new Dictionary<string, (string Label, List<string> Maps, ServerView? On)>(StringComparer.OrdinalIgnoreCase);
        foreach (ServerView view in servers)
        {
            if (view.Status is not { } status)
                continue;
            switches |= status.Modes.Count > 1;
            var modes = status.Modes.Select(m => (m.Name, m.Label, Maps: (m.DefaultMap is { Length: > 0 } first ? new[] { first } : []).Concat(m.Maps)));
            if (status.Mode.Name.Length > 0 && !status.Modes.Any(m => m.Name.Equals(status.Mode.Name, StringComparison.OrdinalIgnoreCase)))
                modes = modes.Append((status.Mode.Name, status.Mode.Label, new[] { status.Map.Name }));   // A mode its list leaves out
            foreach (var (name, label, maps) in modes)
            {
                var (kept, all, on) = found.GetValueOrDefault(name, (label, new(), null));
                all.AddRange(maps.Where(map => map.Length > 0).Except(all, StringComparer.OrdinalIgnoreCase).ToList());
                if (view.Online && name.Equals(status.Mode.Name, StringComparison.OrdinalIgnoreCase) && status.Players > (on?.Status?.Players ?? -1))
                    on = view;
                found[name] = (kept, all, on);
            }
        }
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = found.Values.OrderByDescending(m => m.On?.Status?.Players ?? -1).Select(m =>
        {
            string? map = m.Maps.FirstOrDefault(map => !used.Contains(map) && pictures.UrlFor(map) != null) ?? m.Maps.FirstOrDefault(map => pictures.UrlFor(map) != null);
            if (map != null)
                used.Add(map);
            return new Mode(m.Label, m.Maps.Count, pictures.UrlFor(map), map == null ? null : pictures.WideFor(map), m.On);
        }).ToList();
        return new(list, found.Values.SelectMany(m => m.Maps).Distinct(StringComparer.OrdinalIgnoreCase).Count(), switches);
    }

    // The modes a group of commands is for, by its title: "Surf, Bhop" has the modes Surf and Bhop, and Surf Easy too when no
    // group is called that. None for a group like "Every mode". Each mode is in one group
    public static List<(CommandGroup Group, List<Mode> Modes)> Grouped(List<CommandGroup> groups, List<Mode> modes, out List<Mode> others)
    {
        var parts = groups.Select(g => g.Title.Split(new[] { ',', '/' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToList();
        int In(Mode mode, Func<string, bool> fits) => parts.FindIndex(p => p.Any(fits));
        var placed = modes.ToLookup(mode => In(mode, p => p.Equals(mode.Label, StringComparison.OrdinalIgnoreCase)) is >= 0 and var same ? same
            : In(mode, p => mode.Label.StartsWith(p + " ", StringComparison.OrdinalIgnoreCase)));
        others = placed[-1].ToList();
        return groups.Select((g, i) => (g, placed[i].ToList())).ToList();
    }
}
