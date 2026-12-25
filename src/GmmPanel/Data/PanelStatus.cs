using System.Net.Http.Headers;
using System.Text.Json;

namespace GmmPanel.Data;

// Site settings → Status: how the panel itself is doing, for panel admins. Its version against the newest release on GitHub
// (asked at most every 6 hours, nothing about the panel is sent), whether it runs as it should behind the tunnel, whether
// its data folder is open to other users on the machine, a backup restore waiting for a restart (or how the last one went),
// data files that couldn't be read and were set aside, and how big the database is.
public sealed class PanelStatus
{
    private const string Releases = "https://api.github.com/repos/nickj609/GameModeManager-WebPanel/releases/latest";
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);

    private readonly HttpClient _http;
    private readonly PanelStore _store;
    private readonly IWebHostEnvironment _environment;
    private readonly Backup _backup;
    // Kept across instances: a typed HttpClient's service is made new for each page
    private static readonly object _gate = new();
    private static (string? Version, string? Url, DateTimeOffset At)? _latest;

    public PanelStatus(HttpClient http, PanelStore store, IWebHostEnvironment environment, Backup backup)
    {
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(8);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GmmPanel", Version));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _store = store;
        _environment = environment;
        _backup = backup;
    }

    // A restore waiting for a restart, and what this start did with one (null: none came)
    public bool RestorePending => _backup.Pending;
    public Backup.Outcome? LastRestore => Backup.LastRestore;

    // panel.json on disk can't be read, so the panel runs on the settings it had (null: all is well)
    public PanelStore.Problem? Settings => _store.FileProblem;

    // Data files that couldn't be read, so they weren't imported (JsonFile), with the name each was kept as. Listed until
    // the owner fixes or deletes them. Once history/ is imported only its set-aside files stay in it, and the folder goes
    // with the last of them
    public List<(string File, string Kept)> Unreadable()
    {
        string root = _store.DataDirectory, history = Path.Combine(root, "history");
        IEnumerable<string> folders = Directory.Exists(history)
            ? Directory.EnumerateDirectories(history, "*", SearchOption.AllDirectories).Prepend(history)
            : Array.Empty<string>();
        return JsonFile.Unreadable(root)
            .Concat(folders.SelectMany(folder =>
            {
                string at = Path.GetRelativePath(root, folder).Replace('\\', '/') + "/";
                return JsonFile.Unreadable(folder).Select(f => (at + f.File, at + f.Kept));
            }))
            .ToList();
    }

    // data/panel.db with its -wal (changes not yet written into it), in bytes; null before it's made
    public long? DatabaseBytes
    {
        get
        {
            var file = new FileInfo(Path.Combine(_store.DataDirectory, PanelDb.FileName));
            var wal = new FileInfo(file.FullName + "-wal");
            return file.Exists ? file.Length + (wal.Exists ? wal.Length : 0) : null;
        }
    }

    // As the release built it (-p:Version); a build from source says 0.1.0
    public static string Version { get; } = typeof(PanelStatus).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    public bool Development => _environment.IsDevelopment();

    // The newest release: its version and page, or null when GitHub couldn't be asked (the page says so)
    public async Task<(string? Version, string? Url)> LatestAsync()
    {
        lock (_gate)
            if (_latest is { } known && DateTimeOffset.UtcNow - known.At < Every)
                return (known.Version, known.Url);
        string? version = null, url = null;
        try
        {
            using JsonDocument release = JsonDocument.Parse(await _http.GetStringAsync(Releases));
            version = release.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v', 'V');
            url = release.RootElement.GetProperty("html_url").GetString();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Offline, rate-limited or changed: asked again next time
            return (null, null);
        }
        lock (_gate)
            _latest = (version, url, DateTimeOffset.UtcNow);
        return (version, url);
    }

    // Newer than this one, by numbers (1.10.0 > 1.9.0)
    public static bool IsNewer(string? latest) =>
        System.Version.TryParse(latest, out var theirs) && System.Version.TryParse(Version, out var ours) && theirs > ours;

    // Linux and macOS: whether anyone but the panel's own user may read the data folder (the guide says chmod 700). Null on Windows
    public bool? DataOpen()
    {
        if (OperatingSystem.IsWindows())
            return null;
        try
        {
            UnixFileMode mode = File.GetUnixFileMode(_store.DataDirectory);
            return (mode & (UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute)) != 0;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
