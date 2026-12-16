namespace GmmPanel.Data;

// Rank emblems for the Ranks board and profiles: data/ranks/<number>.png (or .svg, .webp), by the rank's place in K4-System's
// list (0 unranked, 1 the lowest). tools/GameArt fills it with CS2's 18 competitive emblems from the owner's installed game;
// the owner can put their own there. Without one, the page draws chevrons. Nothing here is in git or a release.
public sealed class RankPictures
{
    private const int Highest = 18;   // As K4's scoreboard: ranks past the last emblem share it
    private static readonly (string Ext, string Type)[] Types = { (".svg", "image/svg+xml"), (".png", "image/png"), (".webp", "image/webp") };

    public RankPictures(PanelStore store)
    {
        Folder = Path.Combine(store.DataDirectory, "ranks");
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }

    public string? UrlFor(int number)
    {
        foreach (int n in new[] { number, Math.Clamp(number, 0, Highest) }.Distinct())
            foreach (var (ext, _) in Types)
                if (File.Exists(Path.Combine(Folder, n + ext)))
                    return $"/ranks/{n}{ext}";
        return null;
    }

    public (string Path, string Type)? Find(string file)
    {
        string ext = Path.GetExtension(file);
        string? type = Types.FirstOrDefault(t => t.Ext == ext).Type;
        if (type == null || !int.TryParse(Path.GetFileNameWithoutExtension(file), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number))
            return null;
        string path = Path.Combine(Folder, number + ext);
        return File.Exists(path) ? (path, type) : null;
    }
}
