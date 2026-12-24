using System.Security.Cryptography;
using System.Text.Json;
using GmmPanel.Agents;
using GmmPanel.Auth;
using GmmPanel.Commands;
using GmmPanel.Protocol;
using Microsoft.Data.Sqlite;
using static GmmPanel.Data.Lang;

namespace GmmPanel.Data;

// Tasks: one action on several servers, now (bulk) or on a schedule (once, every day at a time, or every few minutes).
// Each run goes through CommandService as the person who made it, so their admin flags on each server are checked again
// every time, refusals come back as on a click, and everything is in the audit log. A console line (Run command) also
// needs a Steam sign-in from the last hour, and only panel admins schedule one. Kept in data/panel.db (table jobs) and in memory.
public static class TaskKinds
{
    // What a task can do, in the in-game menus' words, with the command it sends and the fields it needs
    public sealed record Kind(string Id, string Label, string Command, string[] Fields);

    public static readonly Kind[] All =
    {
        new("mode", "Change mode", "change_mode", new[] { "mode" }),
        new("nextmode", "Set next mode", "set_next_mode", new[] { "mode" }),
        new("map", "Change map", "change_map", new[] { "map" }),
        new("setting", "Change setting", "set_setting", new[] { "setting", "on" }),
        new("value", "Change setting", "set_value", new[] { "pick" }),
        new("action", "Run action", "run_action", new[] { "action" }),
        new("rotation", "Set rotation", "set_rotation", new[] { "rotation" }),
        new("restart", "Restart match", "restart_match", Array.Empty<string>()),
        new("say", "Send message", "console", new[] { "text" }),
        new("console", "Run command", "console", new[] { "line" })
    };

    // The list to pick from. "setting" covers "value" too, as the setting picked says which it is, and "sayall" is a "say" to every
    // server: Tasks turns both into the kinds above, so a scheduled task is always one of those
    public static readonly (string Id, string Label)[] Menu = All.Where(k => k.Id != "value")
        .SelectMany(k => k.Id == "say" ? new[] { (k.Id, k.Label), ("sayall", "Message all servers") } : new[] { (k.Id, k.Label) }).ToArray();

    public static Kind? Find(string? id) => All.FirstOrDefault(k => k.Id == id);

    // The command's arguments from the task's fields ("say" becomes a console say, checked like any console line)
    public static Dictionary<string, string> Args(Kind kind, Dictionary<string, string> fields)
    {
        var args = kind.Fields.Where(fields.ContainsKey).ToDictionary(f => f, f => fields[f]);
        if (kind.Id == "say")
            args = new() { ["line"] = $"say {fields.GetValueOrDefault("text")}" };
        // "sv_gravity|400": a value setting and the value picked
        if (kind.Id == "value" && fields.GetValueOrDefault("pick") is string chosen && chosen.Split('|', 2) is [var name, var choice])
            args = new() { ["setting"] = name, ["value"] = choice };
        // "modes|true": the Rotation page's key and value; "save" also writes it into GameModeManager.json
        if (kind.Id == "rotation" && fields.GetValueOrDefault("rotation") is string pick && pick.Split('|') is [var key, var value])
        {
            args = new() { ["key"] = key, ["value"] = value };
            if (fields.GetValueOrDefault("save") == "true")
                args["save"] = "true";
        }
        return args;
    }

    // The Rotation page's rows a task offers, in its words: the key, its label and what it can be set to
    public static List<(string Key, string Label, List<(string Value, string Label)> Choices)> RotationChoices(RotationInfo r)
    {
        List<(string, string)> onOff = new() { ("true", T("On")), ("false", T("Off")) };
        return new()
        {
            ("maps", T("Map rotation"), onOff),
            ("modes", T("Mode rotation"), onOff),
            ("modeVote", T("Mode change"), new() { ("random", T("Random mode")), ("vote", T("Vote on modes")) }),
            ("interval", T("Change mode every"), r.IntervalChoices.Select(n => (n.ToString(), N(n, "{0} map", "{0} maps"))).ToList()),
            ("countSkipped", T("Count skipped maps"), onOff),
            ("rtv", T("RTV / Nominate"), onOff),
            ("whenEmpty", T("Rotate when empty"), onOff),
            ("emptyMinutes", T("Empty server wait"), r.EmptyChoices.Select(n => (n.ToString(), N(n, "{0} minute", "{0} minutes"))).ToList())
        };
    }

    // What's wrong with the fields before anything is sent (each server checks the rest)
    public static string? Problem(Kind kind, Dictionary<string, string> fields)
    {
        foreach (string field in kind.Fields)
            if (string.IsNullOrWhiteSpace(fields.GetValueOrDefault(field)))
                return field switch { "text" => "Write the message.", "line" => "Type the command.", _ => $"Choose the {field}." };
        // Sent as a console say: GameModeManager checks a console line only for passwords, so the panel keeps it one chat
        // line (no quotes, semicolons, backslashes or control characters, as its CleanText)
        if (kind.Id == "say" && CommandCatalog.TextProblem(fields["text"], CommandCatalog.MaxMessage, "The message", allowEmpty: false) is string bad)
            return bad;
        if (kind.Id == "setting" && fields.GetValueOrDefault("on") is not ("true" or "false"))
            return "Choose on or off.";
        return null;
    }

    // A console line other than a chat line: it needs a Steam sign-in from the last hour, and only panel admins schedule one
    public static bool IsConsole(Kind kind, Dictionary<string, string> fields) =>
        kind.Command == "console" && !CommandCatalog.IsChatLine(Args(kind, fields).GetValueOrDefault("line") ?? "");

    // "Change mode: Casual" for lists and the audit
    // The task list's two columns: what kind of task (translated by the page) and what it sets
    public static string Value(Kind kind, Dictionary<string, string> fields) => kind.Id switch
    {
        "mode" or "nextmode" => fields.GetValueOrDefault("modeLabel") ?? fields.GetValueOrDefault("mode") ?? "",
        "map" => fields.GetValueOrDefault("map") ?? "",
        "setting" => Lang.F(fields.GetValueOrDefault("on") == "true" ? "{0} on" : "{0} off", fields.GetValueOrDefault("settingLabel") ?? fields.GetValueOrDefault("setting")),
        "action" => fields.GetValueOrDefault("actionLabel") ?? fields.GetValueOrDefault("action") ?? "",
        "say" => $"\"{fields.GetValueOrDefault("text")}\"",
        "console" => fields.GetValueOrDefault("line") ?? "",
        "value" => fields.GetValueOrDefault("pickLabel") ?? fields.GetValueOrDefault("pick") ?? "",
        "rotation" => (fields.GetValueOrDefault("rotationLabel") ?? fields.GetValueOrDefault("rotation") ?? "") + (fields.GetValueOrDefault("save") == "true" ? " " + Lang.T("(saved in GameModeManager.json)") : ""),
        _ => ""
    };

    public static string Describe(Kind kind, Dictionary<string, string> fields) => kind.Id switch
    {
        "mode" or "nextmode" => $"{kind.Label}: {fields.GetValueOrDefault("modeLabel") ?? fields.GetValueOrDefault("mode")}",
        "map" => $"{kind.Label}: {fields.GetValueOrDefault("map")}",
        "setting" => $"{fields.GetValueOrDefault("settingLabel") ?? fields.GetValueOrDefault("setting")} {(fields.GetValueOrDefault("on") == "true" ? "on" : "off")}",
        "action" => $"{kind.Label}: {fields.GetValueOrDefault("actionLabel") ?? fields.GetValueOrDefault("action")}",
        "say" => $"Chat: \"{fields.GetValueOrDefault("text")}\"",
        "console" => $"Console: {fields.GetValueOrDefault("line")}",
        "value" => fields.GetValueOrDefault("pickLabel") ?? fields.GetValueOrDefault("pick") ?? kind.Label,
        "rotation" => $"{fields.GetValueOrDefault("rotationLabel") ?? fields.GetValueOrDefault("rotation")}{(fields.GetValueOrDefault("save") == "true" ? " (saved in GameModeManager.json)" : "")}",
        _ => kind.Label
    };
}

public sealed class Jobs
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly PanelStore _store;
    private readonly object _lock = new();
    private List<Job> _jobs;

    // Steps only ever get added at the end (PanelDb.Ensure). Text columns may be NULL (read as ""): an old file's hand-edited null
    private static readonly string[] Schema =
    {
        """
        CREATE TABLE jobs (
            id TEXT NOT NULL PRIMARY KEY,
            kind TEXT,
            fields TEXT,                   -- JSON object
            servers TEXT,                  -- JSON list
            schedule TEXT,                 -- The Job's When: once, daily or every
            at INTEGER,                    -- Unix milliseconds, UTC (the times below too)
            time TEXT,
            days TEXT,                     -- JSON list of DayOfWeek numbers (0 = Sunday)
            every INTEGER NOT NULL,
            only_with_players INTEGER NOT NULL,
            paused INTEGER NOT NULL,
            by_steam_id TEXT,
            by_name TEXT,
            created INTEGER NOT NULL,
            next INTEGER,
            last_run INTEGER,
            last_result TEXT
        );
        """
    };

    private static readonly string[] Columns =
    {
        "id", "kind", "fields", "servers", "schedule", "at", "time", "days", "every", "only_with_players", "paused", "by_steam_id", "by_name", "created",
        "next", "last_run", "last_result"
    };

    private static readonly string Upsert = $"INSERT INTO jobs ({string.Join(", ", Columns)}) VALUES ({string.Join(", ", Columns.Select(c => "@" + c))}) " +
        $"ON CONFLICT (id) DO UPDATE SET {string.Join(", ", Columns.Skip(1).Select(c => $"{c} = excluded.{c}"))}";

    public Jobs(PanelStore store, ILogger<Jobs> logger)
    {
        _store = store;
        store.Db.Ensure("jobs", Schema);
        // jobs.json from before panel.db (or an old backup restored): it replaces what's here
        store.Db.Import("jobs", "jobs.json", (c, t) =>
        {
            List<Job> old = JsonFile.Load<List<Job>>(Path.Combine(store.DataDirectory, "jobs.json"), Json, logger);
            PanelDb.Execute(c, t, "DELETE FROM jobs");
            foreach (Job job in old)
                Write(c, t, job);
        });
        _jobs = store.Db.Read(c => StoreRows.Query(c, "SELECT * FROM jobs ORDER BY created, rowid", row => new Job
        {
            Id = row.Text("id"), Kind = row.Text("kind"), Fields = row.FromJson<Dictionary<string, string>>("fields"), Servers = row.FromJson<List<string>>("servers"),
            When = row.Text("schedule"), At = row.TimeOrNull("at"), Time = row.Text("time"), Days = row.FromJson<List<DayOfWeek>>("days"), Every = (int)row.Number("every"),
            OnlyWithPlayers = row.Flag("only_with_players"), Paused = row.Flag("paused"), BySteamId = row.Text("by_steam_id"), ByName = row.Text("by_name"),
            Created = row.Time("created"), Next = row.TimeOrNull("next"), LastRun = row.TimeOrNull("last_run"), LastResult = row.Text("last_result")
        }));
    }

    // One job's row, new or changed
    private static void Write(SqliteConnection c, SqliteTransaction t, Job x) =>
        PanelDb.Execute(c, t, Upsert,
            ("@id", x.Id), ("@kind", x.Kind), ("@fields", StoreRows.ToJson(x.Fields)), ("@servers", StoreRows.ToJson(x.Servers)), ("@schedule", x.When),
            ("@at", StoreRows.Ms(x.At)), ("@time", x.Time), ("@days", StoreRows.ToJson(x.Days)), ("@every", x.Every), ("@only_with_players", x.OnlyWithPlayers),
            ("@paused", x.Paused), ("@by_steam_id", x.BySteamId), ("@by_name", x.ByName), ("@created", StoreRows.Ms(x.Created)), ("@next", StoreRows.Ms(x.Next)),
            ("@last_run", StoreRows.Ms(x.LastRun)), ("@last_result", x.LastResult));

    public sealed class Job
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "";                         // TaskKinds id
        public Dictionary<string, string> Fields { get; set; } = new();
        public List<string> Servers { get; set; } = new();             // Empty: every server the maker can use
        public string When { get; set; } = "once";                     // once, daily or every
        public DateTimeOffset? At { get; set; }                        // once
        public string Time { get; set; } = "";                         // daily: HH:mm, the panel's own time
        public List<DayOfWeek> Days { get; set; } = new();             // daily: empty = every day
        public int Every { get; set; }                                 // every: minutes
        public bool OnlyWithPlayers { get; set; }                      // Skip a server nobody's on
        public bool Paused { get; set; }
        public string BySteamId { get; set; } = "";
        public string ByName { get; set; } = "";
        public DateTimeOffset Created { get; set; }
        public DateTimeOffset? Next { get; set; }                      // Null: done (a once that ran) or missed
        public DateTimeOffset? LastRun { get; set; }
        public string LastResult { get; set; } = "";

        public Job Clone() => (Job)MemberwiseClone();
    }

    public List<Job> List()
    {
        lock (_lock)
            return _jobs.OrderBy(j => j.Next == null).ThenBy(j => j.Next).Select(j => j.Clone()).ToList();
    }

    public Job? Find(string id)
    {
        lock (_lock)
            return _jobs.FirstOrDefault(j => j.Id == id)?.Clone();
    }

    public void Add(Job job)
    {
        lock (_lock)
        {
            job.Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
            job.Created = DateTimeOffset.UtcNow;
            job.Next = NextRun(job, DateTimeOffset.UtcNow);
            _store.Db.Write((c, t) => Write(c, t, job));
            _jobs.Add(job);
        }
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            _store.Db.Write((c, t) => PanelDb.Execute(c, t, "DELETE FROM jobs WHERE id = @id", ("@id", id)));
            _jobs.RemoveAll(j => j.Id == id);
        }
    }

    public void SetPaused(string id, bool paused)
    {
        lock (_lock)
        {
            if (_jobs.FindIndex(j => j.Id == id) is not (>= 0 and var at))
                return;
            Job job = _jobs[at].Clone();
            job.Paused = paused;
            if (!paused)
                job.Next = NextRun(job, DateTimeOffset.UtcNow);
            _store.Db.Write((c, t) => Write(c, t, job));
            _jobs[at] = job;
        }
    }

    // The runner: the jobs due now, and afterwards what happened
    public List<Job> Due(DateTimeOffset now)
    {
        lock (_lock)
            return _jobs.Where(j => !j.Paused && j.Next != null && j.Next <= now).Select(j => j.Clone()).ToList();
    }

    public void Ran(string id, DateTimeOffset now, string result, bool missed)
    {
        lock (_lock)
        {
            if (_jobs.FindIndex(j => j.Id == id) is not (>= 0 and var at))
                return;
            Job job = _jobs[at].Clone();
            job.LastRun = missed ? job.LastRun : now;
            job.LastResult = result;
            job.Next = job.When == "once" ? null : NextRun(job, now.AddSeconds(1));
            List<Job> kept = _jobs.ToList();
            kept[at] = job;
            // A once that ran goes after a week
            var done = kept.Where(j => j.When == "once" && j.Next == null && (j.LastRun ?? j.Created) < now.AddDays(-7)).ToList();
            _store.Db.Write((c, t) =>
            {
                Write(c, t, job);
                foreach (Job old in done)
                    PanelDb.Execute(c, t, "DELETE FROM jobs WHERE id = @id", ("@id", old.Id));
            });
            kept.RemoveAll(done.Contains);
            _jobs = kept;
        }
    }

    // When it runs next, from "after" on, in the panel's own time zone
    public static DateTimeOffset? NextRun(Job job, DateTimeOffset after)
    {
        switch (job.When)
        {
            case "once":
                return job.At is { } at && at > after.AddMinutes(-1) ? at : null;
            case "every":
                if (job.Every <= 0)
                    return null;
                return job.LastRun is { } last && last.AddMinutes(job.Every) > after ? last.AddMinutes(job.Every) : after.AddMinutes(job.Every);
            case "daily":
                if (!TimeOnly.TryParseExact(job.Time, "HH:mm", out TimeOnly time))
                    return null;
                DateTime local = after.ToLocalTime().DateTime;
                for (int day = 0; day <= 7; day++)
                {
                    DateTime candidate = local.Date.AddDays(day).Add(time.ToTimeSpan());
                    if (candidate > local && (job.Days.Count == 0 || job.Days.Contains(candidate.DayOfWeek)))
                        return new DateTimeOffset(candidate, TimeZoneInfo.Local.GetUtcOffset(candidate));
                }
                return null;
            default:
                return null;
        }
    }

    // Monday first, as the Tasks page ticks them; each name is in the lang files by hand (it reaches T through a variable)
    public static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

    // When it runs, in the request's language (the audit keeps English): "Every day at 04:00", "Mon, Wed at 20:00",
    // "Every 30 min", "2026-11-13 21:00"
    public static string Schedule(Job job) => job.When switch
    {
        "every" => job.Every >= 60 && job.Every % 60 == 0 ? F("Every {0} h", job.Every / 60) : F("Every {0} min", job.Every),
        "daily" => job.Days.Count is 0 or 7 ? F("Every day at {0}", job.Time)
            : F("{0} at {1}", string.Join(", ", job.Days.OrderBy(d => ((int)d + 6) % 7).Select(d => T(DayNames[((int)d + 6) % 7]))), job.Time),
        _ => job.At is { } at ? Date(at, seconds: false) : T("Once")
    };
}

// Runs one task on its servers, for the Tasks page (Run now) and the schedule alike
public sealed class TaskRunner
{
    private readonly CommandService _commands;
    private readonly AgentRegistry _registry;
    private readonly PanelStore _store;

    public TaskRunner(CommandService commands, AgentRegistry registry, PanelStore store)
    {
        _commands = commands;
        _registry = registry;
        _store = store;
    }

    public sealed record ServerResult(string Server, bool Ok, bool Skipped, string Message);

    // signIn: the Tasks page's proof of a fresh sign-in, or a scheduled run's (StepUp.Proof.ForTask); console lines need one
    public async Task<List<ServerResult>> RunAsync(PanelUser user, TaskKinds.Kind kind, Dictionary<string, string> fields, IEnumerable<string> servers, bool onlyWithPlayers, StepUp.Proof? signIn)
    {
        var results = new List<ServerResult>();
        // Checked again on every run: a task saved before a check was added, or from a restored backup
        if (TaskKinds.Problem(kind, fields) is string problem)
            return servers.Distinct(StringComparer.OrdinalIgnoreCase).Select(server => new ServerResult(server, false, false, problem)).ToList();
        var args = TaskKinds.Args(kind, fields);
        foreach (string server in servers.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ServerView? view = _registry.Find(server);
            if (onlyWithPlayers && (view?.Online != true || (view.Status?.Players ?? 0) == 0))
            {
                results.Add(new(server, true, true, "Skipped. Nobody on."));
                continue;
            }
            CommandResult result = await _commands.RunAsync(user, server, kind.Command, new Dictionary<string, string>(args), signIn);
            results.Add(new(server, result.Ok, false, result.Message));
        }
        return results;
    }

    // A job's servers: the ones it names, or (empty) every server its maker can use
    public List<string> ServersOf(Jobs.Job job, PanelUser user) => job.Servers.Count > 0
        ? job.Servers
        : _store.Current.Servers.Where(s => user.CanUse(s.Name)).Select(s => s.Name).ToList();

    // A last run as a status, as job dashboards show it: Done (every server), "1 of 2 done" (some skipped or failed),
    // Failed (none), Missed (the panel wasn't running); Summary's full text goes on hover
    public static (string Css, string Label) Outcome(string result)
    {
        if (result.StartsWith("Missed"))
            return ("bad", "Missed");
        var m = System.Text.RegularExpressions.Regex.Match(result, @"^(\d+) of (\d+) done");
        if (!m.Success)
            return ("off", result);
        int ok = int.Parse(m.Groups[1].Value), all = int.Parse(m.Groups[2].Value);
        return ok == all ? ("ok", "Done") : ok == 0 ? ("bad", "Failed") : ("warn", $"{ok} of {all} done");
    }

    public static string Summary(List<ServerResult> results)
    {
        int ok = results.Count(r => r.Ok && !r.Skipped), skipped = results.Count(r => r.Skipped);
        var failed = results.Where(r => !r.Ok).ToList();
        string text = $"{ok} of {results.Count} done";
        if (skipped > 0) text += $", {skipped} skipped (nobody on)";
        if (failed.Count > 0) text += ". " + string.Join(" ", failed.Select(f => $"{f.Server} failed. {f.Message}"));
        return text.Length > 400 ? text[..397] + "..." : text;
    }
}

// The schedule's clock: every 15 seconds, runs what's due as the person who made it. A run missed by more than 10 minutes
// (the panel was off) is skipped, not run late, and says so.
public sealed class JobClock : BackgroundService
{
    private readonly Jobs _jobs;
    private readonly TaskRunner _runner;
    private readonly PanelStore _store;
    private readonly ILogger<JobClock> _logger;

    public JobClock(Jobs jobs, TaskRunner runner, PanelStore store, ILogger<JobClock> logger)
    {
        _jobs = jobs;
        _runner = runner;
        _store = store;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stop))
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            foreach (Jobs.Job job in _jobs.Due(now))
            {
                try
                {
                    if (job.Next < now.AddMinutes(-10))
                    {
                        _jobs.Ran(job.Id, now, $"Missed at {job.Next?.ToLocalTime():d MMM HH:mm}: the panel wasn't running.", missed: true);
                        continue;
                    }
                    if (TaskKinds.Find(job.Kind) is not { } kind)
                    {
                        _jobs.Ran(job.Id, now, "This kind of task isn't offered any more.", missed: true);
                        continue;
                    }
                    // Their rights as they are now: each server's flags, and for a console line still a panel admin there
                    PanelUser user = PanelUser.ForTask(job.BySteamId, job.ByName, _store);
                    var results = await _runner.RunAsync(user, kind, job.Fields, _runner.ServersOf(job, user), job.OnlyWithPlayers, StepUp.Proof.ForTask(user));
                    _jobs.Ran(job.Id, now, TaskRunner.Summary(results), missed: false);
                }
                catch (Exception error)
                {
                    _logger.LogWarning(error, "Scheduled task {Id} failed", job.Id);
                    _jobs.Ran(job.Id, now, "It failed. See the panel's log.", missed: false);
                }
            }
        }
    }
}
