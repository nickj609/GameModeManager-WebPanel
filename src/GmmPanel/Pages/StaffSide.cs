using GmmPanel.Data;

namespace GmmPanel.Pages;

// What _StaffSide draws: the servers to switch between, and the sections of the one picked. Lit: the item a page without
// sections of its own belongs to (Tasks, a ticket); elsewhere panel.js lights the open section.
public sealed record StaffSide(ServerChoices Servers, List<StaffMenu.Group> Groups, string? Lit, bool Drawer = false);
