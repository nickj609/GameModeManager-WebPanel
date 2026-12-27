using System.Text.Json;
using System.Text.Json.Nodes;
using GmmPanel.Agents;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// What the panel takes from an agent: checked before anything uses it, so a message of the wrong shape closes that link
// (as invalid data) instead of throwing somewhere on a page
public class AgentHubTests
{
    // docs/samples/status.json, as FakeAgent sends it
    private static string Sample()
    {
        string folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "GmmPanel.slnx")))
            folder = Path.GetDirectoryName(folder) ?? throw new FileNotFoundException("GmmPanel.slnx");
        return File.ReadAllText(Path.Combine(folder, "docs", "samples", "status.json"));
    }

    [Fact]
    public void TheSampleStatusReadsStrictly()
    {
        StatusMessage status = Assert.IsType<StatusMessage>(AgentHub.Read(Sample(), out JsonElement raw));
        Assert.Equal(JsonValueKind.Object, raw.ValueKind);
        Assert.NotEmpty(status.Status.Modes);
        Assert.NotNull(status.Status.Data);
    }

    [Theory]
    [InlineData("""{"type":"hello","protocol":1,"server":"Production","gmmVersion":"2.3.0","cssVersion":"1.0.378"}""", typeof(HelloMessage))]
    [InlineData("""{"type":"event","name":"mode_changed","text":"Mode changed to Casual","at":"2026-12-24T12:00:00Z"}""", typeof(EventMessage))]
    [InlineData("""{"type":"chat","steamId":"76561198000000003","name":"Someone","team":"CT","text":"gg","teamOnly":false,"at":"2026-12-24T12:00:00Z"}""", typeof(ChatMessage))]
    [InlineData("""{"type":"result","id":"1","ok":true,"message":"Done.","followUp":null,"output":null,"data":null}""", typeof(ResultMessage))]
    [InlineData("""{"type":"result","id":"","ok":false,"message":"Refused."}""", typeof(ResultMessage))]
    public void ReadsEachKind(string text, Type kind) => Assert.IsType(kind, AgentHub.Read(text));

    // A newer agent's messages are ignored, not fatal
    [Theory]
    [InlineData("""{"type":"heartbeat"}""")]
    [InlineData("""{"type":"status2","status":null}""")]
    public void IgnoresUnknownKinds(string text) => Assert.Null(AgentHub.Read(text));

    [Theory]
    [InlineData("[]")]
    [InlineData("\"status\"")]
    [InlineData("""{"status":{}}""")]
    [InlineData("""{"type":5}""")]
    [InlineData("""{"type":null}""")]
    [InlineData("""{"type":"status"}""")]
    [InlineData("""{"type":"status","status":null}""")]
    [InlineData("""{"type":"status","status":[]}""")]
    [InlineData("""{"type":"status","status":{"modes":null}}""")]
    [InlineData("""{"type":"status","status":{"modes":[null]}}""")]
    [InlineData("""{"type":"status","status":{"server":{"hostname":null}}}""")]
    [InlineData("""{"type":"status","status":{"players":"many"}}""")]
    [InlineData("""{"type":"result","ok":true}""")]
    [InlineData("""{"type":"result","id":7,"ok":true}""")]
    [InlineData("""{"type":"result","id":"1","ok":"yes"}""")]
    [InlineData("""{"type":"result","id":"1","ok":true,"message":null}""")]
    [InlineData("""{"type":"result","id":"1","ok":true,"data":{"rows":[null]}}""")]
    [InlineData("""{"type":"event","name":null,"text":"x"}""")]
    [InlineData("""{"type":"chat","steamId":null}""")]
    [InlineData("""{"type":"hello","protocol":null}""")]
    [InlineData("not json")]
    public void RefusesTheWrongShape(string text)
    {
        Exception error = Assert.ThrowsAny<Exception>(() => AgentHub.Read(text));
        Assert.True(error is JsonException or InvalidDataException, error.GetType().Name);
    }

    // Each list in the sample, with a null in it, is refused
    [Fact]
    public void RefusesANullInAnyList()
    {
        JsonObject message = JsonNode.Parse(Sample())!.AsObject();
        JsonObject status = message["status"]!.AsObject();
        int lists = 0;
        foreach (var (name, value) in status.ToList())
            if (value is JsonArray)
            {
                JsonObject copy = JsonNode.Parse(message.ToJsonString())!.AsObject();
                copy["status"]![name]!.AsArray().Add(null);
                Assert.Throws<InvalidDataException>(() => AgentHub.Read(copy.ToJsonString()));
                lists++;
            }
        Assert.True(lists >= 5);
    }

    // The protocol a hello may speak, and what the welcome says back
    [Fact]
    public void SpeaksARangeOfProtocols()
    {
        Assert.True(AgentProtocol.MinVersion <= AgentProtocol.Version);
        Assert.True(AgentProtocol.MinVersion >= 1);
        Assert.Equal(AgentProtocol.MinVersion == AgentProtocol.Version ? "1" : $"{AgentProtocol.MinVersion} to {AgentProtocol.Version}", AgentProtocol.Spoken);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // A wrong token from one address: in the audit log once every 10 minutes, however often it knocks
    [Fact]
    public void RefusedConnectsAuditedOncePerAddress()
    {
        var clock = new Clock();
        var refused = new AgentHub.Refusals(clock);
        Assert.True(refused.First("203.0.113.9"));
        Assert.False(refused.First("203.0.113.9"));
        Assert.True(refused.First("203.0.113.10"));
        clock.Now += TimeSpan.FromMinutes(9);
        Assert.False(refused.First("203.0.113.9"));
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.True(refused.First("203.0.113.9"));
    }

    // A flood from many addresses can't grow the list without end
    [Fact]
    public void RefusedConnectsKeepABoundedList()
    {
        var clock = new Clock();
        var refused = new AgentHub.Refusals(clock);
        for (int n = 0; n < AgentHub.Refusals.MaxAddresses; n++)
            Assert.True(refused.First("10.0." + n));
        Assert.False(refused.First("198.51.100.1"));
        clock.Now += AgentHub.Refusals.Window + TimeSpan.FromMinutes(1);
        Assert.True(refused.First("198.51.100.1"));
    }
}
