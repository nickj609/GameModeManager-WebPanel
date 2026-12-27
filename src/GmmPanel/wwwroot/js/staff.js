// The staff pages' scripts, beside panel.js: _Layout loads this only for a staff member or a panel admin, so visitors and
// players never download it. It runs after panel.js (both deferred) and uses its helpers through window.GmmText (t, tn)
// and window.GmmPanel (toast, copyText). Every text it shows is listed in Data/ScriptTexts.cs, as panel.js's are.
//  1. The console: history with the arrow keys, the log kept scrolled to the bottom, each command's time, Copy and Clear.
//  2. Site settings: the Appearance preview, the colour pickers, the sliders' values, Pages' icons, a missing map's picture,
//     and a refused form filled in again.
//  3. Tasks: the dropdown that takes several servers, and what Enter presses.
//  4. A report or appeal's Answer pop-up, and the player page's Actions pop-up.
//  5. The rule picker: a rule's punishment fills Actions and Moderate's ban forms.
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
        // A line that didn't go through stays, to correct it or send it again
        var input = form.querySelector("input");
        if (event.detail.successful && !/data-sent="false"/.test(event.detail.xhr.responseText)) input.value = "";
        window.setTimeout(function () { input.focus(); }, 0);
        var log = document.querySelector(".con-log");
        if (log) log.scrollTop = log.scrollHeight;
    });

    // The command box stays over a refresh, with what's typed in it (hx-preserve), so whether it's on comes with the form
    // around it: off while the server's away, on again with its return. Never switched off under someone's keys: a line
    // that can't be sent says so
    document.addEventListener("htmx:afterSwap", function () {
        var form = document.querySelector(".con-form[data-off]"), input = form && form.querySelector("input");
        if (!input) return;
        var off = form.dataset.off === "true";
        if (!off || document.activeElement !== input) input.disabled = off;
        input.placeholder = form.dataset.hint;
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
        // A file bigger than the panel takes (a backup) says so as it's picked, and its form isn't sent
        document.querySelectorAll("input[type='file'][data-max-bytes]").forEach(function (box) {
            box.addEventListener("change", function () {
                box.setCustomValidity(box.files.length && box.files[0].size > Number(box.dataset.maxBytes) ? box.dataset.tooBig : "");
                box.reportValidity();
            });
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

    // A form Site settings refused: the page came back as it's saved, with what was typed on the banner (Site.Refused.cs). It
    // goes back into its form, which counts as changed again; its section and pop-up open, and the banner says why right there.
    // Once panel.js has opened the section picked last (its DOMContentLoaded handler was added first)
    document.addEventListener("DOMContentLoaded", function () {
        var banner = document.querySelector(".banner[data-refused]");
        if (!banner || !banner.dataset.typed) return;
        var typed = JSON.parse(banner.dataset.typed);
        // The form it came from: sent to that handler (by its own address or a button's), with every field that was sent, and
        // the hidden ones alike (which page, link or server it's for)
        var form = Array.prototype.find.call(document.querySelectorAll(".site-panes form[method='post']"), function (form) {
            var parts = Array.prototype.slice.call(form.elements);
            return parts.concat(form).some(function (part) { return ((part.getAttribute("action") || part.getAttribute("formaction") || "").split("handler=")[1] || "").toLowerCase() === banner.dataset.refused.toLowerCase(); })
                && Object.keys(typed).every(function (name) { return form.elements[name]; })
                && parts.every(function (part) { return part.type !== "hidden" || part.name === "stamp" || !typed[part.name] || typed[part.name].indexOf(part.value) >= 0; });
        });
        if (!form) return;
        var fields = Array.prototype.filter.call(form.elements, function (field) { return field.name && !/^(hidden|file|submit|button)$/.test(field.type); });
        if (fields[0]) fields[0].dispatchEvent(new Event("focusin", { bubbles: true }));   // "Leave page?" compares with what's saved
        fields.forEach(function (field) {
            var sent = typed[field.name];
            if (field.type === "checkbox") {
                // Unticked isn't sent, unless the form says it has the box (a hidden "false" beside it): then it's left alone
                if (!sent && form.elements[field.name] !== field) return;
                field.checked = !!sent && sent.indexOf(field.value) >= 0;
            }
            else if (sent) field.value = sent[0];
            else return;
            field.dispatchEvent(new Event("input", { bubbles: true }));
        });
        var pane = form.closest(".pane"), dialog = form.closest("dialog");
        var tab = pane && !pane.classList.contains("on") && document.querySelector('.rail-item[data-tab="' + pane.dataset.pane + '"]');
        if (tab) tab.click();
        if (dialog) {
            dialog.querySelector(".dlg-head").after(banner);
            dialog.showModal();
        } else {
            form.before(banner);
            banner.scrollIntoView({ block: "center" });
            banner.focus({ preventScroll: true });
        }
    });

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

    // Enter presses a form's first submit button, shown or not: with a later time picked that's Schedule it, not the hidden Run now
    (function () {
        var form = document.querySelector(".task-form"), when = form && form.querySelector("select[name='when']");
        if (!when) return;
        function show() { form.querySelector(".w-now-btn").type = when.value === "now" ? "submit" : "button"; }
        when.addEventListener("change", show);
        window.addEventListener("pageshow", show);
        show();
    })();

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
        var answer = dialog.querySelector("form.act-form");
        answer.addEventListener("htmx:beforeRequest", function () { dialog.dataset.sent = "1"; });
        // Refused, or it never got there: nothing reloads, so closing it lets go after all
        answer.addEventListener("htmx:afterRequest", function (event) {
            var xhr = event.detail.xhr;
            if (event.detail.successful && (xhr.getResponseHeader("HX-Refresh") || xhr.getResponseHeader("HX-Trigger"))) return;
            dialog.dataset.sent = "";
            if (!dialog.open) claim(false);
        });
        dialog.addEventListener("close", function () { if (!dialog.dataset.sent) claim(false); });
    });
    // A comment being typed stays when Claim or an answer draws the ticket again: kept for the page's reload, or put back in
    // the side panel (below). Sent itself, it isn't kept
    var typed = function (root) { return root.querySelector("form.compose textarea[name='text']"); };
    document.body.addEventListener("htmx:beforeOnLoad", function (event) {
        var form = event.detail.elt, box = document.getElementById("ticket-peek") ? null : typed(document);
        if (!box || !box.value || form.classList.contains("compose") || event.detail.xhr.getResponseHeader("HX-Refresh") !== "true") return;
        try { sessionStorage.setItem("gmm.comment", JSON.stringify([location.pathname, box.value])); } catch (e) { }
    });
    (function () {
        var box = typed(document);
        if (!box) return;
        try {
            var kept = JSON.parse(sessionStorage.getItem("gmm.comment") || "null");
            sessionStorage.removeItem("gmm.comment");
            if (kept && kept[0] === location.pathname && !box.value) box.value = kept[1];
        } catch (e) { }
    })();
    // The player page's Actions pop-up and Who's on's close once what was picked is sent (its toast says how it went)
    document.body.addEventListener("htmx:afterRequest", function (event) {
        var form = event.target.closest && event.target.closest(":is(#act-dlg, #punish-dlg) form.act-form");
        if (form && event.detail.successful && form.closest("dialog").open) form.closest("dialog").close();
    });
    // Who's on's Ban and Kick (_DataTable): one pop-up for every row, filled from the button's own form each time it opens
    document.addEventListener("click", function (event) {
        var button = event.target.closest && event.target.closest("button[data-punish]"), dialog = document.getElementById("punish-dlg");
        if (!button || !dialog) return;
        var row = button.form.elements, form = dialog.querySelector("form"), fields = form.elements, yes = form.querySelector("button[type=submit]");
        var record = button.closest("dialog"), id = row.steamid.value, who = button.dataset.punish;
        form.reset();
        if (fields.rule) fields.rule.dispatchEvent(new Event("change", { bubbles: true }));
        fields.action.value = row.action.value;
        fields.where.value = row.where.value;
        // Emptied first: the rule picker asks again how often they were punished, also for the player it asked about last
        ["", id].forEach(function (value) { fields.steamid.value = value; fields.steamid.dispatchEvent(new Event("input", { bubbles: true })); });
        form.querySelectorAll("[data-field]").forEach(function (field) { field.hidden = row.action.value !== "ban"; });
        document.getElementById("punish-title").textContent = yes.textContent = button.textContent;
        document.getElementById("punish-who").textContent = who;
        yes.dataset.factsBase = "person|" + yes.dataset.player + "|" + (who === id ? who : who + " (" + id + ")");
        if (record) record.close();   // A phone's Details, which has the row's buttons too
        dialog.showModal();
    });
    // ---------- 5. The rule picker (Player's Actions, Moderate's ban forms and Who's on) ----------
    // A rule with punishments (Data/RuleBook.cs) fills its act form: what to do, how long for the player's next offence for it,
    // and the reason. On a player's page each rule's choice carries its step; on Moderate the rule carries its steps, and the
    // SteamID typed asks the panel how many times it punished them for each rule (OnGetOffences). Until there's a SteamID the
    // note shows the rule's steps ("Warn → Mute · 1 hour → 1 day"). The yes then names what was filled (dr-player, below)
    function rulePicks() {
        document.querySelectorAll("select[data-rule-pick]").forEach(function (rule) {
            if (rule.dataset.ruleBound || !rule.form) return;
            rule.dataset.ruleBound = "1";
            var form = rule.form, note = form.querySelector("[data-rule-note]");
            var counts = {}, asked = "", filled = "";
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
            var offered = function (value) {
                var field = form.querySelector("[name='action']");
                return !!field && (field.tagName === "SELECT" ? has(field, value) : field.value === value);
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
            // The rule's reason, unless staff wrote their own; picking No rule takes back the one it filled
            var reason = function (text) {
                var input = form.querySelector("input[name='reason']");
                if (!input) return;
                var own = input.value.trim() !== "" && input.value !== filled;
                if (text && !own) input.value = text;
                else if (!text && !own) input.value = "";
                filled = text && !own ? text : "";
            };
            // The steps in a line, the action said once while it stays the same: "Ban · 1 day → 1 week → Permanent"
            var ladder = function (steps) {
                return steps.map(function (step, i) { return i > 0 && steps[i - 1].a === step.a && step.l ? step.l : step.n; }).join(" → ");
            };
            var fill = function () {
                var option = rule.options[rule.selectedIndex];
                if (!option || !option.value) { show(""); reason(""); return; }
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
                if (here) length(step.m, step.l);
                reason(here ? option.dataset.reason : "");   // Another form's step: not this rule's reason on what's done here
                // No SteamID yet: the whole line while one of its steps is done here (a mute form's "Warn → Mute · 1 hour")
                var whole = !asked && steps.length > 1 && (here || steps.some(function (s) { return offered(s.a); }));
                var text = whole ? ladder(steps)
                    : ((note && note.dataset.template) || "{0} · {1}").replace("{0}", (earlier + 1).toLocaleString(document.documentElement.lang || undefined)).replace("{1}", step.n);
                show(here || whole ? text : text + ". " + ((note && note.dataset.away) || ""), !here && !whole);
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

// ---------- Appeals & reports: Moderate's side panel ----------
// Moderate's appeals and reports: on a wide window a row opens its ticket in a side panel beside the list, answered there
// without leaving it (Ticket.cshtml?handler=Pane). Open page, a middle click or Ctrl on the row's link still open the page;
// narrow windows open the page as before. The panel's forms send pane=true, so an answer, comment or claim reloads the panel
// and the list (ticketChanged, refreshList) instead of the page. Close, Escape or switching lists shuts it
(function () {
    "use strict";
    if (!window.htmx || !document.getElementById("mod-body")) return;
    var wide = window.matchMedia("(min-width: 1200px)");
    var peek = null, current = null, back = null;

    function noFocus() { return !document.activeElement || document.activeElement === document.body; }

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
            if (!peek.querySelector(".tk")) { close(); return; }   // It couldn't be read (a message says so): no empty panel without a way out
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
        var held = noFocus() || peek.contains(document.activeElement);   // The focus goes with the panel
        peek.hidden = true;
        peek.textContent = "";
        current = null;
        document.documentElement.classList.remove("peek-open");
        mark();
        // Back to its row, by its address when the list was drawn again. One that left the list (answered): the list itself
        if (back && !document.contains(back)) {
            var list = held && document.querySelector("#mod-body .pane.on [data-list]");
            back = list && (list.querySelector('a[href="' + CSS.escape(back.getAttribute("href")) + '"]') || list);
            if (back && back === list) list.tabIndex = -1;
        }
        if (back) back.focus({ preventScroll: true });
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
    window.addEventListener("hashchange", function () { if (location.hash !== "#main") close(); });   // Not for Skip to content
    // Narrower than the panel and the list side by side: it would cover the list, so it shuts (rows open the page then)
    if (wide.addEventListener) wide.addEventListener("change", function (event) { if (!event.matches) close(); });
    // An answer, comment or claim sent from the panel: it shows the ticket as it is now (the list reloads through refreshList)
    document.body.addEventListener("ticketChanged", function (event) {
        var id = event.detail && event.detail.value;
        if (!peek || peek.hidden || current === null || (id && id !== current)) return;
        peek.querySelectorAll("dialog[open]").forEach(function (dialog) { dialog.dataset.sent = "1"; dialog.close(); });
        var scroll = peek.scrollTop, box = peek.querySelector("form.compose textarea[name='text']");
        var text = box && !(event.target.closest && event.target.closest("form.compose")) ? box.value : "";
        var writing = box && document.activeElement === box, sent = event.target.getAttribute && event.target.getAttribute("hx-post");
        load(current, false).then(function () {
            var again = peek.querySelector("form.compose textarea[name='text']");
            if (text && again && !again.value) again.value = text;
            // The keyboard stays where it was: the comment, or the button pressed (Claim is Unclaim now), else the panel
            if (!peek.hidden && noFocus()) {
                var form = sent && peek.querySelector('form[hx-post="' + CSS.escape(sent) + '"]:not(dialog form)');
                (writing && again || form && form.querySelector("button[type=submit]") || peek).focus({ preventScroll: true });
            }
            peek.scrollTop = scroll;
        });
    });
    document.addEventListener("htmx:afterSettle", mark);
})();

// ---------- Punishing: a yes that names what it does ----------
// Punishing (a player's Actions, Moderate's ban, mute and warn forms, Who's on): the yes names what it does and for how long ("Ban for 1 day?",
// "Ban permanently?"), worked out as it's asked so it holds whatever filled the form (the rule picker, a SteamID's count, a
// hand-picked length). Under the title, the player, the rule and the reason as the pop-up's lines. And the red tag beside a
// player's name opens their Linked accounts, scrolled into view on a phone
(function () {
    "use strict";
    var t = window.GmmText.t;

    function punishing(form) {
        if (form.matches(":is(#act-dlg, #punish-dlg) form.act-form")) return true;
        var source = form.elements.source, list = form.elements.list;
        return form.classList.contains("mod-form") && !!source && source.value === "simpleadmin" && !!list && /^(bans|mutes|warns)$/.test(list.value);
    }
    function used(field) { return !!field && !field.closest("[hidden]") && field.value.trim() !== ""; }
    function picked(select) { var option = select.options[select.selectedIndex]; return option ? (option.dataset.yes || option.text).trim() : ""; }
    function label(field) { var box = field.closest("label"); return box && box.firstChild ? box.firstChild.textContent.trim() : ""; }

    // Before panel.js's own htmx:confirm (which reads the button's data-confirm-*): the capture phase comes first
    document.addEventListener("htmx:confirm", function (event) {
        var trigger = event.detail.triggeringEvent, button = trigger && trigger.submitter, form = event.detail.elt;
        if (!button || !form || form.tagName !== "FORM" || !punishing(form)) return;
        var pick = form.querySelector("select[name='pick']"), option = pick && pick.options[pick.selectedIndex];
        if (button.dataset.factsBase === undefined) button.dataset.factsBase = button.dataset.confirmFacts || "";
        if (option && option.dataset.askFirst === "false") { delete button.dataset.confirmFacts; return; }   // A message is sent as typed
        var action = form.querySelector("select[name='action']");
        var verb = action ? picked(action) : option ? picked(pick) : button.textContent.trim();
        var minutes = form.querySelector("select[name='minutes']");
        button.dataset.confirmTitle = !minutes || minutes.closest("[hidden]") ? t("{0}?").replace("{0}", verb)
            : minutes.value === "0" ? t("{0} permanently?").replace("{0}", verb)
            : t("{0} for {1}?").replace("{0}", verb).replace("{1}", picked(minutes));
        button.dataset.confirmYes = verb;
        // The lines: the page's own (Actions: the player), else the SteamID typed; then the rule and a reason of their own
        var facts = button.dataset.factsBase ? [button.dataset.factsBase] : [];
        var id = form.querySelector("input[name='steamid'][type='text']");
        if (!facts.length && used(id)) facts.push("person|" + label(id) + "|" + id.value.trim());
        var rule = form.querySelector("select[data-rule-pick]"), ruled = rule && rule.value ? rule.options[rule.selectedIndex] : null;
        if (ruled) facts.push("list|" + label(rule) + "|" + ruled.text.trim());
        var why = form.querySelector("input[name='reason']");
        // Left empty, a report's answer says what it was reported for (data-default)
        var said = why && !why.closest("[hidden]") ? why.value.trim() || why.dataset.default || "" : "";
        if (said && !(ruled && said === (ruled.dataset.reason || "").trim())) facts.push("edit|" + label(why) + "|" + said.replace(/[\r\n]+/g, " "));
        if (facts.length) button.dataset.confirmFacts = facts.join("\n");
        else delete button.dataset.confirmFacts;
    }, true);

    // The tag opens the section as its rail item does; on a phone, where the sections start below the header, it scrolls to them
    document.addEventListener("click", function (event) {
        var tag = event.target.closest && event.target.closest("a[data-open-tab]");
        if (!tag || event.ctrlKey || event.metaKey || event.shiftKey) return;
        var item = document.querySelector('.rail-item[data-tab="' + tag.dataset.openTab + '"]');
        var body = item && item.closest(".tab-body");
        if (!body) return;   // The link's own #section then
        event.preventDefault();
        item.click();
        var top = body.getBoundingClientRect().top, header = parseFloat(getComputedStyle(document.documentElement).getPropertyValue("--top-height")) || 0;
        if (top > window.innerHeight - 120 || top < header) window.scrollTo(0, window.scrollY + top - header - 16);
        var title = body.querySelector('.pane[data-pane="' + tag.dataset.openTab + '"] h2');
        if (title) { title.tabIndex = -1; title.focus({ preventScroll: true }); }
    });
})();
