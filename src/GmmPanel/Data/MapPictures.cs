using System.Collections.Concurrent;
using SkiaSharp;

namespace GmmPanel.Data;

// Map pictures for the dashboard cards and server pages: data/maps/<map>.png (or .jpg, .webp), <map>.wide.jpg for banners
// and <map>.thumb.webp for list rows, shown to everyone. tools/GameArt fills it with CS2's own map screenshots from the
// owner's installed game, and with --workshop each Workshop map's Steam preview (its big Workshop screenshot for the banner,
// with a Steam Web API key). A picture without a small copy (an upload, one copied in) gets it here the first time a list
// shows it. Nothing here is in git or a release.
public sealed class MapPictures
{
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".webp"] = "image/webp"
    };

    // The small copies are WebP; a JPEG one works too
    private static readonly string[] ThumbTypes = { ".webp", ".jpg" };

    private readonly ILogger<MapPictures>? _logger;
    private readonly HashSet<string> _asked = new();   // Under its own lock: the pictures (file and version) whose small copy was asked for, once each
    private Task _making = Task.CompletedTask;          // Under the same lock: one at a time, so a page of new maps isn't a burst of work
    private readonly TimeProvider _time;

    public MapPictures(PanelStore store, ILogger<MapPictures>? logger = null, TimeProvider? time = null)
    {
        _logger = logger;
        _time = time ?? TimeProvider.System;
        Folder = Path.Combine(store.DataDirectory, "maps");
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }

    // The picture's address for a map name, or null. It carries the file's version (its time), so browsers keep it for good
    // (Program.cs /maps): a new picture under the same name has a new address
    public string? UrlFor(string? map) => FileFor(map, Types.Keys) is { } file ? Address(file) : null;

    // A list row's picture (44x30 on the page, site.css .map-log-pic): the small copy (MapThumb) for most screens with the full
    // one for the sharpest, else the full one alone while its small copy is made. The small copy counts only while it's as new
    // as its picture, so a row never shows an older picture than the card
    public sealed record Picture(string Src, string? SrcSet);

    public Picture? RowPicture(string? map)
    {
        if (FileFor(map, Types.Keys) is not { } full)
            return null;
        string fullUrl = Address(full);
        if (FileFor(map + ".thumb", ThumbTypes) is { } thumb && thumb.LastWriteTimeUtc >= full.LastWriteTimeUtc.AddSeconds(-2))
        {
            string thumbUrl = Address(thumb);
            return new Picture(thumbUrl, $"{thumbUrl} {MapThumb.Width}w, {fullUrl} 512w");
        }
        MakeThumb(full, Path.Combine(Folder, map + ".thumb.webp"));
        return new Picture(fullUrl, null);
    }

    // In the background, so no page waits; a picture that can't be read (or a folder that can't be written to) is tried once
    private void MakeThumb(FileInfo full, string target)
    {
        lock (_asked)
        {
            if (!_asked.Add(full.Name + Version(full)))
                return;
            _making = _making.ContinueWith(_ =>
            {
                try
                {
                    if (!MapThumb.Write(full.FullName, target))
                        _logger?.LogWarning("Map picture {File} can't be read, so lists load it whole", full.Name);
                }
                catch (Exception ex)   // The disk, or no SkiaSharp for this system
                {
                    _logger?.LogWarning("No small copy of map picture {File}: {Reason}", full.Name, ex.GetBaseException().Message);
                }
            }, TaskScheduler.Default);
        }
    }

    // For tests: done with the copies asked for so far
    internal Task Making { get { lock (_asked) { return _making; } } }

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

    // The same, when it's large enough for a banner as wide as the page. A Workshop map without a big screenshot has only its
    // Steam preview there, about 640 wide, which would blur
    public string? BannerFor(string? map)
    {
        if (string.IsNullOrEmpty(map) || FileFor(map + ".wide", Types.Keys) is not { } file)
            return null;
        return FillsBanner(file.Name, Version(file)) ? Address(file) : null;
    }

    private bool FillsBanner(string file, string version) => _widths.GetOrAdd(file + version, _ => WidthOf(Path.Combine(Folder, file))) >= BannerWidth;

    private const int BannerWidth = 1200;
    private readonly ConcurrentDictionary<string, int> _widths = new();   // By file and version

    // From the file's first bytes; 0 for one that can't be read
    private static int WidthOf(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var codec = SKCodec.Create(stream);
            return codec?.Info.Width ?? 0;
        }
        catch (Exception)   // The disk, or no SkiaSharp for this system
        {
            return 0;
        }
    }

    // The folder as it was when it was last read, for a page that needs the picture of every map there is (GameModes): asking the
    // disk for each takes up to four tries for every map without one. Read once a minute, whoever asks, so a picture copied in
    // shows by then. One the panel saves or deletes itself shows at once (Changed)
    public Listing Listed()
    {
        if (_listed is { } kept && !Old(kept))
            return kept;
        lock (_listing)   // One visit reads it, and those that come meanwhile wait for that
            return _listed is { } read && !Old(read) ? read : _listed = new Listing(this);
        bool Old(Listing listing) => _time.GetElapsedTime(listing.At) >= TimeSpan.FromMinutes(1);
    }

    // Under the lock, so a reading that began before the change doesn't come after it
    public void Changed()
    {
        lock (_listing)
            _listed = null;
    }

    private readonly object _listing = new();
    private volatile Listing? _listed;

    // Never changed once it's made, so any number of visits read it at once
    public sealed class Listing
    {
        private readonly MapPictures _pictures;
        private readonly Dictionary<string, (string Name, string Version)> _files = new(StringComparer.OrdinalIgnoreCase);
        internal long At { get; }

        internal Listing(MapPictures pictures)
        {
            _pictures = pictures;
            At = pictures._time.GetTimestamp();
            try
            {
                foreach (FileInfo file in new DirectoryInfo(pictures.Folder).EnumerateFiles())
                    if (Types.ContainsKey(file.Extension) && IsName(Path.GetFileNameWithoutExtension(file.Name)))
                        _files[file.Name] = (file.Name, Version(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)   // No folder: no pictures, as when each is asked for
            {
                pictures._logger?.LogWarning("The map pictures can't be listed: {Reason}", ex.Message);
            }
        }

        // As the panel's own UrlFor, WideFor and BannerFor
        public string? UrlFor(string? map) => FileFor(map) is { } file ? Address(file.Name, file.Version) : null;
        public string? WideFor(string? map) => string.IsNullOrEmpty(map) ? null : UrlFor(map + ".wide");
        public string? BannerFor(string? map) => !string.IsNullOrEmpty(map) && FileFor(map + ".wide") is { } file && _pictures.FillsBanner(file.Name, file.Version) ? Address(file.Name, file.Version) : null;

        private (string Name, string Version)? FileFor(string? map)
        {
            foreach (string ext in Types.Keys)
                if (_files.TryGetValue(map + ext, out var file))
                    return file;
            return null;
        }
    }

    public (string Path, string Type)? Find(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file);
        if (!IsName(name) || !Types.TryGetValue(ext, out string? type))
            return null;
        string path = Path.Combine(Folder, name + ext);
        return File.Exists(path) ? (path, type) : null;
    }

    // An address's version (?v=), from the file's time: what UrlFor gives for the file as it is now
    public static string Version(string path) => Version(new FileInfo(path));

    private static string Version(FileInfo file) => (file.LastWriteTimeUtc.Ticks / TimeSpan.TicksPerMillisecond).ToString("x");

    private static string Address(FileInfo file) => Address(file.Name, Version(file));
    private static string Address(string file, string version) => $"/maps/{Uri.EscapeDataString(file)}?v={version}";

    // The map's file with the first of these types there, or null
    private FileInfo? FileFor(string? map, IEnumerable<string> types)
    {
        if (string.IsNullOrEmpty(map) || !IsName(map))
            return null;
        foreach (string ext in types)
        {
            var file = new FileInfo(Path.Combine(Folder, map + ext));
            if (file.Exists)
                return file;
        }
        return null;
    }

    // Map names only: letters, digits, _ - and dots inside
    private static bool IsName(string name) => name.Length is > 0 and <= 80 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') && !name.Contains("..");
}
