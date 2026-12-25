// GameModeManager's events as its agent sends them (its Panel/PanelAgent.cs): these names and these texts, in English. The
// panel reads the names ("map" keeps a map change from showing twice), so nothing else may be sent as one. What isn't here
// (a kick, a pause, a plugin) sends no event. The panel's tests build this file too, and check it against the protocol page
public sealed record AgentEvent(string Name, string Text)
{
    public static AgentEvent Mode(string mode) => new("mode", $"Mode changed to {mode}");
    public static AgentEvent Map(string map) => new("map", $"Map changing to {map}");
    public static AgentEvent Next(string next) => new("next", $"Next: {next}");
    public static AgentEvent Setting(string setting, bool on) => new("setting", $"{setting} turned {(on ? "on" : "off")}");
    public static AgentEvent Value(string setting, string value) => new("setting", $"{setting} set to {value}");
    public static AgentEvent Action(string action) => new("action", $"Action {action} run");
    public static AgentEvent Vote(string title, bool passed, int yes, int no) => new("vote", $"Vote {(passed ? "passed" : "failed")} ({yes} yes, {no} no): {title}");
    public static AgentEvent Round(string round) => new("round", $"Back to the start of round {round}");
    public static AgentEvent WarmupStarted(string mode) => new("warmup", $"Warmup started: {mode}");
    public static AgentEvent WarmupEnded() => new("warmup", "Warmup ended");
}
