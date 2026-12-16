namespace GmmPanel.Data;

// Mission icons: data/icons/<name>.png (or .svg, .webp), white on clear. tools/GameArt fills it with CS2's own icons (the
// killfeed's and the interface's) from the owner's installed game, the ones K4-System shows in its in-game menu. Without
// them the page uses the panel's own icons. Nothing here is in git or a release.
public sealed class MissionIcons
{
    private static readonly (string Ext, string Type)[] Types = { (".png", "image/png"), (".svg", "image/svg+xml"), (".webp", "image/webp") };

    public MissionIcons(PanelStore store)
    {
        Folder = Path.Combine(store.DataDirectory, "icons");
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }

    public string? UrlFor(string? name) => name == null || !IsName(name) ? null
        : Types.Where(t => File.Exists(Path.Combine(Folder, name + t.Ext))).Select(t => $"/icons/{name}{t.Ext}").FirstOrDefault();

    public (string Path, string Type)? Find(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file);
        string? type = Types.FirstOrDefault(t => t.Ext == ext).Type;
        if (type == null || !IsName(name))
            return null;
        string path = Path.Combine(Folder, name + ext);
        return File.Exists(path) ? (path, type) : null;
    }

    private static bool IsName(string name) => name.Length is > 0 and <= 40 && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');
}
