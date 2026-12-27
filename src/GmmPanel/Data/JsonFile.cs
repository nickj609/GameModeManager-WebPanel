using System.Text.Json;

namespace GmmPanel.Data;

// The panel's JSON files: panel.json, discord.json and the caches, each read whole and written whole on every change, and
// the old files the stores import into panel.db (tickets.json, notes.json ...). A save writes <name>.tmp, flushes it to disk
// and then swaps it in, so a crash or a power cut mid-save never leaves half a file. A file that can't be read is moved aside
// as <name>.corrupt-<time>.json and the store starts empty, so its next save can't write over what may still be recovered by
// hand; the log says so, and Site settings → Status lists it until it's dealt with. panel.json never starts empty: it holds
// the admins and tokens (PanelStore), and one broken while the panel runs is only copied aside, by the save that replaces it.
public static class JsonFile
{
    public const string Aside = ".corrupt-";

    public static T Load<T>(string path, JsonSerializerOptions json, ILogger logger) where T : new()
    {
        if (!File.Exists(path))
            return new T();
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), json) ?? new T();
        }
        catch (JsonException error)
        {
            string aside = MoveAside(path);
            logger.LogWarning("{File} couldn't be read ({Error}). It's kept as {Aside} and the panel started a new one: fix it and put it back while the panel is stopped, or restore a backup",
                Path.GetFileName(path), error.Message, Path.GetFileName(aside));
            return new T();
        }
    }

    public static void Save<T>(string path, T value, JsonSerializerOptions json) => Write(path, JsonSerializer.SerializeToUtf8Bytes(value, json));

    public static void Write(string path, byte[] utf8)
    {
        string temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(utf8);
            file.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    // The files moved aside in a folder (the data folder, its history), newest first, with the name each one had
    public static List<(string File, string Kept)> Unreadable(string folder) =>
        (Directory.Exists(folder) ? Directory.GetFiles(folder, "*" + Aside + "*") : Array.Empty<string>())
            .Select(Path.GetFileName).OfType<string>()
            .Select(kept => (At: kept.IndexOf(Aside, StringComparison.Ordinal), Kept: kept))
            .OrderByDescending(f => Path.GetFileNameWithoutExtension(f.Kept)[(f.At + Aside.Length)..], StringComparer.Ordinal)
            .Select(f => (f.Kept[..f.At] + Path.GetExtension(f.Kept), f.Kept)).ToList();

    // If it can't be moved the store doesn't start, rather than start empty and later save over it
    private static string MoveAside(string path)
    {
        string aside = AsideName(path);
        File.Move(path, aside);
        return aside;
    }

    // A copy of one that's about to be replaced: the file itself stays where it is until then. The copy's name
    public static string KeepCopy(string path)
    {
        string aside = AsideName(path);
        File.Copy(path, aside);
        return Path.GetFileName(aside);
    }

    // <name>.corrupt-<yyyyMMdd-HHmmss>.json beside it (-2, -3 ... when that's taken)
    private static string AsideName(string path)
    {
        string folder = Path.GetDirectoryName(path)!, name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        string stamp = GmmPanel.Data.PanelTime.Now.ToString("yyyyMMdd-HHmmss");
        string aside = Path.Combine(folder, $"{name}{Aside}{stamp}{ext}");
        for (int n = 2; File.Exists(aside); n++)
            aside = Path.Combine(folder, $"{name}{Aside}{stamp}-{n}{ext}");
        return aside;
    }
}
