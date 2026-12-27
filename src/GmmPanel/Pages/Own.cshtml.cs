using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace GmmPanel.Pages;

// A page the owner wrote (Site settings, Pages; Data/OwnPage.cs), for everyone. No text yet: the page isn't there
[EnableRateLimiting("public")]
public class OwnModel : PanelPage
{
    private readonly PanelStore _store;

    public OwnModel(PanelStore store)
    {
        _store = store;
    }

    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    public string Title { get; private set; } = "";
    public string About { get; private set; } = "";
    public bool Listed { get; private set; }
    public bool Accent { get; private set; }   // The first button of each card, and of the lines above them
    public OwnPage.Card? Intro { get; private set; }
    public List<OwnPage.Card> Cards { get; private set; } = new();

    public IActionResult OnGet()
    {
        PanelData data = _store.Current;
        if (data.OwnPages.FirstOrDefault(p => p.Id == Id) is not { Text.Length: > 0 } page)
            return NotFound();
        Title = SitePages.Title(Id, Id);
        About = SitePages.About(Id);
        Listed = SitePages.Listed(data, SitePages.Of(data).First(p => p.Id == Id));
        Accent = page.Accent;
        Cards = OwnPage.Read(page.Text);
        if (Cards is [{ Title.Length: 0 } first, ..])
        {
            Intro = first;
            Cards.RemoveAt(0);
        }
        return Page();
    }
}
