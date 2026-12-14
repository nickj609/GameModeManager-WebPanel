using System.Reflection;
using System.Text.Json;

namespace GmmPanel.Data;

// Which weapons and finishes have a 3D model, from LielXD's CS2-WeaponPaints-Website (MIT). The panel carries only this list
// (skins3d.json, made by tools/skins3d.py): the viewer's browser loads a model from GitHub when they open the 3D view, at one
// fixed commit, so what it loads can't change under us.
public static class Skins3d
{
    public const string Repository = "https://raw.githubusercontent.com/LielXD/CS2-WeaponPaints-Website/";

    // A finish's flags, read by skins3d.js: 1 = its textures are webp (else png), 2 = it has a metal map, 4 = made for the
    // weapon's old model
    public sealed record Model(string Name, IReadOnlyDictionary<string, int> Paints);

    private sealed record Entry(string Model, Dictionary<string, int> Paints);
    private sealed record Index(string Commit, Dictionary<string, Entry> Weapons);

    private static readonly Index Known = Load();

    public static string Source => $"{Repository}{Known.Commit}/src/";

    // By item definition, as everywhere on the Skins page; null when there's no model of it
    public static Model? For(int weapon) => Known.Weapons.TryGetValue(weapon.ToString(), out Entry? entry) ? new Model(entry.Model, entry.Paints) : null;

    private static Index Load()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("skins3d.json")!;
        return JsonSerializer.Deserialize<Index>(stream, JsonSerializerOptions.Web)!;
    }
}
