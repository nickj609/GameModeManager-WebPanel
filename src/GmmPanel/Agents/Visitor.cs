namespace GmmPanel.Agents;

// Whose request is asking a game server something: the address it came from (Auth/LimitKey.cs), known for as long as the
// request is handled (Program.cs), as its language is. None when the panel asks by itself (the bell, the season's places):
// that's no visitor's doing, so their limits don't count it (AgentRegistry.TakeShare)
public static class Visitor
{
    private static readonly AsyncLocal<string?> Current = new();

    public static string? Address
    {
        get => Current.Value;
        set => Current.Value = value;
    }
}
