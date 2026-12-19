namespace GmmPanel.Data;

// Map pictures for the dashboard cards and server pages: data/maps/<map>.png (or .jpg, .webp), and <map>.wide.jpg for banners, shown to everyone. tools/GameArt
// fills it with CS2's own map screenshots from the owner's installed game, and with --workshop each Workshop map's Steam
// preview (its big Workshop screenshot for the banner, with a Steam Web API key). Nothing here is in git or a release.
public sealed class MapPictures
{
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".webp"] = "image/webp"
    };

    public MapPictures(PanelStore store)
    {
        Folder = Path.Combine(store.DataDirectory, "maps");
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }

    // The picture's address for a map name, or null
    public string? UrlFor(string? map)
    {
        if (string.IsNullOrEmpty(map) || !IsName(map))
            return null;
        foreach (string ext in Types.Keys)
            if (File.Exists(Path.Combine(Folder, map + ext)))
                return $"/maps/{Uri.EscapeDataString(map + ext)}";
        return null;
    }

    // A profile's banner when they haven't picked one: the map played most (the last 90 days) on the server they play on most,
    // tried on their next servers when it has no wide picture. Null: no play history yet, or no wide pictures (the pattern shows)
    public string? MainMapFor(History history, string steamId)
    {
        if (history.Player(steamId) is not { ServerSeconds.Count: > 0 } player)
            return null;
        DateTimeOffset since = DateTimeOffset.UtcNow.AddDays(-90);
        foreach (string server in player.ServerSeconds.OrderByDescending(s => s.Value).Take(3).Select(s => s.Key))
            foreach (History.MapTotal map in history.TopMaps(new[] { server }, since, 5))
                if (WideFor(map.Map) is { } url)   // The wide copy only: a small card picture blurs across a banner
                    return url;
        return null;
    }

    // The map's wide copy for banners (<map>.wide.jpg, up to 1280x720, from tools/GameArt), or null
    public string? WideFor(string? map) => string.IsNullOrEmpty(map) ? null : UrlFor(map + ".wide");

    public (string Path, string Type)? Find(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file);
        if (!IsName(name) || !Types.TryGetValue(ext, out string? type))
            return null;
        string path = Path.Combine(Folder, name + ext);
        return File.Exists(path) ? (path, type) : null;
    }

    // Map names only: letters, digits, _ - and dots inside
    private static bool IsName(string name) => name.Length is > 0 and <= 80 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') && !name.Contains("..");
}
