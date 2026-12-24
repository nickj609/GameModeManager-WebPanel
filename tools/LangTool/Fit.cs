using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// Labels in a box of fixed width, as GameModeManager's menus have 24 characters: each language's translation is measured
// in the panel's font (Barlow, its advance widths below, from wwwroot/fonts) and must fit, or the sidebar cuts it with
// "..." and a section rail wraps it. Letters Barlow lacks (Cyrillic, and Polish, Latvian, Hungarian and Turkish ones with
// marks beyond Latin-1) come from the system's font: those are estimated from Segoe UI, CJK as 1 em.
internal static class Fit
{
    // Where: the box's width for the text (measured in the dev panel), Barlow's size and weight there, and where its labels
    // come from: a file under src/GmmPanel and a pattern whose first group is a label
    public sealed record Place(string Where, double Px, double Size, bool Bold, string File, string Pattern);

    public static readonly Place[] Places =
    {
        // The admin sidebar (_StaffSide): a 236 px column, the link's padding, its icon and gaps leave 164 px; a waiting count
        // (appeals, reports) takes 34 px more
        new("the admin sidebar", 164, 16, false, "Pages/StaffMenu.cs", @"\(\s*""[a-z]+"",\s*""([^""]+)"",\s*""[a-z-]+"""),
        new("the admin sidebar", 164, 16, false, "Pages/Moderate.cshtml.cs", @"new\((?:""[a-z]+""|[\w.]+),\s*""([^""]+)"",\s*""[a-z-]+"""),
        new("the admin sidebar with a count", 130, 16, false, "Pages/Moderate.cshtml.cs", @"new\(""(?:appeals|reports)"",\s*""([^""]+)"""),
        new("the admin sidebar with a count", 130, 16, false, "Pages/StaffMenu.cs", @"\(""appeals"",\s*""reports"",\s*""([^""]+)""\)"),
        // A page's section rail (Site settings): 240 px, 17 px semi-bold, the same 164 px and 130 px with a count; its group
        // headings are 13 px. The profiles' rails (My profile, a player's page) are 270 px wide, so 194 px and 160 px
        new("a section rail", 164, 17, true, "Pages/Site.cshtml.cs", @"new\(""[a-z]+"",\s*""([^""]+)"",\s*""[a-z-]+"",\s*""[^""]+""\)"),
        new("a section rail's heading", 198, 13, true, "Pages/Site.cshtml.cs", @"new\(""[a-z]+"",\s*""[^""]+"",\s*""[a-z-]+"",\s*""([^""]+)""\)"),
        new("a profile's rail", 194, 17, true, "Pages/Profile.cshtml", @"class=""rail-item""[^\n]*?@T\(""([^""]+)""\)"),
        new("a profile's rail with a count", 160, 17, true, "Pages/Profile.cshtml.cs", @"\(""simpleadmin"",\s*""[a-z]+"",\s*""([^""]+)""\)"),
        new("a profile's rail with a count", 160, 17, true, "Pages/Player.cshtml", @"\(""[a-z-]+"",\s*""([^""]+)"",\s*(?:Model\.|open\b)"),
        // The header's page links (14 px): no fixed box, but a long one sends every link into the menu early. Only those
        // there by default (no Header = false)
        new("the header", 110, 14, false, "Data/SitePages.cs", @"new\(""[a-z]+"",\s*""([^""]+)"",\s*""/[^""]*"",\s*""[a-z-]+"",\s*(?:""[a-z]+""|null)\)")
    };

    // A place's labels
    public static IEnumerable<string> Labels(string app, Place place)
    {
        string file = Path.Combine(app, place.File.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(file)
            ? Regex.Matches(File.ReadAllText(file), place.Pattern).Select(m => m.Groups[1].Value).Where(s => s.Any(char.IsLetter)).Distinct()
            : Enumerable.Empty<string>();
    }

    // Barlow's advance widths (1/1000 em) for ' ' to '~', regular (400); semi-bold (600) runs about 2% wider
    private static readonly int[] Ascii =
    {
        200, 319, 263, 659, 559, 848, 658, 132, 261, 261, 397, 500, 264, 394, 278, 400,   // space ! " # $ % & ' ( ) * + , - . /
        565, 350, 536, 515, 551, 514, 515, 473, 521, 521, 339, 311, 500, 500, 500, 461,   // 0-9 : ; < = > ?
        827, 607, 627, 607, 618, 605, 568, 613, 654, 259, 577, 611, 568, 715, 676, 622,   // @ A-O
        592, 576, 612, 584, 569, 648, 589, 878, 589, 567, 549, 380, 400, 380, 450, 484,   // P-Z [ \ ] ^ _
        195, 511, 546, 520, 546, 533, 356, 535, 539, 255, 245, 501, 230, 827, 539, 545,   // ` a-o
        552, 552, 364, 481, 364, 536, 475, 721, 477, 461, 445, 302, 166, 302, 501         // p-z { | } ~
    };

    // The text's width in pixels at this size
    public static double Width(string text, double size, bool bold)
    {
        double em = 0;
        foreach (char c in text)
            em += Char(c);
        return em / 1000 * size * (bold ? 1.02 : 1);
    }

    private static double Char(char c)
    {
        if (c is >= ' ' and <= '~')
            return Ascii[c - ' '];
        switch (c)
        {
            case '\u00a0': return 200;
            case '\u202f': return 140;
            case 'ß': return 560;
            case 'ł': return 250;
            case 'Ł': return 580;
            case 'ı': return 255;
            case 'æ' or 'œ': return 830;
            case 'ø': return 545;
            case '’' or '‘': return 132;
            case '“' or '”' or '„': return 263;
            case '«' or '»': return 450;
            case '–': return 500;
            case '—': return 900;
            case '…': return 800;
        }
        // Cyrillic (Segoe UI): wide, narrow and the rest, capitals a little wider
        if (c is >= '\u0400' and <= '\u04ff')
        {
            if ("жшщюыфмЖШЩЮЫФМ".Contains(c)) return char.IsUpper(c) ? 900 : 760;
            if ("іїІЇ".Contains(c)) return 260;
            if ("гтсзэ".Contains(c)) return 460;
            return char.IsUpper(c) ? 640 : 550;
        }
        // Chinese, Japanese, Korean and full-width forms: one em
        if (c is >= '\u2e80' and <= '\u9fff' or >= '\uac00' and <= '\ud7af' or >= '\uf900' and <= '\ufaff' or >= '\uff00' and <= '\uffef' or >= '\u3000' and <= '\u303f')
            return 1000;
        // A Latin letter with marks (ü, ő, ā, ś ...): its base letter's width
        string bare = c.ToString().Normalize(NormalizationForm.FormD);
        if (bare.Length > 0 && bare[0] is >= ' ' and <= '~')
            return Ascii[bare[0] - ' '];
        return CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark ? 0 : 560;
    }
}
