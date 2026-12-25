using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Data;
using GmmPanel.Protocol;
using Microsoft.AspNetCore.Mvc;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Pages;

// Tasks: one action on several servers at once (Run now), or on a schedule (once, every day at a time, every few minutes).
// For staff who can manage or administer at least one server. Each server checks the person's flags on every run.
public class TasksModel : PanelPage
{
    private readonly PanelStore _store;
    private readonly AgentRegistry _registry;
    private readonly Jobs _jobs;
    private readonly TaskRunner _runner;
    private readonly AuditLog _audit;

    public TasksModel(PanelStore store, AgentRegistry registry, Jobs jobs, TaskRunner runner, AuditLog audit)
    {
        _store = store;
        _registry = registry;
        _jobs = jobs;
        _runner = runner;
        _audit = audit;
    }

    public static readonly int[] EveryChoices = { 5, 10, 15, 30, 60, 120, 240, 360, 720 };

    // The servers this person can run tasks on (manage or administer there), and the choices they offer together
    public List<ServerView> Servers { get; } = new();
    // Only one: it's the one every task runs on, so the page has nothing to pick and no servers to name
    public bool OneServer => Servers.Count == 1;
    public List<NamedItem> Modes { get; private set; } = new();
    public List<NamedItem> Maps { get; private set; } = new();
    public List<NamedItem> Settings { get; private set; } = new();
    public List<NamedItem> Actions { get; private set; } = new();
    private List<(string Key, string Label, List<(string Value, string Label)> Choices)> Rotation { get; set; } = new();
    private List<ValueSettingInfo> ValueSettings { get; set; } = new();
    // "Change setting": every setting, as "on:name" (on or off) or "value:name" (its own values), and the one picked. "Set
    // rotation": the Rotation page's rows, as "rotation:key"
    public List<(string Value, string Label)> Targets { get; private set; } = new();
    public string Target { get; private set; } = "";
    public List<(string Value, string Label)> Choices(string target) => target.StartsWith("rotation:")
        ? Rotation.FirstOrDefault(r => r.Key == target["rotation:".Length..]).Choices ?? new()
        : target.StartsWith("value:")
        ? ValueSettings.FirstOrDefault(v => v.Name == target["value:".Length..])?.Choices.Select(c => (c, c)).ToList() ?? new()
        : new() { ("true", T("On")), ("false", T("Off")) };
    private bool _everyServer;   // "Message all servers"
    public List<Jobs.Job> List { get; private set; } = new();
    public List<TaskRunner.ServerResult>? Results { get; private set; }
    public string? Problem { get; private set; }
    public string Kind { get; private set; } = "mode";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
            return Redirect("/denied");
        return Page();
    }

    // The fields for the chosen kind of task
    public async Task<IActionResult> OnGetFieldsAsync(string? kind, string? target)
    {
        if (!await LoadAsync())
            return Forbid();
        Kind = TaskKinds.Menu.Any(k => k.Id == kind) ? kind! : "mode";
        Offer(Kind);
        if (Targets.Any(t => t.Value == target))
            Target = target!;
        return Partial("_TaskFields", this);
    }

    public async Task<IActionResult> OnPostRunAsync()
    {
        if (!await LoadAsync())
            return Forbid();
        if (Read(out var kind, out var fields, out var servers) is string problem)
        {
            Problem = problem;
            return Partial("_TaskResults", this);
        }
        // A console line needs a Steam sign-in from the last hour, as on the Console tab (CommandService asks for the proof)
        StepUp.Proof? signIn = await StepUp.Proof.OfAsync(HttpContext);
        if (signIn == null && TaskKinds.IsConsole(kind!, fields))
            return SignInFirst();
        Results = await _runner.RunAsync(Admin, kind!, fields, servers, Request.Form["onlyPlayers"] == "true", signIn);
        return Partial("_TaskResults", this);
    }

    public async Task<IActionResult> OnPostScheduleAsync()
    {
        if (!await LoadAsync())
            return Forbid();
        if (Read(out var kind, out var fields, out var servers) is string problem)
        {
            Problem = problem;
            return Partial("_TaskResults", this);
        }
        // A console line runs later with nobody signed in: only panel admins of its servers schedule one, with a Steam sign-in
        // from the last hour (each run checks they still are)
        if (TaskKinds.IsConsole(kind!, fields))
        {
            if (!servers.All(Admin.IsServerAdmin))
            {
                Problem = Lang.T("Only panel admins can schedule console commands.");
                return Partial("_TaskResults", this);
            }
            if (!await StepUp.FreshAsync(HttpContext))
                return SignInFirst();
        }
        var job = new Jobs.Job
        {
            Kind = kind!.Id, Fields = fields, Servers = _everyServer && Admin.IsPanelAdmin ? new() : servers, When = Request.Form["when"].ToString(),
            OnlyWithPlayers = Request.Form["onlyPlayers"] == "true", BySteamId = Admin.SteamId, ByName = Admin.Name
        };
        switch (job.When)
        {
            case "once":
                // Typed in the panel's time zone, as the form says beside it
                if (!DateTime.TryParse(Request.Form["at"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime at)
                    || PanelTime.FromLocal(at) <= DateTimeOffset.UtcNow)
                    Problem = T("Pick a date and time in the future.");
                else
                    job.At = PanelTime.FromLocal(at);
                break;
            case "daily":
                job.Time = Request.Form["time"].ToString();
                job.Days = Request.Form["days"].Select(d => int.TryParse(d, out int n) && n is >= 0 and <= 6 ? (DayOfWeek?)n : null).OfType<DayOfWeek>().Distinct().ToList();
                if (!TimeOnly.TryParseExact(job.Time, "HH:mm", out _))
                    Problem = T("Pick a time of day.");
                break;
            case "every":
                job.Every = int.TryParse(Request.Form["every"], out int every) && EveryChoices.Contains(every) ? every : 0;
                if (job.Every == 0)
                    Problem = T("Choose how often.");
                break;
            default:
                Problem = T("Choose whether it runs once, every day, or every few minutes.");
                break;
        }
        if (Problem != null)
            return Partial("_TaskResults", this);
        if (!_jobs.Add(job))
        {
            Problem = T("You have the most tasks one person can have. Delete one first.");
            return Partial("_TaskResults", this);
        }
        _audit.Write(Admin.Audit, $"task scheduled: {TaskKinds.Describe(kind, fields)} ({English(() => Jobs.Schedule(job))})", null, true, "");
        Response.Headers["HX-Trigger"] = "refreshJobs";
        Problem = null;
        Results = null;
        Scheduled = Jobs.Schedule(job);
        return Partial("_TaskResults", this);
    }

    public string? Scheduled { get; private set; }

    // The problem is a stale sign-in: the banner links to Steam and back
    public bool NeedsSignIn { get; private set; }

    private IActionResult SignInFirst()
    {
        Problem = Lang.T("The console needs a sign-in from the last hour.");
        NeedsSignIn = true;
        return Partial("_TaskResults", this);
    }

    public async Task<IActionResult> OnGetJobsAsync()
    {
        if (!await LoadAsync())
            return Forbid();
        return Partial("_TaskList", this);
    }

    public async Task<IActionResult> OnPostJobAsync(string id, string act)
    {
        if (!await LoadAsync())
            return Forbid();
        Jobs.Job? job = _jobs.Find(id);
        if (job != null && CanChange(job))
        {
            if (act == "delete")
                _jobs.Remove(id);
            else
                _jobs.SetPaused(id, act == "pause");
            // Which task, in words, as its schedule line says it (AuditText words the rest); the id finds it in the jobs table
            string what = TaskKinds.Find(job.Kind) is { } kind ? TaskKinds.Describe(kind, job.Fields) : job.Kind;
            _audit.Write(Admin.Audit, $"task {id} {act}: {what}", null, true, "");
        }
        List = Visible();
        return Partial("_TaskList", this);
    }

    // The maker, or a panel admin
    public bool CanChange(Jobs.Job job) => job.BySteamId == Admin.SteamId || Admin.IsPanelAdmin;

    // The names of up to three, else how many (the names are the cell's tooltip)
    public string ServersText(Jobs.Job job) => job.Servers.Count switch { 0 => "All servers", > 3 => $"{job.Servers.Count} servers", _ => string.Join(", ", job.Servers.Select(ServerNames.Label)) };

    // The kind, fields and servers from the form; null when they're fine
    private string? Read(out TaskKinds.Kind? kind, out Dictionary<string, string> fields, out List<string> servers)
    {
        string chosen = Request.Form["kind"].ToString(), target = Request.Form["target"].ToString(), value = Request.Form["value"].ToString();
        _everyServer = chosen == "sayall";
        Offer(chosen);
        bool hasValues = chosen == "setting" && target.StartsWith("value:");
        kind = TaskKinds.Find(_everyServer ? "say" : hasValues ? "value" : chosen);
        fields = new();
        servers = new();
        if (kind == null)
            return "Choose what to do.";
        foreach (string field in kind.Fields)
            fields[field] = Request.Form[field].ToString().Trim();
        if (chosen is "setting" or "rotation")
        {
            var picked = Targets.FirstOrDefault(t => t.Value == target);
            var choice = Choices(target).FirstOrDefault(v => v.Value == value);
            if (picked.Value == null || choice.Value == null)
                return "Choose a setting and its value.";
            string name = target[(target.IndexOf(':') + 1)..];
            if (chosen == "rotation")
                (fields["rotation"], fields["rotationLabel"]) = ($"{name}|{value}", $"{picked.Label} set to {choice.Label}");
            else if (hasValues)
                (fields["pick"], fields["pickLabel"]) = ($"{name}|{value}", $"{picked.Label} set to {choice.Label}");
            else
                (fields["setting"], fields["on"]) = (name, value);
        }
        if (kind.Id == "rotation" && Request.Form["save"] == "true")
            fields["save"] = "true";
        if (TaskKinds.Problem(kind, fields) is string problem)
            return problem;
        // Labels, for the list and the audit
        if (fields.GetValueOrDefault("mode") is { } mode && Modes.FirstOrDefault(m => m.Name == mode) is { } m1) fields["modeLabel"] = m1.Label;
        if (fields.GetValueOrDefault("setting") is { } setting && Settings.FirstOrDefault(s => s.Name == setting) is { } s1) fields["settingLabel"] = s1.Label;
        if (fields.GetValueOrDefault("action") is { } action && Actions.FirstOrDefault(a => a.Name == action) is { } a1) fields["actionLabel"] = a1.Label;

        var mine = Servers.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        servers = _everyServer || OneServer ? mine.ToList() : Request.Form["servers"].OfType<string>().Where(mine.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (servers.Count == 0)
            return "Tick at least one server.";
        return null;
    }

    private async Task<bool> LoadAsync()
    {
        if (Viewer == null)
            return false;
        foreach (ServerEntry entry in _store.Current.Servers.Where(s => Viewer.CanUse(s.Name)).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            Access access = await AccessAsync(entry.Name);
            if (access.CanManage || access.CanAdminister)
                Servers.Add(_registry.Get(entry.Name));
        }
        if (Servers.Count == 0)
            return false;
        var statuses = Servers.Select(s => s.Status).OfType<StatusSnapshot>().ToList();
        Modes = Union(statuses.SelectMany(s => s.Modes));
        Maps = Union(statuses.SelectMany(s => s.Maps));
        Settings = Union(statuses.SelectMany(s => s.Settings));
        Actions = Union(statuses.SelectMany(s => s.Actions));
        Rotation = TaskKinds.RotationChoices(statuses.FirstOrDefault()?.Rotation ?? new RotationInfo());
        ValueSettings = statuses.SelectMany(s => s.ValueSettings).GroupBy(v => v.Name).Select(g => g.First()).ToList();
        List = Visible();
        return true;
    }

    // What the second field offers for "Change setting" and "Set rotation"
    private void Offer(string kind)
    {
        Targets = kind == "rotation" ? Rotation.Select(r => (Value: $"rotation:{r.Key}", r.Label)).ToList()
            : Settings.Select(s => (Value: $"on:{s.Name}", s.Label)).Concat(ValueSettings.Select(v => (Value: $"value:{v.Name}", v.Label)))
            .OrderBy(t => t.Label, StringComparer.OrdinalIgnoreCase).ToList();
        Target = Targets.FirstOrDefault().Value ?? "";
    }

    // Panel admins see every task; others see their own
    private List<Jobs.Job> Visible() => _jobs.List().Where(j => Admin.IsPanelAdmin || j.BySteamId == Admin.SteamId).ToList();

    private static List<NamedItem> Union(IEnumerable<NamedItem> items) => items
        .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
        .OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase).ToList();
}
