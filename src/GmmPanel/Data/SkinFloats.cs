using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace GmmPanel.Data;

// The wear each finish can have in the game (its min and max float), from ByMykel's CSGO-API (MIT): skinfloats.json, made by
// tools/skinfloats.ps1, lists only those that can't span 0 to 1. The Skins page keeps the wear slider inside it, and a save
// outside it is brought in
public static class SkinFloats
{
    private static readonly Dictionary<string, double[]> Known = Load();

    public static (double Min, double Max) For(int weapon, int paint) =>
        Known.TryGetValue($"{weapon}:{paint}", out double[]? range) ? (range[0], range[1]) : (0, 1);

    // A wear typed as text, kept in its finish's range; anything that isn't a number is left for WeaponPaints to refuse
    public static string Clamp(int weapon, int paint, string wear)
    {
        if (!double.TryParse(wear, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            return wear;
        var (min, max) = For(weapon, paint);
        return value < min || value > max ? Math.Clamp(value, min, max).ToString(CultureInfo.InvariantCulture) : wear;
    }

    private static Dictionary<string, double[]> Load()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("skinfloats.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, double[]>>(stream)!;
    }
}
