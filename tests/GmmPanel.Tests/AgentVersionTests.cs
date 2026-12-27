using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GmmPanel.Agents;
using GmmPanel.Data;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// Which GameModeManager the panel needs (Agents/AgentVersion.cs): one table for the Servers banner, the Features list's
// lines and the release notes, kept in step with the sample status FakeAgent sends and with the wiki
public class AgentVersionTests
{
    private static readonly string Root = FindRoot();

    [Fact]
    public void ExpectedIsTheNewestRow()
    {
        Assert.Equal(AgentVersion.Table.Max(row => row.Needs), AgentVersion.Expected);
        Assert.Equal(new Version(2, 4, 0), AgentVersion.Oldest);
    }

    // Oldest first, three parts each, and only features the panel has
    [Fact]
    public void RowsAreInOrderAndNameRealFeatures()
    {
        var versions = AgentVersion.Table.Select(row => row.Needs).ToList();
        Assert.Equal(versions.Order(), versions);
        Assert.All(versions, v => Assert.True(v.Build >= 0 && v.Revision == -1, v.ToString()));
        var ids = Features.All.Select(f => f.Id).ToHashSet();
        Assert.All(AgentVersion.Table.Where(row => row.Feature != null), row => Assert.Contains(row.Feature!, ids));
        Assert.All(AgentVersion.Table, row => Assert.False(string.IsNullOrWhiteSpace(row.What)));
    }

    [Theory]
    [InlineData("ranks", "2.7.0")]
    [InlineData("store", "2.7.0")]
    [InlineData("skins", "2.5.0")]
    [InlineData("alts", "2.6.0")]
    [InlineData("appeals", "2.7.0")]
    public void AFeatureNeedsItsNewestRow(string feature, string version) => Assert.Equal(Version.Parse(version), AgentVersion.For(feature));

    // Nothing newer than the first agent: no line under it
    [Fact]
    public void AFeatureWithNoRowNeedsNothingNewer() => Assert.Null(AgentVersion.For("rules"));

    [Fact]
    public void ServersTooOldForAFeatureAreNamed()
    {
        var views = new[] { Server("New", AgentVersion.Expected.ToString()), Server("Old", "2.5.0"), Server("Test build", "2.6.0-test.7b7a6a3"), Server("Unreadable", "dev"), null };

        Assert.Equal(new[] { "Old", "Test build" }, AgentVersion.TooOld(views, "ranks"));
        Assert.Equal(new[] { "Old" }, AgentVersion.TooOld(views, "alts"));
        Assert.Equal(new[] { "Old", "Test build" }, AgentVersion.TooOld(views, "store"));
        Assert.Empty(AgentVersion.TooOld(views, "skins"));
        Assert.Empty(AgentVersion.TooOld(views, "rules"));
    }

    // A server older than what the panel uses gets the Servers banner; the newest gets none
    [Fact]
    public void AnOlderServerIsFlagged()
    {
        Assert.Null(AgentVersion.Problem(Server("New", AgentVersion.Expected.ToString(), status: true)));
        string? problem = AgentVersion.Problem(Server("Old", "2.6.0", status: true));
        Assert.NotNull(problem);
        Assert.Contains("2.6.0", problem);
        Assert.Contains(AgentVersion.Expected.ToString(), problem);
        Assert.NotNull(AgentVersion.Problem(Server("Unreadable", "dev")));
        Assert.Null(AgentVersion.Problem(null));
    }

    [Theory]
    [InlineData("2.7.0", "2.7.0")]
    [InlineData("2.6.0-test.7b7a6a3", "2.6.0")]
    [InlineData("2.5.1+abc", "2.5.1")]
    [InlineData("", null)]
    [InlineData("dev", null)]
    public void ReadsTheVersion(string text, string? expected) => Assert.Equal(expected == null ? null : Version.Parse(expected), AgentVersion.Parse(text));

    // FakeAgent claims the sample's version and sends its shape: it's the newest the panel uses, so a change the panel
    // starts using shows there too
    [Fact]
    public void TheSampleIsTheNewestAgent()
    {
        JsonNode sample = Sample();
        Assert.Equal(AgentVersion.Expected.ToString(), (string?)sample["status"]!["gmmVersion"]);
        JsonNode self = sample["status"]!["plugins"]!.AsArray().First(p => (string?)p!["name"] == "GameModeManager")!;
        Assert.Equal(AgentVersion.Expected.ToString(), (string?)self["version"]);
    }

    // FakeAgent --gmm: an older agent sends only what its version has, and says it's that version
    [Fact]
    public void FakeAgentsOlderAgentsLeaveOutWhatCameLater()
    {
        JsonObject newest = Shaped(AgentVersion.Expected.ToString());
        Assert.True(JsonNode.DeepEquals(Sample()["status"], newest), "the newest agent is the sample as it is");

        JsonObject before27 = Shaped("2.6.0");
        Assert.Null(Source(before27, "simpleadmin")!["serverKey"]);
        Assert.Contains("statboard", Lists(before27, "k4system"));
        Assert.DoesNotContain("kdboard", Lists(before27, "k4system"));
        Assert.DoesNotContain("hsboard", Lists(before27, "k4system"));
        Assert.Contains(newest["modes"]!.AsArray(), mode => mode!["rules"] != null);
        Assert.All(before27["modes"]!.AsArray(), mode => Assert.Null(mode!["rules"]));
        Assert.NotNull(newest["votes"]!["canStartRandom"]);
        Assert.Null(before27["votes"]!["canStartRandom"]);
        Assert.Equal("2.6.0", (string?)before27["gmmVersion"]);

        JsonObject before26 = Shaped("2.5.0");
        Assert.DoesNotContain("statboard", Lists(before26, "k4system"));
        Assert.DoesNotContain("allachievements", Lists(before26, "k4system"));
        Assert.Contains("ranks", Lists(before26, "k4system"));
        Assert.DoesNotContain("linked", Lists(before26, "simpleadmin"));
        Assert.Contains("bans", Lists(before26, "simpleadmin"));

        JsonObject first = Shaped(AgentVersion.Oldest.ToString());
        Assert.Null(Source(first, "k4system"));
        Assert.Null(Source(first, "store"));
        Assert.NotNull(Source(first, "simpleadmin"));
        Assert.All(first["modes"]!.AsArray(), mode => Assert.Null(mode!["defaultMap"]));
        Assert.All(first["roster"]!.AsArray(), player => Assert.Null(player!["assists"]));
        JsonNode self = first["plugins"]!.AsArray().First(p => (string?)p!["name"] == "GameModeManager")!;
        Assert.Equal(AgentVersion.Oldest.ToString(), (string?)self["version"]);
    }

    // The release notes' "Works with" reads the list's rows from the source, one a line (.github/scripts/release-notes.ps1):
    // each row has to stay in that shape
    [Fact]
    public void TheReleaseNotesCanReadEveryRow()
    {
        string source = File.ReadAllText(Path.Combine(Root, "src", "GmmPanel", "Agents", "AgentVersion.cs"));
        var rows = Regex.Matches(source, @"(?m)^\s*\((?:null|""[a-z]+""), new\((\d+), (\d+), (\d+)\), ""([^""]+)""\)")
            .Select(m => (new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)), m.Groups[4].Value))
            .ToList();
        Assert.Equal(AgentVersion.Table.Select(row => (row.Needs, row.What)), rows);
    }

    // The wiki says the same: Installation's requirement and each feature's "Needs GameModeManager" in Configuration
    [Fact]
    public void TheWikiSaysTheSameVersions()
    {
        string install = File.ReadAllText(Path.Combine(Root, "docs", "wiki", "Installation.md"));
        Assert.Contains($"**{AgentVersion.Oldest} or newer**", install);
        Assert.Contains($"{AgentVersion.Expected} for everything", install);

        string configuration = File.ReadAllText(Path.Combine(Root, "docs", "wiki", "Configuration.md"));
        foreach (var (id, label, _) in Features.All)
        {
            Match row = Regex.Match(configuration, $@"^\| {Regex.Escape(label)} \|.*$", RegexOptions.Multiline);
            Match needs = Regex.Match(row.Value, @"Needs GameModeManager (\d+\.\d+\.\d+)");
            if (!needs.Success)
                continue;
            Version first = AgentVersion.Table.Where(r => r.Feature == id).Select(r => r.Needs).Min()!;
            Assert.True(first == Version.Parse(needs.Groups[1].Value), $"Configuration.md: {label} says {needs.Groups[1].Value}, the table {first}");
        }
    }

    // A server connected with that version, and with a status when asked (Problem reads what it sends)
    private static ServerView? Server(string name, string version, bool status = false)
    {
        var registry = new AgentRegistry();
        registry.Claim(name, new AgentConnection(name, new ClientWebSocket(), new HelloMessage { Protocol = 1, Server = name, GmmVersion = version }, "hash"));
        ServerView view = registry.Get(name);
        if (status)
        {
            using JsonDocument document = JsonDocument.Parse("""{"players":0,"maxPlayers":10,"roster":[],"data":[],"server":{"hostname":"x"}}""");
            view.SetStatus(document.Deserialize<StatusSnapshot>(AgentProtocol.Json)!, document.RootElement);
        }
        return view;
    }

    private static JsonNode Sample() => JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "docs", "samples", "status.json")))!;

    private static JsonObject Shaped(string version)
    {
        JsonObject status = Sample()["status"]!.AsObject();
        OlderAgent.Shape(status, version);
        return status;
    }

    private static JsonObject? Source(JsonObject status, string id) =>
        status["data"]!.AsArray().FirstOrDefault(d => (string?)d!["id"] == id)?.AsObject();

    private static List<string?> Lists(JsonObject status, string id) =>
        Source(status, id)?["lists"]?.AsArray().Select(l => (string?)l!["id"]).ToList() ?? new();

    private static string FindRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "GmmPanel.slnx")))
            folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException("GmmPanel.slnx isn't above " + AppContext.BaseDirectory);
    }
}
