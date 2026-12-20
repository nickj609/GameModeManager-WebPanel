using System.Text;
using System.Text.Json;
using GmmPanel.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace GmmPanel.Tests;

// The stores' JSON files (JsonFile): saved whole, and one that can't be read set aside, never saved over
public sealed class StorageTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gmmpanel-tests", Guid.NewGuid().ToString("N"));

    public StorageTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void MissingFileStartsEmpty()
    {
        Assert.Empty(JsonFile.Load<List<string>>(Path.Combine(_dir, "notes.json"), Json, NullLogger.Instance));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void SaveWritesWhatItUsedToAndNoTemp()
    {
        string path = Path.Combine(_dir, "jobs.json");
        var value = new List<string> { "a", "ü" };
        JsonFile.Save(path, value, Json);
        // UTF-8 without a BOM, as File.WriteAllText wrote it before
        Assert.Equal(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Json)), File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Equal(value, JsonFile.Load<List<string>>(path, Json, NullLogger.Instance));
    }

    [Fact]
    public void UnreadableFileIsSetAside()
    {
        string path = Path.Combine(_dir, "tickets.json");
        File.WriteAllText(path, "[{\"id\": 1,");
        Assert.Empty(JsonFile.Load<List<JsonElement>>(path, Json, NullLogger.Instance));
        Assert.False(File.Exists(path));
        var (file, kept) = Assert.Single(JsonFile.Unreadable(_dir));
        Assert.Equal("tickets.json", file);
        Assert.Matches(@"^tickets\.corrupt-\d{8}-\d{6}\.json$", kept);
        Assert.Equal("[{\"id\": 1,", File.ReadAllText(Path.Combine(_dir, kept)));
    }

    [Fact]
    public void EachUnreadableFileKeepsItsOwnCopy()
    {
        string path = Path.Combine(_dir, "notes.json");
        File.WriteAllText(path, "{");
        JsonFile.Load<Dictionary<string, string>>(path, Json, NullLogger.Instance);
        File.WriteAllText(path, "{{");
        JsonFile.Load<Dictionary<string, string>>(path, Json, NullLogger.Instance);
        var kept = JsonFile.Unreadable(_dir);
        Assert.Equal(2, kept.Count);
        Assert.All(kept, k => Assert.Equal("notes.json", k.File));
        Assert.Equal("{{", File.ReadAllText(Path.Combine(_dir, kept[0].Kept)));   // Newest first, in the same second too
    }

    // Every store that reads a file of its own when it starts
    [Theory]
    [InlineData("tickets.json")]
    [InlineData("notes.json")]
    [InlineData("users.json")]
    [InlineData("loadouts.json")]
    [InlineData("sessions.json")]
    [InlineData("jobs.json")]
    public void StoreStartsEmptyBesideAnUnreadableFile(string name)
    {
        File.WriteAllText(Path.Combine(_dir, name), "{ not json");
        var store = new PanelStore(_dir);
        object started = name switch
        {
            "tickets.json" => new Tickets(store, NullLogger<Tickets>.Instance),
            "notes.json" => new PlayerNotes(store, NullLogger<PlayerNotes>.Instance),
            "users.json" => new UserPrefs(store, NullLogger<UserPrefs>.Instance),
            "loadouts.json" => new Loadouts(store, NullLogger<Loadouts>.Instance),
            "sessions.json" => new Sessions(store, NullLogger<Sessions>.Instance),
            _ => new Jobs(store, NullLogger<Jobs>.Instance)
        };
        Assert.NotNull(started);
        Assert.Equal(name, Assert.Single(JsonFile.Unreadable(_dir)).File);
    }

    [Fact]
    public void StoreSavesWithoutTouchingTheCopySetAside()
    {
        const string Id = "76561197960265728", Broken = "{\"76561197960265728\": {";
        File.WriteAllText(Path.Combine(_dir, "users.json"), Broken);
        new UserPrefs(new PanelStore(_dir), NullLogger<UserPrefs>.Instance).SetDiscord(Id, "someone");
        Assert.Equal(Broken, File.ReadAllText(Path.Combine(_dir, Assert.Single(JsonFile.Unreadable(_dir)).Kept)));
        Assert.Equal("someone", new UserPrefs(new PanelStore(_dir), NullLogger<UserPrefs>.Instance).Discord(Id));
    }

    // panel.json holds the admins and server tokens: the panel stops and says what to do, and the file stays as it is
    [Fact]
    public void UnreadablePanelJsonStopsThePanel()
    {
        string path = Path.Combine(_dir, "panel.json");
        File.WriteAllText(path, "{\"admins\": [");
        var error = Assert.Throws<InvalidDataException>(() => new PanelStore(_dir).Current);
        Assert.Contains("panel.json", error.Message);
        Assert.Contains("before-restore", error.Message);
        Assert.Equal("{\"admins\": [", File.ReadAllText(path));
        Assert.Empty(JsonFile.Unreadable(_dir));
    }
}
