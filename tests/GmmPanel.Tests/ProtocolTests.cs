using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using GmmPanel.Protocol;

namespace GmmPanel.Tests;

// The protocol page (docs/wiki/Agent-Protocol.md), its sample status and FakeAgent say what Protocol/Messages.cs reads.
// GameModeManager's own tests check a copy of the sample against what it sends, so a field renamed on one side fails there
// or here instead of showing nothing on a page
public class ProtocolTests
{
    private static readonly string Root = FindRoot();
    private static readonly string Page = File.ReadAllText(Path.Combine(Root, "docs", "wiki", "Agent-Protocol.md"));

    [Fact]
    public void EveryNameInTheSampleIsRead()
    {
        var strict = new JsonSerializerOptions(AgentProtocol.Read) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
        Assert.NotNull(Sample().Deserialize<StatusSnapshot>(strict));
    }

    [Fact]
    public void EverythingReadIsInTheSample()
    {
        var missing = new List<string>();
        Compare(typeof(StatusSnapshot), new[] { Sample() }, "status", missing);
        Assert.True(missing.Count == 0, "Not in the sample: " + string.Join(", ", missing));
    }

    // Each part of the status has its row on the page, with every name in it
    [Fact]
    public void ThePageNamesEverythingInTheStatus()
    {
        var missing = new List<string>();
        string[] rows = Page[Page.IndexOf("## Status", StringComparison.Ordinal)..].Split('\n');
        foreach (PropertyInfo part in Read(typeof(StatusSnapshot)))
        {
            string name = Camel(part), row = rows.FirstOrDefault(line => line.StartsWith("| `", StringComparison.Ordinal) && line.Split('|')[1].Contains($"`{name}`")) ?? "";
            if (row.Length == 0)
                missing.Add(name);
            else
                missing.AddRange(Names(Inner(part.PropertyType)).Where(inner => !row.Contains(inner)).Select(inner => $"{name}.{inner}"));
        }
        Assert.True(missing.Count == 0, "Not on the page: " + string.Join(", ", missing));
    }

    // FakeAgent sends the events GameModeManager does, by the names and texts on the page
    [Fact]
    public void FakeAgentsEventsAreThePages()
    {
        foreach (AgentEvent sent in new[]
        {
            AgentEvent.Mode("<mode>"), AgentEvent.Map("<map>"), AgentEvent.Next("<map or mode>"), AgentEvent.Setting("<setting>", true), AgentEvent.Setting("<setting>", false),
            AgentEvent.Value("<setting>", "<value>"), AgentEvent.Action("<action>"), AgentEvent.Vote("<title>", true, 5, 2), AgentEvent.Vote("<title>", false, 2, 5),
            AgentEvent.Round("<round>"), AgentEvent.WarmupStarted("<mode>"), AgentEvent.WarmupEnded()
        })
            Assert.Contains(Page.Split('\n'), line => line.StartsWith($"| `{sent.Name}` |", StringComparison.Ordinal) && line.Contains($"`{sent.Text}`"));
    }

    private static JsonElement Sample() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "docs", "samples", "status.json"))).RootElement.GetProperty("status");

    // What's read from the agent: not the panel's own additions
    private static IEnumerable<PropertyInfo> Read(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetCustomAttribute<JsonIgnoreAttribute>() == null);

    private static string Camel(PropertyInfo property) => JsonNamingPolicy.CamelCase.ConvertName(property.Name);

    private static Type Inner(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : type;

    private static bool Ours(Type type) => type.Namespace == typeof(StatusSnapshot).Namespace && !typeof(IDictionary).IsAssignableFrom(type);

    private static IEnumerable<string> Names(Type type) =>
        !Ours(type) ? Array.Empty<string>() : Read(type).SelectMany(p => Names(Inner(p.PropertyType)).Prepend(Camel(p)));

    // Each property of the type is in one of the sample's objects of that kind, all the way down
    private static void Compare(Type type, IReadOnlyCollection<JsonElement> samples, string path, List<string> missing)
    {
        foreach (PropertyInfo property in Read(type))
        {
            string name = Camel(property);
            List<JsonElement> values = samples.Where(sample => sample.TryGetProperty(name, out _)).Select(sample => sample.GetProperty(name)).ToList();
            if (values.Count == 0)
            {
                missing.Add($"{path}.{name}");
                continue;
            }
            Type inner = Inner(property.PropertyType);
            if (inner != property.PropertyType)
                values = values.Where(value => value.ValueKind == JsonValueKind.Array).SelectMany(value => value.EnumerateArray()).ToList();
            if (Ours(inner))
                Compare(inner, values.Where(value => value.ValueKind == JsonValueKind.Object).ToList(), $"{path}.{name}", missing);
        }
    }

    private static string FindRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "GmmPanel.slnx")))
            folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException("GmmPanel.slnx isn't above " + AppContext.BaseDirectory);
    }
}
