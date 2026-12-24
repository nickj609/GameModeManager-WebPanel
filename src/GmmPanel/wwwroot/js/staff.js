// The staff pages' scripts, beside panel.js: _Layout loads this only for a staff member or a panel admin, so visitors and
// players never download it. It runs after panel.js (both deferred) and uses its helpers through window.GmmText (t, tn)
// and window.GmmPanel (toast, copyText). Every text it shows is listed in Data/ScriptTexts.cs, as panel.js's are.
//  1. The console: history with the arrow keys, the log kept scrolled to the bottom, each command's time, Copy and Clear.
//  2. Site settings: the Appearance preview, the colour pickers, the sliders' values, Pages' icons, a missing map's picture.
//  3. Tasks: the dropdown that takes several servers.
//  4. A report or appeal's Answer pop-up, and the player page's Act pop-up.
//  5. The rule picker: a rule's punishment fills Act and Moderate's ban forms.
//  6. Moderate's lists: the bulk bar.
(function () {
    "use strict";

    var t = window.GmmText.t, tn = window.GmmText.tn, toast = window.GmmPanel.toast, copyText = window.GmmPanel.copyText;

    // ---------- 1. Console ----------

    var history = [];
    var historyAt = -1;

    document.addEventListener("keydown", function (event) {
        var input = event.target;
        if (!input.closest || !input.closest(".con-form") || history.length === 0) return;
        if (event.key === "ArrowUp") {
            historyAt = historyAt < 0 ? history.length - 1 : Math.max(0, historyAt - 1);
        } else if (event.key === "ArrowDown") {
            historyAt = historyAt < 0 ? -1 : historyAt + 1;
            if (historyAt >= history.length) historyAt = -1;
        } else {
            return;
        }
        event.preventDefault();
        input.value = historyAt < 0 ? "" : history[historyAt];
    });

    document.addEventListener("htmx:beforeRequest", function (event) {
        var form = event.detail.elt;
        if (!form.classList || !form.classList.contains("con-form")) return;
        var line = form.querySelector("input").value.trim();
        if (!line) { event.preventDefault(); return; }
        if (history[history.length - 1] !== line) history.push(line);
        if (history.length > 50) history.shift();
        historyAt = -1;
    });

    document.addEventListener("htmx:afterRequest", function (event) {
        var form = event.detail.elt;
        if (!form.classList || !form.classList.contains("con-form")) return;
        var input = form.querySelector("input");
        input.value = "";
        window.setTimeout(function () { input.focus(); }, 0);
        var log = document.querySelector(".con-log");
        if (log) log.scrollTop = log.scrollHeight;
    });

    // Each command's time, in the viewer's own time zone (the server sends it as a moment, data-at)
    function consoleTimes(root) {
        Array.prototype.forEach.call((root || document).querySelectorAll(".con-time[data-at]:empty"), function (span) {
            var at = new Date(Number(span.getAttribute("data-at")));
            if (!isNaN(at)) span.textContent = ("0" + at.getHours()).slice(-2) + ":" + ("0" + at.getMinutes()).slice(-2);
        });
    }
    consoleTimes();
    document.addEventListener("htmx:afterSwap", function (event) { consoleTimes(event.detail.target); });

    // The header's Copy (the whole log to the clipboard) and Clear (this screen only: the server keeps nothing to clear)
    document.addEventListener("click", function (event) {
        var copy = event.target.closest && event.target.closest("[data-con-copy]");
        var clear = event.target.closest && event.target.closest("[data-con-clear]");
        var log = document.getElementById((copy || clear || {}).getAttribute ? (copy || clear).getAttribute(copy ? "data-con-copy" : "data-con-clear") : "");
        if (!log) return;
        if (clear) {
            log.textContent = "";
            var input = log.parentNode.querySelector(".con-field input");
            if (input && !input.disabled) input.focus();
            toast(t("Cleared."), true);
            return;
        }
        var text = (log.innerText || "").trim();
        if (!text) { toast(t("Nothing to copy."), false); return; }
        copyText(text);
    });

    // ---------- 2. Site settings ----------

    // Site settings, Appearance: the header's logo size and the title font show as they're picked, and the page's surface (dark theme)
    (function () {
        var pick = document.querySelector('select[name="pattern"]');
        var form = pick && pick.form;
        if (!form) return;
        function picked(name) { return /^#[0-9a-fA-F]{6}$/.test(form.elements[name].value) ? form.elements[name].value : ""; }
        function colour(name) { return picked(name) || form.elements[name].placeholder; }
        function show() {
            var dark = document.documentElement.dataset.theme !== "light";
            // The header itself: its logo at the size picked, and the titles in the font picked (only on this page until saved)
            var root = document.documentElement.style;
            if (form.elements.logoHeight) root.setProperty("--logo-h", form.elements.logoHeight.value + "px");
            if (form.elements.font) {
                var barlow = '"Barlow", "Segoe UI", system-ui, sans-serif', device = 'system-ui, "Segoe UI", Roboto, sans-serif';
                var fonts = {
                    condensed: [barlow, '"Barlow Condensed", "Barlow", "Segoe UI", sans-serif'],
                    barlow: [barlow, barlow],
                    system: [device, device],
                    rounded: [barlow, 'ui-rounded, "SF Pro Rounded", "Nunito", "Barlow", system-ui, sans-serif']
                }[form.elements.font.value] || [barlow, '"Barlow Condensed", "Barlow", "Segoe UI", sans-serif'];
                root.setProperty("--font", fonts[0]);
                root.setProperty("--font-title", fonts[1]);
            }
            if (dark) {
                // Either one left empty follows the other
                document.documentElement.style.setProperty("--page-solid", colour("surface"));
            } else {
                document.documentElement.style.removeProperty("--page-solid");
            }
        }
        // After the colour picker has filled in its code
        ["input", "change"].forEach(function (name) { form.addEventListener(name, function () { setTimeout(show, 0); }); });
        document.addEventListener("gmm-theme", show);
        show();
    })();

    // Appearance's colour pickers fill the text box next to them (empty text = the default colour)
    document.querySelectorAll("[data-colour-for]").forEach(function (picker) {
        var text = picker.form && picker.form.elements[picker.dataset.colourFor];
        if (!text) return;
        picker.addEventListener("input", function () { text.value = picker.value; });
        text.addEventListener("input", function () { if (/^#[0-9a-fA-F]{6}$/.test(text.value)) picker.value = text.value; });
    });

    // Site settings' own fields (Skins' map filter stays in panel.js)
    (function () {
        // A slider that shows its value beside it, as a percentage unless it names another unit (Site settings: Appearance)
        document.querySelectorAll("input[type='range'][data-percent]").forEach(function (range) {
            var out = document.getElementById(range.dataset.percent);
            if (out) range.addEventListener("input", function () { out.textContent = range.value + (range.dataset.unit != null ? range.dataset.unit : "%"); });
        });
        // An icon for the line being written (Site settings, Pages): "[heart] " at its start, after "## "; another one replaces it
        document.querySelectorAll("[data-insert-icon]").forEach(function (button) {
            button.addEventListener("click", function () {
                var box = document.getElementById(button.dataset.into), at = box.selectionStart;
                var start = box.value.lastIndexOf("\n", at - 1) + 1, end = box.value.indexOf("\n", at);
                if (at === 0) start = 0;
                if (end < 0) end = box.value.length;
                var parts = /^(#+\s*|[-*]\s+)?(?:\[[a-z]+\](?!\()\s*)?(.*)$/.exec(box.value.slice(start, end));
                box.setRangeText((parts[1] || "") + "[" + button.dataset.insertIcon + "] " + parts[2], start, end, "end");
                box.focus();
            });
        });
        document.querySelectorAll("[data-fill-map]").forEach(function (chip) {
            chip.addEventListener("click", function () {
                var box = document.querySelector("input[name='map']");
                if (box) { box.value = chip.dataset.fillMap; box.focus(); }
                var file = box && box.form ? box.form.querySelector("input[type='file']") : null;
                if (file) file.click();   // An empty tile: straight on to picking its picture
            });
        });
    })();

    // ---------- 3. A dropdown that takes several (Tasks' servers): the field says which, and "All" ticks or clears them ----------
    function multiPick(pick) {
        var boxes = Array.prototype.slice.call(pick.querySelectorAll("input[name]"));
        var on = boxes.filter(function (box) { return box.checked; });
        var all = pick.querySelector("[data-check-all]");
        if (all) {
            all.checked = on.length === boxes.length;
            all.indeterminate = on.length > 0 && on.length < boxes.length;
        }
        // Up to two by name, else how many
        var text = pick.querySelector("[data-picked]");
        text.textContent = on.length === 0 ? text.dataset.none
            : on.length <= 2 ? on.map(function (box) { return box.dataset.name; }).join(", ")
            : on.length === boxes.length ? text.dataset.all : tn(boxes.length, "{0} of {1} server", "{0} of {1} servers").replace("{0}", on.length).replace("{1}", boxes.length);
    }
    document.addEventListener("change", function (event) {
        var pick = event.target.closest("[data-multi-pick]");
        if (!pick) return;
        if (event.target.matches("[data-check-all]"))
            pick.querySelectorAll("input[name]").forEach(function (box) { box.checked = event.target.checked; });
        multiPick(pick);
    });
    // Firefox and the Back button bring the ticks back without a change
    window.addEventListener("pageshow", function () { document.querySelectorAll("[data-multi-pick]").forEach(multiPick); });
    document.addEventListener("click", function (event) {
        document.querySelectorAll("[data-multi-pick][open]").forEach(function (pick) { if (!pick.contains(event.target)) pick.open = false; });
    });
    document.addEventListener("keydown", function (event) {
        var pick = event.key === "Escape" ? document.querySelector("[data-multi-pick][open]") : null;
        if (!pick) return;
        pick.open = false;
        pick.querySelector("summary").focus();
    });

    // ---------- 4. Pop-ups ----------
    // A report or appeal's Answer pop-up, on its page or in Moderate's side panel: opening one nobody has claimed claims it
    // (other staff see "Claimed by"), closing it without sending lets go. Sending reloads the page or the panel, so nothing
    // is let go then. One claimed with Claim has no data-claim: the pop-up leaves that claim alone
    document.addEventListener("click", function (event) {
        var opener = event.target.closest && event.target.closest("[data-dlg][data-claim]");
        var dialog = opener && document.getElementById(opener.dataset.dlg);
        if (!dialog || !window.htmx) return;
        var url = opener.dataset.claim;
        var claim = function (on) { window.htmx.ajax("POST", url, { target: "#toasts", swap: "beforeend", values: { claim: on, quiet: true } }); };
        dialog.dataset.sent = "";
        claim(true);
        if (dialog.dataset.claimBound) return;
        dialog.dataset.claimBound = "1";
        dialog.querySelector("form.act-form").addEventListener("htmx:beforeRequest", function () { dialog.dataset.sent = "1"; });
        dialog.addEventListener("close", function () { if (!dialog.dataset.sent) claim(false); });
    });
    // The player page's Act pop-up closes once what was picked is sent (its toast says how it went)
    document.body.addEventListener("htmx:afterRequest", function (event) {
        var form = event.target.closest && event.target.closest("#act-dlg form.act-form");
        if (form && event.detail.successful && form.closest("dialog").open) form.closest("dialog").close();
    });
    // ---------- 5. The rule picker (Player's Act, Moderate's ban forms) ----------
    // A rule with punishments (Data/RuleBook.cs) fills its act form: what to do, how long for the player's next offence for it,
    // and the reason. On a player's page each rule's choice carries its step; on Moderate the rule carries its steps, and the
    // SteamID typed asks the panel how many times it punished them for each rule (OnGetOffences)
    function rulePicks() {
        document.querySelectorAll("select[data-rule-pick]").forEach(function (rule) {
            if (rule.dataset.ruleBound || !rule.form) return;
            rule.dataset.ruleBound = "1";
            var form = rule.form, note = form.querySelector("[data-rule-note]");
            var counts = {}, asked = "";
            var has = function (select, value) { return Array.prototype.some.call(select.options, function (o) { return o.value === value && !o.disabled; }); };
            var show = function (text, away) {
                if (!note) return;
                note.textContent = text || "";
                note.hidden = !text;
                note.classList.toggle("away", !!away);
            };
            // The action, when the form offers it: a choice is picked (its fields follow), a single action must be it
            var act = function (name, value) {
                var field = form.querySelector("[name='" + name + "']");
                if (!field || !value) return false;
                if (field.tagName !== "SELECT") return field.value === value;
                if (!has(field, value)) return false;
                field.value = value;
                field.dispatchEvent(new Event("change", { bubbles: true }));
                return true;
            };
            // A length the list doesn't have (a preset's 3 days) is added to it
            var length = function (minutes, label) {
                var select = form.querySelector("select[name='minutes']");
                if (!select || !(minutes >= 0)) return;
                var value = String(minutes);
                if (!has(select, value)) {
                    var option = document.createElement("option");
                    option.value = value;
                    option.textContent = label;
                    select.appendChild(option);
                }
                select.value = value;
            };
            var reason = function (text) {
                var input = form.querySelector("input[name='reason']");
                if (input && text) input.value = text;
            };
            var fill = function () {
                var option = rule.options[rule.selectedIndex];
                if (!option || !option.value) { show(""); return; }
                if (option.dataset.steps === undefined) {   // A player's page: the step is worked out already
                    act("pick", option.dataset.pick);
                    length(parseInt(option.dataset.minutes, 10), option.dataset.length);
                    reason(option.dataset.reason);
                    show(option.dataset.note);
                    return;
                }
                var steps = [];
                try { steps = JSON.parse(option.dataset.steps || "[]"); } catch (e) { }
                if (!steps.length) return;
                var earlier = counts[option.dataset.key] || 0;
                var step = steps[Math.min(earlier, steps.length - 1)];
                var here = act("action", step.a);
                if (here) {
                    length(step.m, step.l);
                    reason(option.dataset.reason);
                }
                var text = ((note && note.dataset.template) || "{0} · {1}").replace("{0}", (earlier + 1).toLocaleString(document.documentElement.lang || undefined)).replace("{1}", step.n);
                show(here ? text : text + ". " + ((note && note.dataset.away) || ""), !here);
            };
            rule.addEventListener("change", fill);
            // Moderate: the SteamID's count, asked once it's whole; another SteamID starts again
            var id = rule.dataset.offences ? form.querySelector("input[name='steamid']") : null;
            if (!id) return;
            id.addEventListener("input", function () {
                var value = id.value.trim();
                if (!/^7656119\d{10}$/.test(value)) {
                    if (asked) { asked = ""; counts = {}; fill(); }
                    return;
                }
                if (value === asked) return;
                asked = value;
                fetch(rule.dataset.offences + "&steamid=" + value, { credentials: "same-origin", headers: { "Accept": "application/json" } })
                    .then(function (response) { return response.ok ? response.json() : {}; })
                    .then(function (got) { if (asked === value) { counts = got || {}; fill(); } })
                    .catch(function () { });
            });
        });
    }
    document.addEventListener("htmx:afterSettle", rulePicks);
    rulePicks();
})();

// ---------- 6. Moderate's lists ----------
// Bulk on Moderate's lists (_DataTable): ticked rows fill each bar button's form with their SteamIDs; a button shows only when
// some ticked row can take it, with how many. The list's reload (htmx) brings a fresh bar with nothing ticked
(function () {
    function update(scope) {
        var bar = scope.querySelector(".bulk-bar");
        if (!bar) return;
        var rows = Array.prototype.slice.call(scope.querySelectorAll(".pick-row"));
        var ticked = rows.filter(function (box) { return box.checked; });
        var all = scope.querySelector(".pick-all");
        if (all) { all.checked = rows.length > 0 && ticked.length === rows.length; all.indeterminate = ticked.length > 0 && ticked.length < rows.length; }
        bar.hidden = ticked.length === 0;
        bar.querySelectorAll("form[data-bulk]").forEach(function (form) {
            var act = form.dataset.bulk, seen = {};
            form.querySelectorAll("input[name='steamid']").forEach(function (old) { old.remove(); });
            ticked.forEach(function (box) {
                if ((" " + box.dataset.acts + " ").indexOf(" " + act + " ") < 0 || seen[box.value]) return;
                seen[box.value] = true;
                var id = document.createElement("input");
                id.type = "hidden";
                id.name = "steamid";
                id.value = box.value;
                form.appendChild(id);
            });
            var count = Object.keys(seen).length, button = form.querySelector("button");
            button.hidden = count === 0;
            button.textContent = button.dataset.label + " (" + count + ")";
            button.dataset.confirmTitle = window.GmmText.tn(count, "{0} {1} player?", "{0} {1} players?").replace("{0}", button.dataset.label).replace("{1}", count);
        });
    }
    document.addEventListener("change", function (event) {
        var box = event.target;
        if (!box.classList || !(box.classList.contains("pick-row") || box.classList.contains("pick-all"))) return;
        var scope = box.closest("[data-list]") || document;
        if (box.classList.contains("pick-all"))
            scope.querySelectorAll(".pick-row").forEach(function (row) { row.checked = box.checked; });
        update(scope);
    });
    // A tick isn't a click on the row (rows that open something keep their own job)
    document.addEventListener("click", function (event) {
        if (event.target.classList && (event.target.classList.contains("pick-row") || event.target.classList.contains("pick-all"))) event.stopPropagation();
    }, true);
})();

// Design review agents: each adds its own IIFE between its two lines (removed after the merge)
// == dr-server ==
// == end dr-server ==

// == dr-home ==
// == end dr-home ==

// == dr-profile ==
// == end dr-profile ==

// == dr-stats ==
// == end dr-stats ==

// == dr-fame ==
// == end dr-fame ==

// == dr-lists ==
// == end dr-lists ==

// == dr-store ==
// == end dr-store ==

// == dr-shell ==
// == end dr-shell ==

// == dr-inbox ==
// Moderate's appeals and reports: on a wide window a row opens its ticket in a side panel beside the list, answered there
// without leaving it (Ticket.cshtml?handler=Pane). Open page, a middle click or Ctrl on the row's link still open the page;
// narrow windows open the page as before. The panel's forms send pane=true, so an answer, comment or claim reloads the panel
// and the list (ticketChanged, refreshList) instead of the page. Close, Escape or switching lists shuts it
(function () {
    "use strict";
    if (!window.htmx || !document.getElementById("mod-body")) return;
    var wide = window.matchMedia("(min-width: 1200px)");
    var peek = null, current = null, back = null;

    // The row of the open one stays lit, also after the list reloads
    function mark() {
        document.querySelectorAll("#mod-body tr.row-link[data-href]").forEach(function (row) {
            row.classList.toggle("peek-on", current !== null && row.dataset.href === "/tickets/" + current);
        });
    }
    function load(id, focus) {
        current = id;
        peek.setAttribute("aria-busy", "true");
        return window.htmx.ajax("GET", "/tickets/" + encodeURIComponent(id) + "?handler=Pane", { target: peek, swap: "innerHTML" }).then(function () {
            peek.removeAttribute("aria-busy");
            var title = peek.querySelector(".tk [id^='tk-title-']");
            if (title) peek.setAttribute("aria-labelledby", title.id); else peek.removeAttribute("aria-labelledby");
            if (focus) peek.focus({ preventScroll: true });
        });
    }
    function open(id, from) {
        if (!peek) {
            peek = document.createElement("aside");
            peek.className = "peek";
            peek.id = "ticket-peek";
            peek.tabIndex = -1;
            document.body.appendChild(peek);
        }
        back = from || back;
        peek.hidden = false;
        peek.scrollTop = 0;
        document.documentElement.classList.add("peek-open");
        load(id, true);
        mark();
    }
    function close() {
        if (!peek || peek.hidden) return;
        peek.querySelectorAll("dialog[open]").forEach(function (dialog) { dialog.close(); });
        peek.hidden = true;
        peek.textContent = "";
        current = null;
        document.documentElement.classList.remove("peek-open");
        mark();
        if (back && document.contains(back)) back.focus({ preventScroll: true });
        back = null;
    }

    // Before panel.js's own row click, which opens the page unless this prevented it
    document.addEventListener("click", function (event) {
        if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || !wide.matches || !event.target.closest) return;
        // Another report on them, from the panel: there too
        var other = event.target.closest("#ticket-peek a[data-peek-id]");
        if (other) { event.preventDefault(); open(other.dataset.peekId); return; }
        var row = event.target.closest("#mod-body tr.row-link[data-href^='/tickets/']");
        if (!row) return;
        // Links and buttons in the row keep their own job (the player, Copy), but the ticket's own link opens it here
        var own = event.target.closest("a, button, summary, input, select, label");
        if (own && !own.matches("td.ticket-cell a")) return;
        if (window.getSelection && String(window.getSelection()).length > 0) return;   // Selecting text to copy it
        event.preventDefault();
        open(row.dataset.href.slice("/tickets/".length), row.querySelector("td.ticket-cell a"));
    }, true);
    document.addEventListener("click", function (event) {
        if (event.target.closest && event.target.closest("#ticket-peek [data-peek-close]")) close();
    });
    // Escape: a pop-up shuts first (it has the key), then the panel, from inside it or the list
    document.addEventListener("keydown", function (event) {
        if (event.key !== "Escape" || !peek || peek.hidden || document.querySelector("dialog[open], details[data-bell][open]")) return;
        var at = document.activeElement;
        if (at && at !== document.body && !peek.contains(at) && !(at.closest && at.closest("#mod-body"))) return;
        close();
    });
    window.addEventListener("hashchange", close);
    // Narrower than the panel and the list side by side: it would cover the list, so it shuts (rows open the page then)
    if (wide.addEventListener) wide.addEventListener("change", function (event) { if (!event.matches) close(); });
    // An answer, comment or claim sent from the panel: it shows the ticket as it is now (the list reloads through refreshList)
    document.body.addEventListener("ticketChanged", function (event) {
        var id = event.detail && event.detail.value;
        if (!peek || peek.hidden || current === null || (id && id !== current)) return;
        peek.querySelectorAll("dialog[open]").forEach(function (dialog) { dialog.dataset.sent = "1"; dialog.close(); });
        var scroll = peek.scrollTop;
        load(current, false).then(function () { peek.scrollTop = scroll; });
    });
    document.addEventListener("htmx:afterSettle", mark);
})();
// == end dr-inbox ==

// == dr-player ==
// == end dr-player ==

// == dr-staffui ==
// == end dr-staffui ==

// == dr-staffflow ==
// == end dr-staffflow ==

// == dr-admin ==
// == end dr-admin ==

// == dr-words ==
// == end dr-words ==
