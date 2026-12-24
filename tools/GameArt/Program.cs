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
//   data/maps/<map>.wide.jpg     the same, up to 1280x720, for the banners on server pages and profiles
//   data/maps/<map>.thumb.webp   each map picture there (the owner's too) at 88x60, twice the size list rows draw it, so the
//                                home page doesn't load full pictures for its small ones
//   data/ranks/<0-18>.png        the competitive rank emblems, for K4-System's ranks (0 is unranked)
//   data/icons/<name>.png        the killfeed and interface icons K4-System's missions use
// Run it on a machine with CS2 (or the game server's own install) and point it at the panel's data folder; run it again
// after a CS2 update that adds maps. Nothing is overwritten unless --replace is given, so the owner's own pictures stay.
// --only thumbs makes the small copies alone, for the pictures already in the data folder: no game needed.
//
// Workshop maps aren't in the game, so --workshop takes a list of them (the server's gamemodes_server.txt, or lines of
// "<map> <Workshop ID>") and asks Steam for each map's preview: the square picture and a wide copy. The Workshop preview is
// small (about 640 wide); with a Steam Web API key in STEAM_WEB_API_KEY the wide copy comes from the map's first Workshop
// screenshot at least 1280 wide instead. Without a CS2 folder, only the Workshop maps are made.
//
//   dotnet run --project tools/GameArt -- <CS2 folder or pak01_dir.vpk> <panel data folder> [--only backgrounds,maps,thumbs,ranks,icons] [--replace]
//   dotnet run --project tools/GameArt -- <panel data folder> --workshop <gamemodes_server.txt or list> [--replace]
//   dotnet run --project tools/GameArt -- <panel data folder> --only thumbs [--replace]

const string Screenshots = "panorama/images/map_icons/screenshots/1080p/";
// The banner size: wide enough for a desktop banner without stretching
const int WideWidth = 1280, WideHeight = 720;
// The list rows' size (site.css .map-log-pic is 44x30), twice over for sharp screens; MapPictures.RowPicture says the same
const int ThumbWidth = 88, ThumbHeight = 60;
// CS2's menu scenes (maps/<map>_vanity.vpk) that have a map screenshot, without Ancient's night one; Warehouse is menu-only,
// with no picture in the game.
// The panel names them (Data/Backgrounds.cs MenuScenes).
string[] menuScenes = { "de_ancient", "de_anubis", "ar_baggage", "de_cache", "de_dust2", "de_inferno", "cs_italy",
    "de_mirage", "de_nuke", "cs_office", "de_overpass", "de_train", "de_vertigo" };

// The arguments that aren't options or their values: the CS2 folder (optional with --workshop) and the data folder
string? workshopList = Value("--workshop");
string[] positional = args.Where((a, i) => !a.StartsWith("--") && !(i > 0 && args[i - 1] is "--only" or "--workshop")).ToArray();
HashSet<string> only = (Value("--only") ?? "backgrounds,maps,thumbs,ranks,icons").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
// The small copies come with the map pictures (official or Workshop), or alone for the pictures already there
bool thumbs = only.Contains("thumbs") || only.Contains("maps") || workshopList != null;
if (positional.Length is < 1 or > 2 || (positional.Length < 2 && workshopList == null && !(only.Count == 1 && only.Contains("thumbs"))) || args.Contains("--help"))
{
    Console.WriteLine("""
        GameArt: CS2's menu scenery as backgrounds, its map screenshots as map pictures, and its rank emblems and icons, for the GameModeManager panel.
        With --workshop, also the pictures of your Workshop maps, from Steam.

          dotnet run --project tools/GameArt -- <CS2 folder or pak01_dir.vpk> <panel data folder> [options]
          dotnet run --project tools/GameArt -- <panel data folder> --workshop <file> [--replace]
          dotnet run --project tools/GameArt -- <panel data folder> --only thumbs [--replace]

          --only <list>      backgrounds, maps, thumbs, ranks, icons (comma-separated; all without it). thumbs: the small
                             copies of the map pictures already in the data folder, for the list rows
          --workshop <file>  Workshop maps to fetch: the server's gamemodes_server.txt, or lines of "<map> <Workshop ID>"
          --replace          overwrite pictures already there (the owner's own uploads are kept without it)

        Set STEAM_WEB_API_KEY (https://steamcommunity.com/dev/apikey) for sharper Workshop banners: the map's big Workshop
        screenshot instead of its small preview.
        """);
    return 1;
}

string? vpkPath = positional.Length == 2 ? FindVpk(positional[0]) : null;
string dataFolder = Path.GetFullPath(positional[^1]);
bool replace = args.Contains("--replace");

if (!Directory.Exists(dataFolder))
{
    Console.Error.WriteLine($"No folder at {dataFolder}. Point it at the panel's data folder (the one with panel.json).");
    return 1;
}
if (workshopList != null && !File.Exists(workshopList))
{
    Console.Error.WriteLine($"No file at {Path.GetFullPath(workshopList)}. Give the server's gamemodes_server.txt, or a list of \"<map> <Workshop ID>\" lines.");
    return 1;
}

int written = 0, kept = 0;

using var package = new Package();
if (vpkPath != null)
{
    package.Read(vpkPath);
    Console.WriteLine($"Reading {vpkPath}");
}
else
    only.Clear();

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
            Save(picture, Path.Combine(dataFolder, "backgrounds"), map, ".jpg", 1920, 1080, Fit.Within);
        if (only.Contains("maps"))
        {
            Save(picture, Path.Combine(dataFolder, "maps"), map, ".jpg", 512, 512, Fit.Square);
            Save(picture, Path.Combine(dataFolder, "maps"), map + ".wide", ".jpg", WideWidth, WideHeight, Fit.Wide);
        }
    }
}

// Workshop maps: each one's Steam preview, and with a key its first big Workshop screenshot for the wide copy
if (workshopList != null)
    await Workshop(workshopList);

// The list rows' small copies, of every map picture now in the folder
if (thumbs)
    Thumbs();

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
    Save(bitmap, Path.Combine(dataFolder, folder), name, ".png", width, height, Fit.Within);
    return true;
}

// The Workshop maps in a list: gamemodes_server.txt's "workshop/<ID>/<map>" entries, or "<map> <ID>" lines (any separator,
// "#" starts a comment). The map is the name the server reports, so the panel finds the picture by it
static Dictionary<string, string> ReadWorkshopList(string file)
{
    var maps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (string raw in File.ReadLines(file))
    {
        string line = raw.Split('#', 2)[0].Split("//", 2)[0];
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(line, @"workshop/(\d+)/([\w.-]+)"))
            maps.TryAdd(m.Groups[2].Value, m.Groups[1].Value);
        if (!line.Contains("workshop/") && System.Text.RegularExpressions.Regex.Match(line, @"^\s*""?([\w.-]+)""?[\s=:,]+""?(?:ws:)?(\d{5,})""?\s*$") is { Success: true } plain)
            maps.TryAdd(plain.Groups[1].Value, plain.Groups[2].Value);
    }
    return maps;
}

async Task Workshop(string file)
{
    Dictionary<string, string> maps = ReadWorkshopList(file);
    Console.WriteLine($"{maps.Count} Workshop maps in {Path.GetFileName(file)}");
    if (maps.Count == 0)
        return;
    string folder = Path.Combine(dataFolder, "maps");
    string? key = Environment.GetEnvironmentVariable("STEAM_WEB_API_KEY");
    if (string.IsNullOrWhiteSpace(key))
    {
        key = null;
        Console.WriteLine("  No STEAM_WEB_API_KEY: banners use the small Workshop preview");
    }
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("GameArt/1.0");

    // Only the maps missing a picture, or (with a key) a full-width banner; all of them with --replace
    var todo = maps.Keys.Where(map => replace || Existing(folder, map).Length == 0 || Existing(folder, map + ".wide").Length == 0
        || (key != null && WidthOf(Existing(folder, map + ".wide")[0]) < WideWidth)).ToList();
    if (todo.Count < maps.Count)
        Console.WriteLine($"  {maps.Count - todo.Count} already have their pictures");
    var noPreview = new List<string>();
    for (int start = 0; start < todo.Count; start += 100)
    {
        var batch = todo.Skip(start).Take(100).ToList();

        // The previews: GetPublishedFileDetails needs no key
        var form = new Dictionary<string, string> { ["itemcount"] = batch.Count.ToString() };
        for (int i = 0; i < batch.Count; i++)
            form[$"publishedfileids[{i}]"] = maps[batch[i]];
        var previews = new Dictionary<string, string>();
        try
        {
            using var answer = await http.PostAsync("https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", new FormUrlEncodedContent(form));
            answer.EnsureSuccessStatusCode();
            using var json = System.Text.Json.JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
            foreach (var item in Items(json))
                if (item.TryGetProperty("preview_url", out var url) && url.GetString() is { Length: > 0 } link)
                    previews[Id(item)] = link;
        }
        catch (Exception e)
        {
            Console.WriteLine($"  Steam didn't answer for the previews: {e.Message}");
            return;
        }

        // The screenshots: GetDetails lists them with a key (the key goes only to Steam, never into a file or the output)
        var screenshots = new Dictionary<string, List<string>>();
        if (key != null)
        {
            var query = new StringBuilder($"key={Uri.EscapeDataString(key)}&includeadditionalpreviews=true");
            for (int i = 0; i < batch.Count; i++)
                query.Append($"&publishedfileids%5B{i}%5D={maps[batch[i]]}");
            try
            {
                using var answer = await http.GetAsync($"https://api.steampowered.com/IPublishedFileService/GetDetails/v1/?{query}");
                if (answer.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
                    throw new InvalidOperationException("Steam refused the key; check STEAM_WEB_API_KEY");
                answer.EnsureSuccessStatusCode();
                using var json = System.Text.Json.JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
                foreach (var item in Items(json))
                    if (item.TryGetProperty("previews", out var list) && list.ValueKind == System.Text.Json.JsonValueKind.Array)
                        screenshots[Id(item)] = list.EnumerateArray()
                            .Where(p => p.TryGetProperty("preview_type", out var type) && type.GetInt32() == 0 && p.TryGetProperty("url", out _))
                            .Select(p => p.GetProperty("url").GetString()!).Take(4).ToList();
            }
            catch (Exception e)
            {
                Console.WriteLine($"  No screenshots: {e.Message}");
                key = null;
            }
        }

        foreach (string map in batch)
        {
            if (!previews.TryGetValue(maps[map], out string? link) || await Download(http, link) is not { } preview)
            {
                noPreview.Add(map);
                continue;
            }
            using (preview)
            {
                Save(preview, folder, map, ".jpg", 512, 512, Fit.Square);
                // The banner from the first screenshot at least 1280 wide; else the preview, at its own size (the panel
                // shows a small picture sharp over a blurred copy rather than stretched)
                SKBitmap? wide = null;
                foreach (string shot in screenshots.GetValueOrDefault(maps[map]) ?? new())
                {
                    wide = await Download(http, shot);
                    if (wide is { Width: >= WideWidth })
                        break;
                    wide?.Dispose();
                    wide = null;
                }
                using (wide)
                    Save(wide ?? preview, folder, map + ".wide", ".jpg", WideWidth, WideHeight, Fit.Wide, upgradeBelow: wide != null ? WideWidth : 0);
            }
        }
        Console.WriteLine($"  Workshop maps: {Math.Min(start + 100, todo.Count)} / {todo.Count}");
    }
    if (noPreview.Count > 0)
        Console.WriteLine($"  No Steam preview for: {string.Join(", ", noPreview)} (check the Workshop ID, or upload a picture under Site settings)");
    Console.WriteLine("  Workshop previews belong to their authors; credit them as the Workshop page asks.");

    static IEnumerable<System.Text.Json.JsonElement> Items(System.Text.Json.JsonDocument json) =>
        json.RootElement.TryGetProperty("response", out var response) && response.TryGetProperty("publishedfiledetails", out var items)
            ? items.EnumerateArray() : Enumerable.Empty<System.Text.Json.JsonElement>();
    static string Id(System.Text.Json.JsonElement item) => item.GetProperty("publishedfileid").ToString().Trim('"');
}

// A small copy of each map picture in data/maps (<map>.thumb.webp), the owner's own uploads too, from the file the panel
// shows (the first of .png, .jpg, .jpeg, .webp, as MapPictures picks it): made again when that picture is newer, so a row
// never shows another picture than the card. The banners (.wide) need none
void Thumbs()
{
    string folder = Path.Combine(dataFolder, "maps");
    if (!Directory.Exists(folder))
        return;
    string[] order = { ".png", ".jpg", ".jpeg", ".webp" };
    var pictures = Directory.EnumerateFiles(folder)
        .Select(file => (File: file, Name: Path.GetFileNameWithoutExtension(file), Ext: Path.GetExtension(file).ToLowerInvariant()))
        .Where(p => order.Contains(p.Ext) && !p.Name.EndsWith(".wide", StringComparison.OrdinalIgnoreCase) && !p.Name.EndsWith(".thumb", StringComparison.OrdinalIgnoreCase))
        .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => g.OrderBy(p => Array.IndexOf(order, p.Ext)).First())
        .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    int before = written;
    foreach (var (file, name, _) in pictures)
    {
        string[] thumb = Existing(folder, name + ".thumb");
        // Kept while it's as new as its picture; older (a new upload, or a picture copied in), it's made again
        if (thumb.Length > 0 && !replace)
        {
            if (File.GetLastWriteTimeUtc(thumb[0]) >= File.GetLastWriteTimeUtc(file).AddSeconds(-2))
            {
                kept++;
                continue;
            }
            foreach (string old in thumb)
                File.Delete(old);
        }
        using SKBitmap? picture = SKBitmap.Decode(file);
        if (picture == null)
        {
            Console.WriteLine($"  {Path.GetFileName(file)}: couldn't decode, no small copy");
            continue;
        }
        Save(picture, folder, name + ".thumb", ".webp", ThumbWidth, ThumbHeight, Fit.Wide);
    }
    Console.WriteLine($"{pictures.Count} map pictures, {written - before} small copies made");
}

static async Task<SKBitmap?> Download(HttpClient http, string url)
{
    try
    {
        byte[] bytes = await http.GetByteArrayAsync(url);
        return SKBitmap.Decode(bytes);
    }
    catch (Exception)
    {
        return null;
    }
}

static string[] Existing(string folder, string name) =>
    new[] { ".png", ".jpg", ".jpeg", ".webp", ".svg" }.Select(e => Path.Combine(folder, name + e)).Where(File.Exists).ToArray();

static int WidthOf(string file)
{
    using var codec = SKCodec.Create(file);
    return codec?.Info.Width ?? 0;
}

SKBitmap? Texture(PackageEntry entry)
{
    package.ReadEntry(entry, out byte[] bytes);
    using var resource = new Resource();
    resource.Read(new MemoryStream(bytes));
    return resource.DataBlock is Texture texture ? texture.GenerateBitmap() : null;
}

// Writes the picture at most width x height, as JPEG, PNG or WebP (by ext): whole (Within), its middle square (Square), or its
// middle at width:height (Wide). Keeps a picture already there (any type) unless --replace, or unless it's narrower than
// upgradeBelow (a banner made from a small preview, now that a big screenshot is here)
void Save(SKBitmap source, string folder, string name, string ext, int width, int height, Fit fit, int upgradeBelow = 0)
{
    Directory.CreateDirectory(folder);
    string[] existing = Existing(folder, name);
    if (existing.Length > 0 && !replace && !(upgradeBelow > 0 && WidthOf(existing[0]) < upgradeBelow))
    {
        kept++;
        return;
    }
    foreach (string old in existing)
        File.Delete(old);

    // The part of the picture used: all of it, or the largest centred box of the wanted shape
    float aspect = fit switch { Fit.Square => 1f, Fit.Wide => (float)width / height, _ => (float)source.Width / source.Height };
    int cw = Math.Min(source.Width, (int)Math.Round(source.Height * aspect)), ch = Math.Min(source.Height, (int)Math.Round(cw / aspect));
    SKRectI crop = new((source.Width - cw) / 2, (source.Height - ch) / 2, (source.Width + cw) / 2, (source.Height + ch) / 2);
    float scale = Math.Min(1f, Math.Min((float)width / crop.Width, (float)height / crop.Height));
    int w = Math.Max(1, (int)Math.Round(crop.Width * scale)), h = Math.Max(1, (int)Math.Round(crop.Height * scale));
    using var output = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
    using (var canvas = new SKCanvas(output))
    {
        canvas.Clear(SKColors.Transparent);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, new SKRect(crop.Left, crop.Top, crop.Right, crop.Bottom), new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
    }
    using SKData data = output.Encode(ext switch { ".png" => SKEncodedImageFormat.Png, ".webp" => SKEncodedImageFormat.Webp, _ => SKEncodedImageFormat.Jpeg }, ext == ".webp" ? 82 : 88);
    File.WriteAllBytes(Path.Combine(folder, name + ext), data.ToArray());
    written++;
}

// How Save shapes a picture
enum Fit { Within, Square, Wide }
