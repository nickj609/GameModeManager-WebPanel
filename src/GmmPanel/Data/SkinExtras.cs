using System.Text.Json;
using GmmPanel.Agents;

namespace GmmPanel.Data;

// A sticker or charm on a weapon, as GameModeManager sends it and loadouts keep it. Value is what's saved again: a sticker's
// id;x;y;wear;scale;rotation, a charm's id;x;y;z;seed. Both travel as JSON text, so two looks compare as text.
public sealed record SkinExtra(string Value, string Name, string Image)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // One a slot, null when it's empty
    public static List<SkinExtra?> Stickers(string? json) => Read<List<SkinExtra?>>(json)?.Select(Checked).ToList() ?? new();

    public static SkinExtra? Charm(string? json) => Checked(Read<SkinExtra>(json));

    // The stickers as one form field: a slot's value or nothing, with | between
    public static string Values(string? stickers) => string.Join('|', Stickers(stickers).Select(s => s?.Value ?? "")).TrimEnd('|');

    private static SkinExtra? Checked(SkinExtra? extra) =>
        extra is { Value.Length: > 0 and <= 100 } ? extra with { Name = extra.Name ?? "", Image = Skins.Picture(extra.Image) } : null;

    private static T? Read<T>(string? json) where T : class
    {
        if (string.IsNullOrEmpty(json))
            return null;
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }
}
