using System.Text;
using SkiaSharp;
using SteamDatabase.ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;

// GameArt: takes CS2's own map screenshots out of an installed game and writes them where the panel reads them, so the
// panel can show the game's art without carrying any of it:
//   data/backgrounds/<map>.jpg   for each of CS2's menu scenes (Settings, Menu Scenery), its map's 1080p screenshot; the
//                                panel shows it as the scene's name ("Dust II") and "Auto" while a server is on that map
//   data/maps/<map>.jpg          the same, cropped square, for the server cards and pages
//   data/ranks/<0-18>.png        the competitive rank emblems, for K4-System's ranks (0 is unranked)
//   data/icons/<name>.png        the killfeed and interface icons K4-System's missions use
// Run it on a machine with CS2 (or the game server's own install) and point it at the panel's data folder; run it again
// after a CS2 update that adds maps. Nothing is overwritten unless --replace is given, so the owner's own pictures stay.
//
//   dotnet run --project tools/GameArt -- <CS2 folder or pak01_dir.vpk> <panel data folder> [--only backgrounds,maps,ranks,icons] [--replace]

const string Screenshots = "panorama/images/map_icons/screenshots/1080p/";
// CS2's menu scenes (maps/<map>_vanity.vpk) that have a map screenshot, without Ancient's night one; Warehouse is menu-only,
// with no picture in the game.
// The panel names them (Data/Backgrounds.cs MenuScenes).
string[] menuScenes = { "de_ancient", "de_anubis", "ar_baggage", "de_cache", "de_dust2", "de_inferno", "cs_italy",
    "de_mirage", "de_nuke", "cs_office", "de_overpass", "de_train", "de_vertigo" };

if (args.Length < 2 || args.Contains("--help"))
{
    Console.WriteLine("""
        GameArt: CS2's menu scenery as backgrounds, its map screenshots as map pictures, and its rank emblems and icons, for the GameModeManager panel.

          dotnet run --project tools/GameArt -- <CS2 folder or pak01_dir.vpk> <panel data folder> [options]

          --only <list>    backgrounds, maps, ranks, icons (comma-separated; all without it)
          --replace        overwrite pictures already there (the owner's own uploads are kept without it)
        """);
    return 1;
}

string vpkPath = FindVpk(args[0]);
string dataFolder = Path.GetFullPath(args[1]);
bool replace = args.Contains("--replace");
HashSet<string> only = (Value("--only") ?? "backgrounds,maps,ranks,icons").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

if (!Directory.Exists(dataFolder))
{
    Console.Error.WriteLine($"No folder at {dataFolder}. Point it at the panel's data folder (the one with panel.json).");
    return 1;
}

using var package = new Package();
package.Read(vpkPath);
Console.WriteLine($"Reading {vpkPath}");

int written = 0, kept = 0;

// Map screenshots: <map>_png.vtex_c. A map with several (ar_baggage_1, _2 ...) also has the plain one; only the plain one
// is used, so each map gets one picture
if (only.Contains("backgrounds") || only.Contains("maps"))
{
    var shots = package.Entries!.TryGetValue("vtex_c", out var textures)
        ? textures.Where(e => (e.DirectoryName + "/").Equals(Screenshots, StringComparison.OrdinalIgnoreCase) && e.FileName.EndsWith("_png", StringComparison.OrdinalIgnoreCase))
            .Select(e => (Entry: e, Map: e.FileName[..^4]))
            .Where(s => !System.Text.RegularExpressions.Regex.IsMatch(s.Map, @"_\d+$") && s.Map is not ("random" or "lobby_mapveto"))
            .OrderBy(s => s.Map).ToList()
        : new();
    Console.WriteLine($"{shots.Count} map screenshots");
    foreach (var (entry, map) in shots)
    {
        using SKBitmap? picture = Texture(entry);
        if (picture == null)
        {
            Console.WriteLine($"  {map}: couldn't decode, skipped");
            continue;
        }
        if (only.Contains("backgrounds") && menuScenes.Contains(map))
            Save(picture, Path.Combine(dataFolder, "backgrounds"), map, ".jpg", 1920, 1080, square: false);
        if (only.Contains("maps"))
            Save(picture, Path.Combine(dataFolder, "maps"), map, ".jpg", 512, 512, square: true);
    }
}

// The rank emblems are vector drawings of up to 550 KB: drawn here as small pictures
if (only.Contains("ranks"))
{
    int found = Enumerable.Range(0, 19).Count(number => Drawing($"panorama/images/icons/skillgroups/skillgroup{number}", "ranks", number.ToString(), 240, 96));
    Console.WriteLine($"{found} rank emblems");
}

// Mission icons: the killfeed's weapons and signs (dn_), and the interface icons K4-System's missions use
if (only.Contains("icons"))
{
    string[] weapons = { "ak47", "aug", "awp", "bizon", "cz75a", "deagle", "elite", "famas", "fiveseven", "g3sg1", "galilar", "glock", "hkp2000", "m249", "m4a1", "m4a1_silencer",
        "mac10", "mag7", "mp5sd", "mp7", "mp9", "negev", "nova", "p250", "p90", "revolver", "sawedoff", "scar20", "sg556", "ssg08", "taser", "tec9", "ump45", "usp_silencer", "xm1014",
        "knife", "hegrenade", "molotov", "incgrenade", "flashbang_assist", "defuser" };
    string[] signs = { "blind_kill", "domination", "inairkill", "penetrate", "revenge", "smoke_kill" };
    string[] ui = { "kill", "kill_headshot", "stat_assists", "stat_mvps", "trophy", "bomb_c4", "hostage_rescued", "clock", "play", "winner_ribbon", "crosshair", "first_person",
        "multipleenemieshere", "icon_star_multi", "shield", "health", "mission_star" };
    var missing = weapons.Where(n => !Drawing($"panorama/images/icons/equipment/{n}", "icons", n, 160, 64))
        .Concat(signs.Where(n => !Drawing($"panorama/images/hud/deathnotice/{n}", "icons", "dn_" + n, 160, 64)))
        .Concat(ui.Where(n => !Drawing($"panorama/images/icons/ui/{n}", "icons", n, 160, 64))).ToList();
    Console.WriteLine($"{weapons.Length + signs.Length + ui.Length - missing.Count} mission icons{(missing.Count > 0 ? $"; not in this game: {string.Join(", ", missing)}" : "")}");
}

Console.WriteLine($"Done: {written} written, {kept} already there (kept{(replace ? "" : "; --replace overwrites them")}).");
return 0;

string? Value(string name)
{
    int at = Array.IndexOf(args, name);
    return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
}

static string FindVpk(string path)
{
    if (File.Exists(path))
        return path;
    foreach (string candidate in new[] { Path.Combine(path, "game", "csgo", "pak01_dir.vpk"), Path.Combine(path, "csgo", "pak01_dir.vpk"), Path.Combine(path, "pak01_dir.vpk") })
        if (File.Exists(candidate))
            return candidate;
    throw new FileNotFoundException($"No pak01_dir.vpk under {path}. Give the CS2 folder (…\\Counter-Strike Global Offensive) or the file itself.");
}

// One of the game's vector drawings as a PNG in the data folder; false when the game hasn't got it
bool Drawing(string path, string folder, string name, int width, int height)
{
    if (package.FindEntry(path + ".vsvg_c") is not { } entry)
        return false;
    package.ReadEntry(entry, out byte[] bytes);
    using var resource = new Resource();
    resource.Read(new MemoryStream(bytes));
    using var svg = new Svg.Skia.SKSvg();
    if (resource.DataBlock is not Panorama drawing || svg.Load(new MemoryStream(drawing.Data)) is not { } picture || picture.CullRect is not { Width: > 0, Height: > 0 } size)
        return false;
    float scale = Math.Min(width / size.Width, height / size.Height);
    using var bitmap = new SKBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), SKColorType.Rgba8888, SKAlphaType.Premul);
    using (var canvas = new SKCanvas(bitmap))
    {
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(scale);
        canvas.Translate(-size.Left, -size.Top);
        canvas.DrawPicture(picture);
    }
    Save(bitmap, Path.Combine(dataFolder, folder), name, ".png", width, height, square: false);
    return true;
}

SKBitmap? Texture(PackageEntry entry)
{
    package.ReadEntry(entry, out byte[] bytes);
    using var resource = new Resource();
    resource.Read(new MemoryStream(bytes));
    return resource.DataBlock is Texture texture ? texture.GenerateBitmap() : null;
}

// Writes the picture at most width x height (the middle square when square), as JPEG or PNG; keeps a picture already
// there (any type) unless --replace
void Save(SKBitmap source, string folder, string name, string ext, int width, int height, bool square)
{
    Directory.CreateDirectory(folder);
    string[] existing = new[] { ".png", ".jpg", ".jpeg", ".webp", ".svg" }.Select(e => Path.Combine(folder, name + e)).Where(File.Exists).ToArray();
    if (existing.Length > 0 && !replace)
    {
        kept++;
        return;
    }
    foreach (string old in existing)
        File.Delete(old);

    SKRectI crop = square
        ? new SKRectI((source.Width - Math.Min(source.Width, source.Height)) / 2, (source.Height - Math.Min(source.Width, source.Height)) / 2,
            (source.Width + Math.Min(source.Width, source.Height)) / 2, (source.Height + Math.Min(source.Width, source.Height)) / 2)
        : new SKRectI(0, 0, source.Width, source.Height);
    float scale = Math.Min(1f, Math.Min((float)width / crop.Width, (float)height / crop.Height));
    int w = Math.Max(1, (int)Math.Round(crop.Width * scale)), h = Math.Max(1, (int)Math.Round(crop.Height * scale));
    using var output = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
    using (var canvas = new SKCanvas(output))
    {
        canvas.Clear(SKColors.Transparent);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, new SKRect(crop.Left, crop.Top, crop.Right, crop.Bottom), new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
    }
    using SKData data = output.Encode(ext == ".png" ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 88);
    File.WriteAllBytes(Path.Combine(folder, name + ext), data.ToArray());
    written++;
}
