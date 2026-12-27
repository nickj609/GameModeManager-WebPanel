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

    // Whether someone's flags on a server let them do this there: what Tasks offers them, as the server refuses the rest. For
    // a setting or an action, any one of the server's. Each run is checked again (CommandService)
    public static bool Allowed(string id, Access access, StatusSnapshot? status)
    {
        StatusSnapshot s = status ?? new();
        IEnumerable<string> flags = id switch
        {
            "setting" => s.Settings.Select(x => x.Flag).Concat(s.ValueSettings.Select(x => x.Flag)).DefaultIfEmpty(Flags.Cvar),
            "action" => s.Actions.Select(x => x.Flag).DefaultIfEmpty(Flags.Cvar),
            _ => new[] { CommandFlags.For(Find(id == "sayall" ? "say" : id)?.Command ?? "", s, new()) }
        };
        return flags.Any(access.Has);
    }

    // Whether there's anything on Tasks for them there: the page and its links are only for those
    public static bool AnyAllowed(Access access, StatusSnapshot? status) => Menu.Any(kind => Allowed(kind.Id, access, status));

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
        string[] onOff = { "true", "false" };
        return new (string Key, IEnumerable<string> Values)[]
        {
            ("maps", onOff), ("modes", onOff), ("modeVote", new[] { "random", "vote" }), ("interval", r.IntervalChoices.Select(n => n.ToString())),
            ("countSkipped", onOff), ("rtv", onOff), ("whenEmpty", onOff), ("emptyMinutes", r.EmptyChoices.Select(n => n.ToString()))
        }.Select(row => (row.Key, RotationLabel(row.Key), row.Values.Select(v => (v, RotationValue(row.Key, v))).ToList())).ToList();
    }

    private static string RotationLabel(string key) => key switch
    {
        "maps" => T("Map rotation"), "modes" => T("Mode rotation"), "modeVote" => T("Mode change"), "interval" => T("Change mode every"),
        "countSkipped" => T("Count skipped maps"), "rtv" => T("RTV / Nominate"), "whenEmpty" => T("Rotate when empty"),
        "emptyMinutes" => T("Empty server wait"), _ => key
    };

    private static string RotationValue(string key, string value) => (key, value) switch
    {
        ("modeVote", "random") => T("Random mode"),
        ("modeVote", "vote") => T("Vote on modes"),
        ("interval", _) when long.TryParse(value, out long maps) => N(maps, "{0} map", "{0} maps"),
        ("emptyMinutes", _) when long.TryParse(value, out long minutes) => N(minutes, "{0} minute", "{0} minutes"),
        (_, "true") => T("On"),
        (_, "false") => T("Off"),
        _ => value
    };

    // "Map rotation set to On", from the "maps|true" a task keeps, so each reader sees it in their own language
    private static string RotationText(string rotation) =>
        rotation.Split('|', 2) is [var key, var value] ? F("{0} set to {1}", RotationLabel(key), RotationValue(key, value)) : rotation;

    // A value setting and its choice by GameModeManager's own names; a task an older panel saved has them as one text
    private static string PickText(Dictionary<string, string> fields) => fields.TryGetValue("pickOf", out string? of) && fields.TryGetValue("pickTo", out string? to)
        ? F("{0} set to {1}", of, to) : fields.GetValueOrDefault("pickLabel") ?? fields.GetValueOrDefault("pick") ?? "";

    // What's wrong with the fields before anything is sent (each server checks the rest)
    public static string? Problem(Kind kind, Dictionary<string, string> fields)
    {
        foreach (string field in kind.Fields)
            if (string.IsNullOrWhiteSpace(fields.GetValueOrDefault(field)))
                return field switch
                {
                    "text" => T("Write the message."), "line" => T("Type a command."), "mode" => T("Choose a mode."), "map" => T("Choose a map."),
                    "action" => T("Choose an action."), _ => T("Choose a setting and its value.")
                };
        // Sent as a console say: GameModeManager checks a console line only for passwords, so the panel keeps it one chat
        // line (no quotes, semicolons, backslashes or control characters, as its CleanText)
        if (kind.Id == "say" && CommandCatalog.TextProblem(fields["text"], CommandCatalog.MaxMessage, "The message", allowEmpty: false) is string bad)
            return bad;
        if (kind.Id == "setting" && fields.GetValueOrDefault("on") is not ("true" or "false"))
            return T("Choose on or off.");
        return null;
    }

    // A console line other than a chat line: it needs a Steam sign-in from the last hour, and only panel admins schedule one
    public static bool IsConsole(Kind kind, Dictionary<string, string> fields) =>
        kind.Command == "console" && !CommandCatalog.IsChatLine(Args(kind, fields).GetValueOrDefault("line") ?? "");

    // The task list's second column, beside what kind of task it is: what it sets
    public static string Value(Kind kind, Dictionary<string, string> fields) => kind.Id switch
    {
        "mode" or "nextmode" => fields.GetValueOrDefault("modeLabel") ?? fields.GetValueOrDefault("mode") ?? "",
        "map" => fields.GetValueOrDefault("map") ?? "",
        "setting" => Lang.F(fields.GetValueOrDefault("on") == "true" ? "{0} on" : "{0} off", fields.GetValueOrDefault("settingLabel") ?? fields.GetValueOrDefault("setting")),
        "action" => fields.GetValueOrDefault("actionLabel") ?? fields.GetValueOrDefault("action") ?? "",
        "say" => $"\"{fields.GetValueOrDefault("text")}\"",
        "console" => fields.GetValueOrDefault("line") ?? "",
        "value" => PickText(fields),
        "rotation" => RotationText(fields.GetValueOrDefault("rotation") ?? "") + (fields.GetValueOrDefault("save") == "true" ? " " + Lang.T("(saved in GameModeManager.json)") : ""),
        _ => ""
    };

    // "Change mode: Casual" for the audit log, which is in English in every language (Data/AuditText.cs)
    public static string Describe(Kind kind, Dictionary<string, string> fields) => kind.Id switch
    {
        "mode" or "nextmode" => $"{kind.Label}: {fields.GetValueOrDefault("modeLabel") ?? fields.GetValueOrDefault("mode")}",
        "map" => $"{kind.Label}: {fields.GetValueOrDefault("map")}",
        "setting" => $"{fields.GetValueOrDefault("settingLabel") ?? fields.GetValueOrDefault("setting")} {(fields.GetValueOrDefault("on") == "true" ? "on" : "off")}",
        "action" => $"{kind.Label}: {fields.GetValueOrDefault("actionLabel") ?? fields.GetValueOrDefault("action")}",
        "say" => $"Chat: \"{fields.GetValueOrDefault("text")}\"",
        "console" => $"Console: {fields.GetValueOrDefault("line")}",
        "value" => English(() => PickText(fields)) is { Length: > 0 } picked ? picked : kind.Label,
        "rotation" => $"{English(() => RotationText(fields.GetValueOrDefault("rotation") ?? ""))}{(fields.GetValueOrDefault("save") == "true" ? " (saved in GameModeManager.json)" : "")}",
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

    // The most tasks one person keeps, those that ran once included: the panel looks at every one of them each few
    // seconds, and a repeating one runs for ever. False: they have that many
    internal const int MostPerPerson = 100;

    public bool Add(Job job)
    {
        lock (_lock)
        {
            if (_jobs.Count(j => j.BySteamId == job.BySteamId) >= MostPerPerson)
                return false;
            job.Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
            job.Created = DateTimeOffset.UtcNow;
            job.Next = NextRun(job, DateTimeOffset.UtcNow);
            _store.Db.Write((c, t) => Write(c, t, job));
            _jobs.Add(job);
            return true;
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

    // The panel's time zone changed (Site settings): each daily task's next run, by the new zone. A one-off keeps its moment
    public void Reschedule()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            var moved = new List<(int At, Job Job)>();
            for (int i = 0; i < _jobs.Count; i++)
                if (_jobs[i] is { When: "daily", Paused: false } daily && NextRun(daily, now) is var next && next != daily.Next)
                {
                    Job job = daily.Clone();
                    job.Next = next;
                    moved.Add((i, job));
                }
            if (moved.Count == 0)
                return;
            _store.Db.Write((c, t) =>
            {
                foreach (var (_, job) in moved)
                    Write(c, t, job);
            });
            foreach (var (at, job) in moved)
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
            // A once goes a week after it ran, or after the panel said it was missed: a panel off for longer says so too
            var done = kept.Where(j => j.When == "once" && j.Next == null && (j.LastRun ?? TaskResult.Read(j.LastResult).Noted ?? j.At ?? j.Created) < now.AddDays(-7)).ToList();
            // It ran, whether or not that can be written down (a full disk): still due, it would run again every 15 seconds
            try
            {
                _store.Db.Write((c, t) =>
                {
                    Write(c, t, job);
                    foreach (Job old in done)
                        PanelDb.Execute(c, t, "DELETE FROM jobs WHERE id = @id", ("@id", old.Id));
                });
            }
            finally
            {
                kept.RemoveAll(done.Contains);
                _jobs = kept;
            }
        }
    }

    // When it runs next, from "after" on, in the panel's own time zone (PanelTime): a daily task's 04:00 is 04:00 there,
    // through clock changes
    public static DateTimeOffset? NextRun(Job job, DateTimeOffset after) => NextRun(job, after, PanelTime.Zone);

    public static DateTimeOffset? NextRun(Job job, DateTimeOffset after, TimeZoneInfo zone)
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
                DateTime local = TimeZoneInfo.ConvertTime(after, zone).DateTime;
                for (int day = 0; day <= 8; day++)
                {
                    DateTime candidate = local.Date.AddDays(day).Add(time.ToTimeSpan());
                    if (candidate > local && (job.Days.Count == 0 || job.Days.Contains(candidate.DayOfWeek))
                        && PanelTime.FromLocal(candidate, zone) is var runs && runs > after)
                        return runs;
                }
                return null;
            default:
                return null;
        }
    }

    // Monday first, as the Tasks page ticks them; each name is in the lang files by hand (it reaches T through a variable)
    public static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

    // When it runs, in the request's language (the audit keeps English): "Every day at 04:00", "Mon, Wed at 20:00",
    // "Every 30 min", "Nov 13, 21:00"
    public static string Schedule(Job job) => job.When switch
    {
        "every" => job.Every >= 60 && job.Every % 60 == 0 ? F("Every {0} h", job.Every / 60) : F("Every {0} min", job.Every),
        "daily" => job.Days.Count is 0 or 7 ? F("Every day at {0}", job.Time)
            : F("{0} at {1}", string.Join(", ", job.Days.OrderBy(d => ((int)d + 6) % 7).Select(d => T(DayNames[((int)d + 6) % 7]))), job.Time),
        _ => job.At is { } at ? Short(at) : T("Once")
    };

    // A moment on the panel's clock as every list writes dates (Format.Short): "Nov 13, 21:00", the year only when it isn't this one
    public static string Short(DateTimeOffset at) =>
        GmmPanel.Pages.Format.Short(PanelTime.Local(at).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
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
        bool counted = false;   // One of their 30 commands a minute, however many servers it's for
        foreach (string server in servers.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ServerView? view = _registry.Find(server);
            if (onlyWithPlayers && (view?.Online != true || (view.Status?.Players ?? 0) == 0))
            {
                results.Add(new(server, true, true, T("Skipped. Nobody on.")));
                continue;
            }
            CommandResult result = await _commands.RunAsync(user, server, kind.Command, new Dictionary<string, string>(args), signIn, counted: !counted);
            counted |= result.Ok || result.Message != CommandService.TooMany;
            results.Add(new(server, result.Ok, false, result.Message));
        }
        return results;
    }

    // A job's servers: the ones it names, or (empty) every server its maker can use
    public List<string> ServersOf(Jobs.Job job, PanelUser user) => job.Servers.Count > 0
        ? job.Servers
        : _store.Current.Servers.Where(s => user.CanUse(s.Name)).Select(s => s.Name).ToList();

    // Whether each of a job's servers that's still on the panel is connected and has said how it is
    public bool AllBack(Jobs.Job job)
    {
        var known = _store.Current.Servers.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ServersOf(job, PanelUser.ForTask(job.BySteamId, job.ByName, _store)).Where(known.Contains)
            .All(server => _registry.Find(server) is { Online: true, Status: not null });
    }
}

// What a task's last run did (jobs.last_result): a key and its numbers as JSON, worded in the viewer's language when shown, so
// a run at night reads in each person's own language and nothing parses English. Each server that failed keeps its name and
// the message it gave (a server's own words, translated when the panel has them). A result an older panel stored as an
// English sentence still reads: see Read.
public sealed class TaskResult
{
    public const string Ran = "ran", Missed = "missed", Gone = "gone", Failed = "failed", TimedOut = "timedout";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault };
    private const int MaxFailures = 10, MaxMessage = 200;

    public string Key { get; set; } = Ran;
    public int Ok { get; set; }                                    // Ran: the servers it worked on, of All; Skipped had nobody on
    public int All { get; set; }
    public int Skipped { get; set; }
    public List<Failure> Failures { get; set; } = new();
    public DateTimeOffset? Due { get; set; }                       // Missed: when it was due
    public DateTimeOffset? Noted { get; set; }                     // Missed: when the panel was back and said so
    public string? Text { get; set; }                              // An older panel's sentence, shown as it is

    public sealed record Failure(string Server, string Message);

    // Missed runs keep the last time it really ran
    [System.Text.Json.Serialization.JsonIgnore] public bool IsMissed => Key is Missed or Gone;

    public static TaskResult Of(string key) => new() { Key = key };

    public static TaskResult MissedAt(DateTimeOffset due, DateTimeOffset? noted = null) => new() { Key = Missed, Due = due, Noted = noted };

    public static TaskResult From(List<TaskRunner.ServerResult> results) => new()
    {
        Ok = results.Count(r => r.Ok && !r.Skipped), All = results.Count, Skipped = results.Count(r => r.Skipped),
        Failures = results.Where(r => !r.Ok).Take(MaxFailures)
            .Select(r => new Failure(r.Server, r.Message.Length > MaxMessage ? r.Message[..(MaxMessage - 3)] + "..." : r.Message)).ToList()
    };

    public string ToStored() => JsonSerializer.Serialize(this, Json);

    // A stored result: JSON, or what an older panel wrote ("2 of 3 done, ...", "Missed at ...", "It failed ..."): its counts are
    // read once from that sentence, so its status still shows, and the sentence itself stays its hover text
    public static TaskResult Read(string? stored)
    {
        if (string.IsNullOrEmpty(stored))
            return new TaskResult { Key = "" };
        if (stored.StartsWith('{'))
        {
            try
            {
                return JsonSerializer.Deserialize<TaskResult>(stored, Json) ?? new TaskResult { Key = "" };
            }
            catch (JsonException)
            {
            }
        }
        var old = System.Text.RegularExpressions.Regex.Match(stored, @"^(\d+) of (\d+) done");
        return stored.StartsWith("Missed", StringComparison.Ordinal) ? new TaskResult { Key = Missed, Text = stored }
            : old.Success ? new TaskResult { Ok = int.Parse(old.Groups[1].Value), All = int.Parse(old.Groups[2].Value), Text = stored }
            : new TaskResult { Key = Failed, Text = stored };
    }

    // As job dashboards show a last run: Done (every server), "1 of 2 done" (some skipped or failed), "Nobody on" (all
    // skipped, as asked), Failed (none), Missed (the panel wasn't running). Css is the status colour; Describe's full text
    // goes on hover
    public (string Css, string Label) Status() => Key switch
    {
        "" => ("off", T("Scheduled")),
        Missed => ("bad", T("Missed")),
        Ran when Ok == All => ("ok", T("Done")),
        Ran when Ok > 0 => ("warn", F("{0} of {1} done", Ok, All)),
        Ran when Skipped == All => ("off", T("Nobody on")),
        _ => ("bad", T("Failed"))
    };

    public string Describe()
    {
        if (Text != null)
            return Text;
        string text = Key switch
        {
            Missed => F("Missed {0}. The panel wasn't running.", Due is { } due ? Jobs.Short(due) : ""),
            Gone => T("This kind of task isn't offered any more."),
            TimedOut => T("It didn't finish in time. See the panel's log."),
            Failed => T("It failed. See the panel's log."),
            _ => F("{0} of {1} done.", Ok, All)
                + (Skipped > 0 ? " " + N(Skipped, "{0} server skipped, nobody on.", "{0} servers skipped, nobody on.") : "")
                + string.Concat(Failures.Select(f => " " + F("{0} failed.", ServerNames.Label(f.Server)) + " " + T(f.Message)))
        };
        return text.Length > 400 ? text[..397] + "..." : text;
    }
}

// The schedule's clock: every 15 seconds, runs what's due as the person who made it. A run missed by more than 10 minutes
// (the panel was off) is skipped, not run late, and says so. One due as the panel starts waits for its servers to be back,
// up to Settling. The jobs due at once run side by side, each given Deadline, and
// the clock doesn't wait for them: one on a hung server holds up neither those due with it nor the ones due after. Nothing a
// run throws (a busy database, a bug) stops it.
// The hall of fame's seasons (Seasons) tick beside it, on the same clock.
public sealed class JobClock : BackgroundService
{
    public static readonly TimeSpan Deadline = TimeSpan.FromMinutes(3);
    // After an outage a game server waits up to 72 seconds before it tries the panel again
    private static readonly TimeSpan Settling = TimeSpan.FromMinutes(2), TooLate = TimeSpan.FromMinutes(10);
    private long? _started;
    private readonly Jobs _jobs;
    private readonly TaskRunner _runner;
    private readonly PanelStore _store;
    private readonly ILogger<JobClock> _logger;
    private readonly Seasons? _seasons;
    private readonly TimeProvider _time;
    private readonly HashSet<string> _running = new();   // Jobs running now, past their deadline too: not started again until they end

    public JobClock(Jobs jobs, TaskRunner runner, PanelStore store, ILogger<JobClock> logger, Seasons? seasons = null, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _seasons = seasons;
        _jobs = jobs;
        _runner = runner;
        _store = store;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        _started = _time.GetTimestamp();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), _time);
        var ticks = new List<Task>();   // Those with something still running
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                DateTimeOffset now = _time.GetUtcNow();
                ticks.RemoveAll(tick => tick.IsCompleted);
                ticks.Add(CheckedAsync(() => TickAsync(now, stop), stop));
                if (_seasons != null)
                    ticks.Add(CheckedAsync(() => _seasons.TickAsync(now, stop), stop));   // One at a time: it sees to that itself
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        await Task.WhenAll(ticks);   // The panel stops: each run cut short says so in its task
    }

    private async Task CheckedAsync(Func<Task> tick, CancellationToken stop)
    {
        try
        {
            await tick();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "The task schedule couldn't be checked");
        }
    }

    // The jobs due now, side by side; back once each has ended or had its deadline
    internal async Task TickAsync(DateTimeOffset now, CancellationToken stop)
    {
        List<Jobs.Job> due;
        lock (_running)
            due = _jobs.Due(now).Where(job => !_running.Contains(job.Id)).ToList();
        if (_started is { } start && _time.GetElapsedTime(start) < Settling)
            due.RemoveAll(job => !Missed(job, now) && !_runner.AllBack(job));
        await Task.WhenAll(due.Select(job => RunAsync(job, now, stop)));
    }

    // Too late to run. Soon after a start, by when the panel started: a job that waited for its servers since then isn't later
    // for it
    private bool Missed(Jobs.Job job, DateTimeOffset now)
    {
        TimeSpan up = _started is { } start ? _time.GetElapsedTime(start) : TimeSpan.MaxValue;
        return job.Next < now - TooLate - (up < Settling + TimeSpan.FromMinutes(1) ? up : TimeSpan.Zero);
    }

    private async Task RunAsync(Jobs.Job job, DateTimeOffset now, CancellationToken stop)
    {
        lock (_running)
            _running.Add(job.Id);
        Task<TaskResult> run = Task.Run(() => OutcomeAsync(job, now));
        bool ended = await Task.WhenAny(run, Task.Delay(Deadline, _time, stop)) == run;
        TaskResult result = ended ? await run : TaskResult.Of(TaskResult.TimedOut);
        try
        {
            _jobs.Ran(job.Id, now, result.ToStored(), missed: result.IsMissed);
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "Scheduled task {Id} ran, but its result couldn't be saved", job.Id);
        }
        // One past its deadline is let go only once it ends, so it never runs twice at once
        if (ended)
            Done(job.Id);
        else
            _ = run.ContinueWith(_ => Done(job.Id), TaskScheduler.Default);
    }

    private void Done(string id)
    {
        lock (_running)
            _running.Remove(id);
    }

    // What one run did; never throws
    private async Task<TaskResult> OutcomeAsync(Jobs.Job job, DateTimeOffset now)
    {
        try
        {
            if (Missed(job, now))
                return TaskResult.MissedAt(job.Next!.Value, now);
            if (TaskKinds.Find(job.Kind) is not { } kind)
                return TaskResult.Of(TaskResult.Gone);
            // Their rights as they are now: each server's flags, and for a console line still a panel admin there
            PanelUser user = PanelUser.ForTask(job.BySteamId, job.ByName, _store);
            var results = await _runner.RunAsync(user, kind, job.Fields, _runner.ServersOf(job, user), job.OnlyWithPlayers, StepUp.Proof.ForTask(user));
            return TaskResult.From(results);
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "Scheduled task {Id} failed", job.Id);
            return TaskResult.Of(TaskResult.Failed);
        }
    }
}
