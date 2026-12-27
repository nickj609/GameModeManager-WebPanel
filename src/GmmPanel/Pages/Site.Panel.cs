using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Data;
using Microsoft.AspNetCore.Mvc;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// Site settings, the running of the panel (panel admins only): who the panel admins are, the flags each part of the panel
// needs, which game servers may connect, Discord, how long records are kept, and backups. What the gmmpanel CLI does,
// from the browser. Everyone else's rights come from the servers' admin flags, so they aren't listed here.
public partial class SiteModel
{
    private readonly AccessService _access;
    private readonly Discord _discord;
    private readonly DataCleanup _cleanup;
    private readonly Backup _backup;
    private readonly ScheduledBackups _scheduled;

    public PanelData Data => _store.Current;
    public string? NewToken { get; private set; }
    public string? NewTokenServer { get; private set; }

    public ServerView? Find(string server) => _registry.Find(server);

    public Discord.DiscordSettings DiscordSettings => _discord.Settings;
    public Discord.Failure? DiscordFailure => _discord.LastFailure;

    // Permissions: one select per area; the default is stored as "no override"
    public IActionResult OnPostPermissions()
    {
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        var changed = new List<string>();
        foreach (var area in PanelPermissions.Areas)
        {
            string value = Request.Form[$"flag-{area.Id}"].ToString().Trim();
            if (value.Length == 0)
                continue;
            if (!PanelPermissions.IsFlag(value))
                return Done(F("{0} needs an admin flag, like @css/kick.", T(area.Label)), failed: true);
            string old = PanelPermissions.Need(area.Id);
            if (value == area.Default)
                data.Permissions.Remove(area.Id);
            else
                data.Permissions[area.Id] = value;
            if (old != value)
                changed.Add($"{area.Id} {old} -> {value}");
        }
        _store.Save(data);
        if (changed.Count > 0)
            _audit.Write(Admin.Audit, "permissions", null, true, string.Join(", ", changed));
        return Done(T(changed.Count == 0 ? "Nothing changed." : "Permissions saved. They count on everyone's next click."));
    }

    // Backup: settings and records as a zip (history, pictures and the Discord webhook only when ticked), sent as it's made,
    // so a big one is neither held anywhere nor kept waiting past a proxy's timeout. Every record and maybe the webhook, so a
    // Steam sign-in from the last hour first, as saving needs (StepUp's attribute only covers POSTs), then back to the
    // Backup section
    public async Task<IActionResult> OnGetBackupAsync(bool history, bool media, bool secrets)
    {
        if (!await StepUp.FreshAsync(HttpContext))
            return LocalRedirect("/signin?ReturnUrl=" + Uri.EscapeDataString("/site#backup"));
        if (_backup.Problem() is string broken)
            return Done(F("The backup failed. {0}", broken), failed: true);
        _audit.Write(Admin.Audit, $"backup downloaded (history {history}, pictures {media}, webhook {secrets})", null, true, "");
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName($"gmmpanel-backup-{GmmPanel.Data.PanelTime.Now:yyyy-MM-dd}.zip");
        Response.ContentType = "application/zip";
        Response.Headers.ContentDisposition = disposition.ToString();
        try
        {
            await _backup.WriteAsync(Response.Body, history, media, secrets, HttpContext.RequestAborted);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            // The download was stopped: nothing more to send
        }
        return new EmptyResult();
    }

    // Restore: the zip is checked now and goes in when the panel next starts (Backup.ApplyPending), as the panel holds its
    // records in memory and would save them back over files restored while it runs. Until then it can be cancelled
    public bool RestorePending => _backup.Pending;

    public async Task<IActionResult> OnPostRestoreAsync(IFormFile? file)
    {
        if (file == null || file.Length == 0)
            return Done(T("Choose a backup zip first."), failed: true);
        string? problem;
        int files;
        try
        {
            await using Stream upload = file.OpenReadStream();
            (problem, files) = await _backup.StageAsync(upload);
        }
        catch (IOException error)
        {
            return Done(F("The backup couldn't be saved. {0}", error.Message), failed: true);
        }
        if (problem != null)
            return Done(problem, failed: true);
        _audit.Write(Admin.Audit, $"backup restore waiting for a restart ({files} files)", null, true, "");
        return Done(T("Restart the panel to finish the restore."));
    }

    public IActionResult OnPostCancelRestore()
    {
        if (!_backup.Cancel())
            return Done(T("No restore is waiting."), failed: true);
        _audit.Write(Admin.Audit, "backup restore cancelled", null, true, "");
        return Done(T("Restore cancelled."));
    }

    // Scheduled backups (BackupSchedule.cs): when, where, how many, and what goes in; the last run and the next for the page
    public ScheduledBackups Scheduled => _scheduled;

    // Saved only once the folder is known to take a file, so a folder the panel can't write isn't found out at night
    public IActionResult OnPostBackupPlan(string? when, string? time, int day, int keep, string? folder, bool history, bool media, bool secrets)
    {
        if (!Owner)
            return LocalRedirect("/denied");
        when ??= "";
        time = (time ?? "").Trim();
        folder = (folder ?? "").Trim();
        if (!BackupPlan.Whens.Contains(when) || day is < 0 or > 6)
            return Done(T("That isn't a schedule."), failed: true);
        if (!TimeOnly.TryParseExact(time, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            return Done(T("Times look like 04:00."), failed: true);
        if (keep is < 1 or > BackupPlan.MaxKeep)
            return Done(F("Keep 1 to {0} backups.", BackupPlan.MaxKeep), failed: true);
        if (_scheduled.FolderProblem(folder) is string bad)
            return Done(bad, failed: true);
        string where = folder.Length > 0 ? folder : _scheduled.DefaultFolder;
        if ((when != "off" || folder.Length > 0) && _scheduled.Probe(where) is string unwritable)
            return Done(F("The panel can't write to {0}. {1}", where, T(unwritable)), failed: true);
        var plan = new BackupPlan { When = when, Time = time, Day = (DayOfWeek)day, Keep = keep, Folder = folder, History = history, Media = media, Secrets = secrets };
        _store.Change(data => data.Backups = plan);
        _audit.Write(Admin.Audit, "backup schedule", null, true, when == "off" ? "off"
            : $"{when} {time}{(when == "weekly" ? " " + plan.Day : "")}, keep {keep}, in {(folder.Length > 0 ? folder : "data/backups")} (history {history}, pictures {media}, webhook {secrets})");
        return Done(_scheduled.Next(DateTimeOffset.UtcNow) is { } next ? F("Saved. Next backup {0}.", Lang.Date(next, seconds: false)) : T("Saved. Scheduled backups are off."));
    }

    // One now, as the plan says (its folder, what goes in): waited on for up to 20 seconds, else it goes on by itself and the
    // section shows how it went once it's done
    public async Task<IActionResult> OnPostBackupNowAsync()
    {
        if (!Owner)
            return LocalRedirect("/denied");
        if (_scheduled.Running)
            return Done(T("A backup is running."), failed: true);
        _audit.Write(Admin.Audit, "backup now", null, true, $"in {(_scheduled.Plan.Folder.Length > 0 ? _scheduled.Plan.Folder : "data/backups")}");
        Task<ScheduledBackups.Run?> run = _scheduled.RunAsync(manual: true);
        if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(20))) != run)
            return Done(T("Backing up. Reload for the result."));
        return await run switch
        {
            null => Done(T("A backup is running."), failed: true),
            { Ok: true } done => Done(F("Backed up as {0}.", done.File)),
            { } failed => Done(F("The backup failed. {0}", T(failed.Problem)), failed: true)
        };
    }

    // Retention: how many days each record is kept (0 = all of it); "clean" also runs the cleanup now
    public Retention Retention => _store.Current.Retention;

    // What a file or folder in the data folder takes on disk now, for the Retention section (the logs; the records share
    // panel.db, whose size Status shows)
    public long SizeOf(string relative)
    {
        string path = Path.Combine(_store.DataDirectory, relative);
        if (System.IO.File.Exists(path))
            return new FileInfo(path).Length;
        return Directory.Exists(path) ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;
    }

    public IActionResult OnPostRetention(int audit, int chat, int counts, int players, int tickets, int logs, string? clean)
    {
        Retention keep = null!;
        _store.Change(data =>
        {
            keep = data.Retention;
            keep.AuditDays = Retention.Clamp(audit, keep.AuditDays);
            keep.ChatDays = Retention.Clamp(chat, keep.ChatDays);
            keep.CountDays = Retention.Clamp(counts, keep.CountDays);
            keep.PlayerDays = Retention.Clamp(players, keep.PlayerDays);
            keep.TicketDays = Retention.Clamp(tickets, keep.TicketDays);
            keep.LogDays = Retention.Clamp(logs, keep.LogDays);
        });
        _audit.Write(Admin.Audit, "retention", null, true, $"audit {keep.AuditDays}, chat {keep.ChatDays}, counts {keep.CountDays}, players {keep.PlayerDays}, tickets {keep.TicketDays}, logs {keep.LogDays} (days, 0 = all)");
        if (clean == "1")
            _cleanup.Run();   // Once the change is saved and its lock let go: a cleanup can take a while
        return Done(T(clean == "1" ? "Saved and cleaned up. Older records are gone." : "Saved. The cleanup applies it within 6 hours (chat, counts and players within minutes)."));
    }

    // Discord: the webhook is kept only if a new one is typed; empty keeps the old, "off" removes it
    public IActionResult OnPostDiscord(string? url, bool servers, bool tickets, bool actions, string? remove, string? test)
    {
        var settings = _discord.Settings;
        url = (url ?? "").Trim();
        if (remove != null)
            settings.Url = "";
        else if (url.Length > 0)
        {
            if (!Discord.IsWebhook(url))
                return Done(T("That isn't a Discord webhook address (https://discord.com/api/webhooks/...)."), failed: true);
            settings.Url = url;
        }
        settings.Servers = servers;
        settings.Tickets = tickets;
        settings.Actions = actions;
        _discord.Save(settings);
        _discord.Learn(Request.Host.Value ?? "");   // For links and map pictures in posts
        _audit.Write(Admin.Audit, "discord settings", null, true, settings.Url.Length == 0 ? "off" : $"servers={servers} tickets={tickets} actions={actions}");
        if (test != null && settings.Url.Length > 0)
            _discord.Test();
        return Done(T(remove != null ? "Discord posts are off." : test != null ? "Saved, and a test post is on its way." : "Discord settings saved."));
    }


    public IActionResult OnPostAddAdmin(string? steamId, string? name, string? servers)
    {
        steamId = (steamId ?? "").Trim();
        name = (name ?? "").Trim();
        if (!CommandCatalog.IsSteamId(steamId))
            return Done(T("Enter a SteamID64 (17 digits, starting 7656119)."), failed: true);
        if (CommandCatalog.TextProblem(name, 40, "The name", allowEmpty: false) is string bad)
            return Done(bad, failed: true);
        List<string> limited = (servers ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (limited.Any(s => !Data.Servers.Any(e => e.Name.Equals(s, StringComparison.OrdinalIgnoreCase))))
            return Done(T("Only servers on this page can be listed."), failed: true);

        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (limited.Count > 0 && steamId == Admin.SteamId)
            return Done(T("You can't limit yourself. Another panel admin can."), failed: true);
        data.Admins.RemoveAll(a => a.SteamId == steamId);
        data.Admins.Add(new AdminEntry { SteamId = steamId, Name = name, Role = Roles.Admin, Servers = limited });
        _store.Save(data);
        _access.Forget(steamId);
        _audit.Write(Admin.Audit, $"panel admin add {name} ({steamId})", null, true, limited.Count == 0 ? "every server" : string.Join(", ", limited));
        return Done(limited.Count == 0 ? F("{0} is a panel admin.", name) : F("{0} is an admin on {1}.", name, string.Join(", ", limited)));
    }

    public IActionResult OnPostRemoveAdmin(string? steamId)
    {
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (steamId == Admin.SteamId)
            return Done(T("You can't remove yourself. Another panel admin can."), failed: true);
        AdminEntry? entry = data.Admins.FirstOrDefault(a => a.SteamId == steamId);
        if (entry == null)
            return Done(T("That panel admin isn't on the list."), failed: true);
        data.Admins.Remove(entry);
        _store.Save(data);
        _access.Forget(entry.SteamId);
        _audit.Write(Admin.Audit, $"panel admin remove {entry.Name} ({entry.SteamId})", null, true, "");
        return Done(F("{0} is no longer a panel admin. Their servers' admin flags still count.", entry.Name));
    }

    // A new server (add), or a new token for one already on the list (the old token stops working and its link closes)
    public IActionResult OnPostToken(string? server, bool add, string? label)
    {
        label = (label ?? "").Trim();
        if (add && label.Length > 0 && LabelProblem(label) is string badLabel)
            return Done(badLabel, failed: true);
        // A new server's ID comes from its display name unless one is given
        server = (server ?? "").Trim();
        if (add && server.Length == 0)
            server = GmmPanel.Data.ServerNames.NewId(label, Data.Servers.Select(s => s.Name));
        if (!PanelStore.IsServerName(server))
            return Done(T("Server names use letters, digits, - and _ (up to 40), like Production or Deathmatch-2."), failed: true);
        bool existed = Data.Servers.Any(s => s.Name.Equals(server, StringComparison.OrdinalIgnoreCase));
        // Adding a name that's taken would replace that server's token and cut it off: each server needs its own name
        if (add && existed)
            return Done(F("{0} is taken. Try {0}-2 or {0}-EU.", server), failed: true);
        // Added with its display name in one change, refused if another admin added that ID meanwhile
        string? token = add ? _store.AddServer(server, label) : _store.NewServerToken(server);
        if (token == null)
            return Done(F("{0} is taken. Try {0}-2 or {0}-EU.", server), failed: true);
        NewToken = token;
        NewTokenServer = server;
        _audit.Write(Admin.Audit, existed ? $"new token for {server}" : $"add server {server}", server, true, "from the Panel page");
        string shown = GmmPanel.Data.ServerNames.Label(server);
        bool shared = add && _store.Current.Servers.Count(s => GmmPanel.Data.ServerNames.Label(s.Name).Equals(shown, StringComparison.OrdinalIgnoreCase)) > 1;
        return Done(existed ? T("New token. The old one stops working.")
            : F("Added. Its ID is {0}.", server) + (shared ? " " + F("Another server is also shown as {0}.", shown) : ""));
    }

    // A server's display name: what people read on its tab, card and pages. Its ID (token, history, links) stays the same.
    // With its About: the owner's few lines on its public page
    public IActionResult OnPostServerLabel(string? server, string? label, string? about)
    {
        label = (label ?? "").Trim();
        if (label.Length > 0 && LabelProblem(label) is string bad)
            return Done(bad, failed: true);
        about = AboutText(about);
        if (AboutProblem(about) is string badAbout)
            return Done(badAbout, failed: true);
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (data.Servers.FirstOrDefault(s => s.Name.Equals(server, StringComparison.OrdinalIgnoreCase)) is not { } entry)
            return Done(T("That server isn't on the list."), failed: true);
        bool aboutChanged = entry.About != about;
        entry.DisplayName = label == entry.Name ? "" : label;
        entry.About = about;
        if (Place(entry) is string badPlace)
            return Done(badPlace, failed: true);
        _store.Save(data);
        _audit.Write(Admin.Audit, $"server {entry.Name} display name {(label.Length > 0 ? label : "cleared")}", entry.Name, true, "");
        if (aboutChanged)
            _audit.Write(Admin.Audit, $"server {entry.Name} about {(about.Length > 0 ? "changed" : "cleared")}", entry.Name, true, "");
        string shown = label.Length > 0 ? label : entry.Name;
        // Two servers may share a name if the owner wants; say so, as visitors can't tell them apart
        bool shared = data.Servers.Count(s => (s.DisplayName.Length > 0 ? s.DisplayName : s.Name).Equals(shown, StringComparison.OrdinalIgnoreCase)) > 1;
        return Done(shared ? F("Saved. Another server is also shown as {0}, so people can't tell them apart.", shown) : F("{0} is shown as {1}.", entry.Name, shown));
    }

    // About: a few short lines, each a paragraph (Markdown links and emphasis, as the rules), no blank lines between
    public const int MaxAbout = 400, MaxAboutLines = 4;

    internal static string AboutText(string? about) =>
        string.Join('\n', (about ?? "").Replace("\r\n", "\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    internal static string? AboutProblem(string about) =>
        about.Length > MaxAbout ? N(MaxAbout, "{1} can be up to {0} character.", "{1} can be up to {0} characters.", T("The description"))
        : about.Count(c => c == '\n') >= MaxAboutLines ? N(MaxAboutLines, "{1} can be up to {0} line.", "{1} can be up to {0} lines.", T("The description"))
        : about.Any(c => char.IsControl(c) && c != '\n') ? F("{0} can't contain control characters.", T("The description"))
        : null;
    // Its location and tags from the same form (ServerPlaces), when the form has them (an older page's doesn't: kept as they
    // are). Why they can't be saved, or null
    private string? Place(ServerEntry entry)
    {
        if (Request.Form.ContainsKey("location"))
            entry.Location = GmmPanel.Data.ServerPlaces.Find(Request.Form["location"].ToString())?.Id ?? "";
        if (!Request.Form.ContainsKey("tags"))
            return null;
        var (tags, problem) = GmmPanel.Data.ServerPlaces.Tags(Request.Form["tags"].ToString());
        if (problem == null)
            entry.Tags = tags;
        return problem;
    }

    private static string? LabelProblem(string label) =>
        CommandCatalog.TextProblem(label, GmmPanel.Data.ServerNames.MaxLabel, "The display name", allowEmpty: false);

    // Where game servers connect: only GameModeManager.json changes when it does (their tokens stay the same)
    public IActionResult OnPostAgentUrl(string? url)
    {
        url = (url ?? "").Trim();
        if (url.Length > 0 && GmmSettings.AgentUrlProblem(url) is string problem)
            return Done(T(problem), failed: true);
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        data.AgentUrl = url;
        _store.Save(data);
        _audit.Write(Admin.Audit, $"agent address {(url.Length > 0 ? url : "the panel's own")}", null, true, "");
        return Done(T(url.Length > 0
            ? "Saved. Set it in each server's GameModeManager.json too."
            : "Saved. Servers connect to the panel's own address."));
    }

    public string AgentUrl => GmmSettings.AgentUrl(Data, Request);

    public IActionResult OnPostRemoveServer(string? server)
    {
        using PanelStore.Editing edit = _store.Edit();
        PanelData data = edit.Data;
        if (data.Servers.RemoveAll(s => s.Name.Equals(server, StringComparison.OrdinalIgnoreCase)) == 0)
            return Done(T("That server isn't on the list."), failed: true);
        _store.Save(data);
        _registry.Forget(server!);   // Now if its link is down; else once it closes, as its token no longer works
        _audit.Write(Admin.Audit, $"remove server {server}", server, true, "");
        return Done(F("{0} is removed. Its token no longer works.", server));
    }

    private IActionResult Done(string message, bool failed = false)
    {
        if (failed)
            return Fail(message);
        Message = message;
        return Page();
    }
}
