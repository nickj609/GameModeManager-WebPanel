using GmmPanel.Agents;
using GmmPanel.Auth;

namespace GmmPanel.Pages;

// The top of a server's Overview and its tabs (_ServerHead). Audit: the audit log is one of them (StaffMenu.AuditIsTab). Lit:
// the open tab, on a page of its own (the audit log); on the server's pages panel.js lights the open section's
public sealed record ServerHead(ServerView View, Access Access, PanelUser? Viewer, bool Audit = false, string? Lit = null);
