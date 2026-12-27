using System.Text.Json.Nodes;

// An older GameModeManager's status (FakeAgent --gmm): the sample without what came after that version, as the panel's
// Agents/AgentVersion.cs lists it. The panel's tests build this file too (AgentVersionTests), and check it against that list.
public static class OlderAgent
{
    // Whether that GameModeManager has what came in this version
    public static bool Has(Version gmm, int major, int minor, int build) => gmm >= new Version(major, minor, build);

    // The hello that version sends. Its Panel.Allow (2.7.0+): "all", or the groups given (--allow maps,settings; "" for read
    // only), as GameModeManager's PanelHello sends them
    public static JsonObject Hello(string server, string version, string? allow)
    {
        var hello = new JsonObject { ["type"] = "hello", ["protocol"] = 1, ["server"] = server, ["gmmVersion"] = version, ["cssVersion"] = "1.0.379" };
        if (Has(Version.Parse(version), 2, 7, 0))
            hello["allow"] = new JsonArray((allow ?? "all").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(group => (JsonNode?)JsonValue.Create(group.ToLowerInvariant())).ToArray());
        return hello;
    }

    // The status as that version sends it, claiming it
    public static void Shape(JsonObject status, string version)
    {
        Version gmm = Version.Parse(version);
        JsonArray sources = status["data"]!.AsArray();
        JsonObject? Source(string id) => sources.FirstOrDefault(d => (string?)d!["id"] == id)?.AsObject();
        void Drop(string source, params string[] lists)
        {
            if (Source(source)?["lists"] is JsonArray all)
                foreach (JsonNode? list in all.Where(l => lists.Contains((string?)l!["id"])).ToList())
                    all.Remove(list);
        }

        if (!Has(gmm, 2, 7, 0))
        {
            Source("simpleadmin")?.Remove("serverKey");   // Appeals then go to all staff
            Drop("k4system", "kdboard", "hsboard");        // The Kills board shows both rates then
            foreach (JsonNode? mode in status["modes"]!.AsArray())
                mode!.AsObject().Remove("rules");          // Game modes then shows no settings but the owner's
            foreach (string random in new[] { "canStartRandom", "randomUnavailable" })
                status["votes"]?.AsObject().Remove(random);   // Random vote then follows the player votes' rules
        }
        if (!Has(gmm, 2, 6, 0))
        {
            Drop("k4system", "stats", "statboard", "achievements", "allachievements");
            Drop("simpleadmin", "linked", "evaders");
        }
        if (!Has(gmm, 2, 5, 0))
            foreach (string id in new[] { "weaponpaints", "store", "k4system", "vipcore" })
                if (Source(id) is { } plugin)
                    sources.Remove(plugin);
        if (!Has(gmm, 2, 4, 1))
        {
            foreach (JsonNode? mode in status["modes"]!.AsArray())
                mode!.AsObject().Remove("defaultMap");
            foreach (JsonNode? player in status["roster"]?.AsArray() ?? new JsonArray())
                player!.AsObject().Remove("assists");
        }

        status["gmmVersion"] = version;
        if (status["plugins"]!.AsArray().FirstOrDefault(p => (string?)p!["name"] == "GameModeManager") is { } self)
            self["version"] = version;
    }
}
