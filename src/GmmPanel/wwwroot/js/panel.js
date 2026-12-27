// The panel's only script besides htmx. No inline scripts anywhere, so the Content-Security-Policy can forbid them.
//  1. Send the antiforgery token with every htmx request, and show refused requests as toasts.
//  2. The staff pages' sections (the sidebar, or tabs), kept across the 5-second refresh.
//  2a. What's picked but not sent, and the focus, kept across that refresh.
//  2b. Questions in the in-game menus' style instead of the browser's confirm(): a button's data-confirm asks first, a
//      setting that turns on sv_cheats warns, and after a setting change GameModeManager's follow-up is asked
//      ("Setting changed", "Apply it sooner").
//  2c. The staff pages' own handlers (the console, Site settings, Tasks, Moderate's bulk bar) are in staff.js.
//  3. The backdrop: a slowly turning panorama or the owner's video, dust in the light, and the picker in the corner.
(function () {
    "use strict";

    // The page's own translations of this script's text (meta i18n, in the viewer's language); English when missing.
    // Every text here is listed in Data/ScriptTexts.cs, which fills that meta
    var I18N = {};
    try { I18N = JSON.parse((document.querySelector('meta[name="i18n"]') || {}).content || "{}"); } catch (e) { }
    function t(english) { return I18N[english] || english; }

    // A count's words, in the form the page's language needs for it (Polish 2 gracze, 5 graczy; Russian 21 игрок), as Lang.N
    // picks them: the browser knows each language's plural rules
    var plurals = null;
    try { plurals = new Intl.PluralRules(document.documentElement.lang || "en"); } catch (e) { }
    function tn(count, one, many) {
        var category = plurals ? plurals.select(count) : count === 1 ? "one" : "other";
        if (category === "one") return t(one);
        return (category !== "other" && I18N[many + "|" + category]) || t(many);
    }
    window.GmmText = { t: t, tn: tn };   // For staff.js, and the parts after this one
    window.GmmPanel = { toast: toast, copyText: copyText };   // For staff.js

    // This script's ?v=<build>, for the ones it loads itself, so an update never runs with an old copy
    var build = ((document.currentScript || {}).src || "").split("?")[1] || "";

    // An icon's address, for a <use>: they're one file, whose address the page has (IconFile.cs)
    var icons = document.documentElement.dataset.icons || "";
    function iconUrl(name) { return icons + "#i-" + name; }

    // A page that answers a form (Site settings and Setup do) has the form's address, and a reload would send it again: a
    // second server, or a second new token. With the page's own address in its place, a reload only opens the page
    if (/[?&]handler=/.test(location.search)) try {
        var own = new URLSearchParams(location.search);
        own.delete("handler");
        window.history.replaceState(window.history.state, "", location.pathname + (own.toString() ? "?" + own : "") + location.hash);
    } catch (e) { }

    // Browser storage can be missing or throw (private windows, blocked site data); the page works without it
    function load(key) { try { return window.localStorage.getItem(key); } catch (e) { return null; } }
    function save(key, value) { try { window.localStorage.setItem(key, value); } catch (e) { } }

    // ---------- 1. htmx ----------

    document.addEventListener("htmx:configRequest", function (event) {
        var meta = document.querySelector('meta[name="request-token"]');
        if (meta) event.detail.headers["RequestVerificationToken"] = meta.content;
    });

    // A request with no answer in 25 seconds counts as lost (htmx waits for ever by default)
    if (window.htmx) window.htmx.config.timeout = 25000;

    // Four toasts at most, wherever they came from: the oldest go first (the reconnecting line isn't counted)
    function trimToasts(toasts) {
        var list = toasts.querySelectorAll(":scope > .toast:not(.wait)");
        for (var i = 0; i < list.length - 4; i++) toasts.removeChild(list[i]);
    }

    // A toast's close button, as the server's toasts have it
    function toastClose() {
        var close = document.createElement("button");
        close.type = "button";
        close.className = "quiet toast-close";
        close.innerHTML = '<svg class="ic" aria-hidden="true"><use/></svg>';
        close.querySelector("use").setAttribute("href", iconUrl("no"));
        var words = document.createElement("span");
        words.className = "sr";
        words.textContent = t("Close");
        close.appendChild(words);
        return close;
    }

    // A toast made here (the server's come as HTML): red unless ok, with the same tick or cross as the server's. The same
    // words twice show once
    function toast(text, ok) {
        var toasts = document.getElementById("toasts");
        if (!toasts) return;
        if ([].some.call(toasts.children, function (old) { return old.dataset.text === text && !old.classList.contains("dismiss"); })) return;
        var item = document.createElement("div");
        item.className = ok ? "toast ok" : "toast err";
        item.dataset.text = text;
        item.setAttribute("role", ok ? "status" : "alert");
        var icon = document.createElement("span");
        icon.className = "toast-ic";
        icon.setAttribute("aria-hidden", "true");
        var words = document.createElement("span");
        words.className = "toast-words";
        words.textContent = text;
        item.appendChild(icon);
        item.appendChild(words);
        item.appendChild(toastClose());
        toasts.appendChild(item);
        trimToasts(toasts);
    }

    // A request the page makes by itself (a refresh every few seconds, a list loading), not one someone asked for
    function background(detail) {
        var config = detail.requestConfig || {}, trigger = config.triggeringEvent, elt = detail.elt;
        if ((config.verb || "get").toLowerCase() !== "get") return false;
        return !trigger || /^(load|revealed|intersect)$/.test(trigger.type) || /\bevery\b/.test((elt && elt.getAttribute && elt.getAttribute("hx-trigger")) || "");
    }

    // A refresh that didn't get through: one quiet line until a request does, not a toast every few seconds
    function reconnecting(on) {
        var toasts = document.getElementById("toasts"), note = document.getElementById("reconnect");
        if (!on) { if (note) note.parentNode.removeChild(note); return; }
        if (note || !toasts) return;
        note = document.createElement("div");
        note.id = "reconnect";
        note.className = "toast wait";
        note.setAttribute("role", "status");
        var icon = document.createElement("span");
        icon.className = "toast-ic";
        icon.setAttribute("aria-hidden", "true");
        var words = document.createElement("span");
        words.className = "toast-words";
        words.textContent = t("Reconnecting…");
        note.appendChild(icon);
        note.appendChild(words);
        toasts.insertBefore(note, toasts.firstChild);
    }
    document.addEventListener("htmx:afterRequest", function (event) { if (event.detail.successful) reconnecting(false); });

    // Signed out: said once, then the page's own refreshes stop, or its toast would come back with each of them
    var signedOut = false;
    var refused = new WeakSet();   // A part they no longer have access to: said once too, then it isn't asked for again
    document.addEventListener("htmx:beforeRequest", function (event) {
        if (background(event.detail) && (signedOut || refused.has(event.detail.elt))) event.preventDefault();
    });

    // The page's own refreshes, and any list, wait while a question is open or a form in that part is on its way: drawn
    // again, the part would lose the form, and with it the yes or the answer. What waited is asked for again right after
    var waiting = new Map();   // What asked -> the part it draws
    function busy(part, asker) {
        var question = document.getElementById("dlg");
        return (question && question.open) || Array.prototype.some.call(part.querySelectorAll("form.htmx-request, button.htmx-request"), function (one) { return one !== asker; });
    }
    document.addEventListener("htmx:beforeSwap", function (event) {
        // This event's own elt is the part it's sent to. A list's Next, taken for another button that's busy, drew nothing
        var part = event.detail.target, asker = (event.detail.requestConfig || {}).elt || part;
        if (!event.detail.shouldSwap || !(background(event.detail) || part.matches("[data-list]")) || !busy(part, asker)) return;
        event.detail.shouldSwap = false;
        if (asker.getAttribute("hx-get")) waiting.set(asker, part);
    });
    function drawWaiting() {
        waiting.forEach(function (part, asker) {
            if (busy(part, asker)) return;
            waiting.delete(asker);
            if (document.body.contains(asker)) window.htmx.ajax("GET", asker.getAttribute("hx-get"), { source: asker });
        });
    }
    document.addEventListener("htmx:afterRequest", drawWaiting);

    // The keyboard's place: a button that's off while it sends (hx-disabled-elt) loses the focus and gets it back with the
    // answer, and a list's Next on the last page, off for good, hands it to Previous
    var sentBy = new WeakMap();   // Request -> the button that had the focus as it was sent
    function lostFocus() { return !document.activeElement || document.activeElement === document.body; }
    document.addEventListener("htmx:beforeRequest", function (event) {
        var at = document.activeElement;
        if (at && at.tagName === "BUTTON" && event.detail.elt.contains(at)) sentBy.set(event.detail.xhr, at);
    });
    document.addEventListener("htmx:afterRequest", function (event) {
        var button = sentBy.get(event.detail.xhr);
        if (!button || !lostFocus()) return;
        var now = button.isConnected ? button : button.id && document.getElementById(button.id);
        if (now && now.disabled) now = now.parentElement.matches(".pager") && now.parentElement.querySelector("button:not(:disabled)");
        if (now) now.focus({ preventScroll: true });
    });

    // What a search or another page of a list found, for screen readers: the list's own count line, or that nothing matches.
    // Not for the page's own refreshes
    document.addEventListener("htmx:afterSettle", function (event) {
        var list = event.detail.target;
        // The phone menu has its own: behind an open menu the page's isn't read out
        var said = document.getElementById(list && list.id === "drawer-search-results" ? "drawer-said" : "said");
        if (!said || !list || !list.matches || !list.matches("#public-list, #servers, [data-list], #drawer-search-results") || background(event.detail)) return;
        var line = list.querySelector(".pager-count, .empty"), hits = list.querySelectorAll(".search-hit").length;
        said.textContent = line ? [].map.call(line.children.length ? line.children : [line], function (part) { return part.textContent.trim(); }).join(", ")
            : hits ? tn(hits, "{0} result", "{0} results").replace("{0}", hits) : "";
    });

    document.addEventListener("htmx:responseError", function (event) {
        var status = event.detail.xhr.status, denied = status === 401 || status === 403;
        if (status === 401 && background(event.detail)) signedOut = true;
        if (status === 403 && background(event.detail)) refused.add(event.detail.elt);
        if (background(event.detail) && !denied) { if (status !== 429) reconnecting(true); return; }
        toast(status === 429 ? t("Too many requests. Wait a moment.")
            : status === 401 ? t("You're signed out. Reload the page.")
            : status === 403 ? t("You don't have access to that anymore. Reload the page.")
            : t("That didn't work ({0}). Reload the page and try again.").replace("{0}", status));
    });
    // An answer that reloads the page (HX-Refresh: a ban on a player's page, a note) never gets its toast drawn, so what it
    // said is kept over the reload and shown on the page as it comes back
    document.addEventListener("htmx:beforeOnLoad", function (event) {
        var xhr = event.detail.xhr;
        if (xhr.getResponseHeader("HX-Refresh") !== "true") return;
        var said = new DOMParser().parseFromString(xhr.responseText, "text/html").querySelector(".toast");
        var words = said && said.querySelector("span:not(.toast-ic)");
        if (words) try { sessionStorage.setItem("gmm.said", JSON.stringify([words.textContent.trim(), said.classList.contains("ok")])); } catch (e) { }
    });
    document.addEventListener("DOMContentLoaded", function () {
        var said = null;
        try { said = JSON.parse(sessionStorage.getItem("gmm.said")); sessionStorage.removeItem("gmm.said"); } catch (e) { }
        if (said) toast(said[0], said[1]);
    });
    // A list drawn again without the row the keyboard was on (Unban): the list itself has it
    var held = null;
    document.addEventListener("htmx:beforeSwap", function (event) {
        var list = event.detail.target;
        if (event.detail.shouldSwap && list.matches("[data-list]")) held = list.contains(document.activeElement) ? list : null;
    });
    document.addEventListener("htmx:afterSettle", function (event) {
        if (!held || event.detail.target !== held) return;
        if (lostFocus()) { held.tabIndex = -1; held.focus({ preventScroll: true }); }
        held = null;
    });

    // A message the page opens with ("Report sent.") is there before a screen reader listens, and only a change is read out:
    // said again, unseen, once the page is up
    window.addEventListener("load", function () {
        var words = document.querySelector("#toasts .toast > span:not(.toast-ic)"), said = document.getElementById("said");
        if (words && said) window.setTimeout(function () { if (!said.textContent) said.textContent = words.textContent; }, 500);
    });

    // No answer at all: the network or the panel is down (sendError), or it took too long (timeout)
    document.addEventListener("htmx:sendError", function (event) {
        if (background(event.detail)) reconnecting(true);
        else toast(t("Can't reach the panel. Check your connection."));
    });
    document.addEventListener("htmx:timeout", function (event) {
        if (background(event.detail)) reconnecting(true);
        else toast(t("The panel didn't answer. Try again."));
    });

    // A hidden tab doesn't refresh (every Ns): each refresh it missed runs once when the tab is shown again
    var missed = [];
    document.addEventListener("htmx:beforeRequest", function (event) {
        var elt = event.detail.elt;
        if (!document.hidden || !elt || !elt.getAttribute || !/\bevery\b/.test(elt.getAttribute("hx-trigger") || "")) return;
        var trigger = (event.detail.requestConfig || {}).triggeringEvent;
        if (trigger && trigger.type !== "load") return;   // Something that happened (a change saved elsewhere) still refreshes
        event.preventDefault();
        if (missed.indexOf(elt) < 0) missed.push(elt);
    });
    document.addEventListener("visibilitychange", function () {
        if (document.hidden || !window.htmx) return;
        var due = missed;
        missed = [];
        due.forEach(function (elt) { if (document.body.contains(elt) && elt.getAttribute("hx-get")) window.htmx.ajax("GET", elt.getAttribute("hx-get"), { source: elt }); });
    });

    // ---------- 2. Sections ----------

    // The page that has sections: a server's Manage or Admin page, or Moderation. Each remembers its own section.
    function tabBody() {
        return document.getElementById("server-body") || document.getElementById("mod-body") || document.querySelector(".tab-body");
    }

    function tabKey() {
        var body = tabBody();
        return body && body.dataset.tabkey ? body.dataset.tabkey : "gmm.tab";
    }

    // The tab picked last, per kind of page. A page about one person (a player's admin view: data-tabfor, their SteamID) keeps it
    // for that person only, so another player's page opens on its first tab, not on the one picked for someone else
    function saveTab(name) {
        var body = tabBody();
        save(tabKey(), body && body.dataset.tabfor ? body.dataset.tabfor + "|" + name : name);
    }
    function loadTab() {
        var saved = load(tabKey()), body = tabBody();
        if (!saved || !body || !body.dataset.tabfor) return saved;
        return saved.indexOf(body.dataset.tabfor + "|") === 0 ? saved.slice(body.dataset.tabfor.length + 1) : null;
    }

    var openTab = "";   // This page's open section, so another tab of the browser can't change it at the next refresh

    function showTab(name) {
        var body = tabBody();
        if (!body) return;
        var panes = body.querySelectorAll(".pane");
        var found = false;
        panes.forEach(function (pane) { if (pane.dataset.pane === name) found = true; });
        // No panes (a server that never connected shows only how to connect it): that is its overview
        if (!found) name = panes.length ? panes[0].dataset.pane : body.id === "server-body" ? "overview" : "";
        openTab = name;
        sideLinks(name);
        body.querySelectorAll(".rail-item").forEach(function (item) {
            var on = item.dataset.tab === name;
            item.classList.toggle("on", on);
            item.setAttribute("aria-current", on ? "true" : "false");
            if (on) railLabel(item);
        });

        panes.forEach(function (pane) {
            var on = pane.dataset.pane === name;
            pane.classList.toggle("on", on);
            // Moderation's lists load when first shown (htmx "revealed" doesn't fire for a hidden pane)
            if (on && pane.dataset.load && !pane.dataset.loaded && window.htmx) {
                pane.dataset.loaded = "1";
                window.htmx.trigger(pane.querySelector("[data-list]") || pane, "load-list");
            }
        });
    }

    // My profile on a narrow window has its sections under the banner, the name and the numbers: a link that names one (Appeal,
    // the bell) starts at its title, clear of the header (scroll-padding), and the keyboard goes on from there. On a wide window
    // it's in view already. Not when a refused form's message has the focus, at the top
    function toSection() {
        var pick = document.querySelector(".me-body:not([data-tabfor]) .rail-pick"), pane = document.querySelector(".me-body .pane.on");
        if (!pick || !pane || !pick.offsetParent || document.querySelector("[role=alert][autofocus]")) return;
        document.querySelectorAll("header details[open]").forEach(function (menu) { menu.open = false; });   // The bell the link was in
        pick.scrollIntoView();
        pane.tabIndex = -1;
        pane.setAttribute("aria-label", pick.querySelector("span").textContent);
        pane.focus({ preventScroll: true });
    }

    // The sidebar's links: the open section's is lit, and the address names the section, so
    // Back, bookmarks and shared links open it
    function sideLinks(name) {
        // Site settings' categories in the menu: the open section's
        document.querySelectorAll(".site-cats a[data-sections]").forEach(function (link) {
            link.classList.toggle("on", !!name && link.dataset.sections.split(" ").indexOf(name) >= 0);
        });
        if (!name || !document.getElementById("staff-side") || !(document.getElementById("server-body") || document.getElementById("mod-body"))) return;
        var moved = false;
        document.querySelectorAll(".staff-links a[data-section], .page-tabs a[data-section]").forEach(function (link) {
            var on = link.dataset.section === name && link.pathname === location.pathname;
            // Overview's link stands for its tabs too, on this server
            if (!on && link.dataset.also) on = link.dataset.also.split(" ").indexOf(name) >= 0 && location.pathname.indexOf(link.pathname) === 0;
            if (on !== link.classList.contains("on") && link.closest(".side-fold")) moved = true;
            link.classList.toggle("on", on);
            if (on) link.setAttribute("aria-current", "page"); else link.removeAttribute("aria-current");
        });
        if (moved) fitFolds();   // Newly lit: its groups open, and others fold to make room
        // The same on a narrow window: the menu's category, and its list on the page with the open section picked
        document.querySelectorAll(".staff-cats a[data-sections]").forEach(function (link) {   // Not Site settings, a page of its own
            link.classList.toggle("on", link.dataset.sections.split(" ").indexOf(name) >= 0);
        });
        document.querySelectorAll('select[data-go="section"]').forEach(function (list) {
            var open = Array.prototype.find.call(list.options, function (option) {
                return option.dataset.section === name || (option.dataset.also || "").split(" ").indexOf(name) >= 0;
            });
            list.parentElement.hidden = !open;
            if (!open) return;
            if (!list.dataset.keyed) open.selected = true;   // Not under the arrow keys, before Enter
            list.parentElement.querySelector("span").textContent = open.dataset.name;
            list.parentElement.querySelector("use").setAttribute("href", iconUrl(open.dataset.icon));
        });
        // The server card above (phones): not over a section that covers every server
        document.querySelectorAll(".staff-server[data-all]").forEach(function (card) { card.hidden = card.dataset.all.split(" ").indexOf(name) >= 0; });
        // A server that hasn't reported has no sections yet: the address keeps the one asked for, to open once it has
        if (location.hash !== "#" + name && tabBody().querySelector(".pane")) window.history.replaceState(window.history.state, "", location.pathname + "#" + name);
    }

    // A saved value with Change (My profile's Discord): Change swaps in its box, Cancel swaps back
    document.addEventListener("click", function (event) {
        var button = event.target.closest && event.target.closest("[data-edit]");
        if (!button) return;
        var form = button.closest("form"), view = form.querySelector("[data-view]"), editor = form.querySelector("[data-editor]");
        var editing = editor.hidden;
        view.hidden = editing;
        editor.hidden = !editing;
        var box = editor.querySelector("input");
        if (editing) { box.focus(); box.select(); } else { box.value = box.defaultValue; view.querySelector("[data-edit]").focus(); }
    });

    // Each option mirrors a link already on the page (the wide menu, the sidebar): follow that link, never an address read
    // from the option, so it can only ever go where the page itself links
    function follow(select) {
        var link = Array.prototype.find.call(document.links, function (a) { return a.getAttribute("href") === select.value; });
        if (link) link.click();
    }
    // Back to a page the browser kept: its lists name that page again, not the one picked
    window.addEventListener("pageshow", function (event) {
        if (!event.persisted) return;
        document.querySelectorAll("select[data-go]").forEach(function (list) {
            Array.prototype.forEach.call(list.options, function (option) { if (option.defaultSelected) option.selected = true; });
        });
        sideLinks(openTab);
    });

    // The sidebar's groups fold. What someone folds or opens is kept in this browser, by name
    var folds = {};
    try { folds = JSON.parse(load("gmm.folds") || "{}") || {}; } catch (e) { folds = {}; }
    document.querySelectorAll(".side-fold").forEach(function (group) {
        var name = group.dataset.fold;
        if (Object.prototype.hasOwnProperty.call(folds, name)) group.open = folds[name] || !!group.querySelector(".on");
        group.querySelector("summary").addEventListener("click", function () {
            folds[name] = !group.open;   // The click comes before the change
            save("gmm.folds", JSON.stringify(folds));
        });
    });
    // Beside the page, as many groups open as the window has room for. Always open: the ones holding the page on screen, and one
    // someone opened (with what holds it); one someone folded stays folded. The rest open while they fit: the outer ones first
    // (This server, All servers), so every link of their own shows, then the groups in them, top to bottom
    function fitFolds() {
        var side = document.getElementById("staff-side");
        if (!side || !side.clientHeight || !folds) return;
        var picking = !!side.querySelector(".side-switcher[open]");   // The server list is open: any group but the page's may fold meanwhile
        var groups = Array.prototype.slice.call(side.querySelectorAll(".side-fold"));
        function kept(group) { return !picking && Object.prototype.hasOwnProperty.call(folds, group.dataset.fold); }
        function outer(group) { return group.parentElement.closest(".side-fold"); }
        var free = [];
        groups.forEach(function (group) {
            var held = !!group.querySelector(".side-link.on") || groups.some(function (inner) { return group.contains(inner) && kept(inner) && folds[inner.dataset.fold]; });
            group.open = held;
            if (!held && !kept(group)) free.push(group);
        });
        function depth(group) { for (var n = 0, up = outer(group); up; up = outer(up)) n++; return n; }
        free.map(function (group, i) { return { group: group, depth: depth(group), i: i }; })
            .sort(function (a, b) { return a.depth - b.depth || a.i - b.i; })
            .forEach(function (next) {
                if (outer(next.group) && !outer(next.group).open) return;
                next.group.open = true;
                if (side.scrollHeight > side.clientHeight) next.group.open = false;
            });
        // Still too short for the page's own: its link scrolled into view
        var lit = side.querySelector(".side-link.on");
        if (lit) {
            var room = side.getBoundingClientRect(), at = lit.getBoundingClientRect();
            if (at.bottom > room.bottom) side.scrollTop += at.bottom - room.bottom + 16;
        }
    }
    fitFolds();
    if (document.fonts && document.fonts.ready) document.fonts.ready.then(fitFolds);
    window.addEventListener("resize", fitFolds);
    // The server list takes room from the groups while it's open
    var servers = document.querySelector("#staff-side .side-switcher");
    if (servers) servers.addEventListener("toggle", fitFolds);

    // ---------- 2a. A live update keeps what's picked but not sent ----------

    // Manage is redrawn whenever the server's status changes. What someone picked or typed and hasn't sent yet, and where
    // the focus is, carry over to the new page: otherwise "Change" would run on the old map again.
    var unsent = {};     // controlKey -> the value, or ticked or not
    var focused = null;  // The control to focus after the swap under way: { key, start, end }
    var CONTROLS = "a[href], button, input, select, textarea, summary";

    function serverBody() { return document.getElementById("server-body"); }

    // What names a control on both the old and the new page: its section, its form's hidden fields (which setting it is),
    // and its own name or text. Left out: what panel.js adds to a form, and a switch's next state (it flips when sent).
    function controlKey(el) {
        if (el.id) return "#" + el.id;
        var pane = el.closest(".pane");
        var parts = [pane ? pane.dataset.pane : "", el.tagName, el.getAttribute("name") || "", el.dataset.tab || ""];
        if (el.form) el.form.querySelectorAll('input[type="hidden"]').forEach(function (input) {
            if (!input.hasAttribute("data-submitter") && !/^(on|confirm|__RequestVerificationToken)$/.test(input.name))
                parts.push(input.name + "=" + input.value);
        });
        if (el.type === "radio") parts.push(el.value);
        if (/^(A|BUTTON|SUMMARY)$/.test(el.tagName)) parts.push(el.getAttribute("value") || "", el.textContent.trim());
        return parts.join("|");
    }

    function ticks(el) { return el.type === "checkbox" || el.type === "radio"; }

    // Capture, so a field that sends itself on change is noted before its request forgets it again
    ["input", "change"].forEach(function (name) {
        document.addEventListener(name, function (event) {
            var el = event.target, body = serverBody();
            if (!body || !body.contains(el) || !el.matches("input, select, textarea") || el.type === "hidden" || el.hasAttribute("hx-preserve")) return;
            unsent[controlKey(el)] = ticks(el) ? el.checked : el.value;
        }, true);
    });

    // Sent: from here on the field shows what the server says, a refusal included
    document.addEventListener("htmx:beforeRequest", function (event) {
        var form = event.detail.elt, body = serverBody();
        if (!form || form.tagName !== "FORM" || !body || !body.contains(form)) return;
        Array.prototype.forEach.call(form.elements, function (el) { delete unsent[controlKey(el)]; });
    });

    // Set waits for another value than the setting has now (data-now); one the server can't read can always be set
    function setButtons() {
        document.querySelectorAll("select[data-now]").forEach(function (select) {
            var button = select.form.querySelector('button[value="set_value"]');
            if (button && !select.disabled) button.disabled = select.value === select.dataset.now;
        });
    }
    document.addEventListener("change", setButtons);
    window.addEventListener("pageshow", setButtons);
    setButtons();

    // An open question or dropdown: the update waits (the page keeps its old revision, so the next poll brings it)
    function holdSwap() {
        var question = document.getElementById("dlg");
        if (question && question.open) return true;
        try { return !!serverBody().querySelector("select:open"); } catch (e) { return false; }   // Older browsers don't know :open
    }

    function keepControls() {
        var el = document.activeElement;
        focused = null;
        if (!el || !serverBody().contains(el)) return;
        focused = { key: controlKey(el) };
        try { focused.start = el.selectionStart; focused.end = el.selectionEnd; } catch (e) { }   // Only text fields have a caret
    }

    function restoreControls() {
        var body = serverBody(), found = null;
        if (!body) return;
        var want = focused;
        focused = null;
        body.querySelectorAll(CONTROLS).forEach(function (el) {
            var key = controlKey(el);
            if (Object.prototype.hasOwnProperty.call(unsent, key) && !el.hasAttribute("hx-preserve") && el.type !== "hidden") {
                var value = unsent[key];
                if (ticks(el)) el.checked = value;
                else if (el.tagName !== "SELECT" || Array.prototype.some.call(el.options, function (o) { return o.value === value; })) el.value = value;
                else delete unsent[key];   // The map or mode picked is gone: the current one shows
            }
            if (want && !found && key === want.key) found = el;
        });
        if (!found) return;
        found.focus({ preventScroll: true });
        if (want.start != null) try { found.setSelectionRange(want.start, want.end); } catch (e) { }
    }

    document.addEventListener("htmx:beforeSwap", function (event) {
        if (!event.detail.shouldSwap || event.detail.target !== serverBody() || !serverBody()) return;
        if (holdSwap()) event.detail.shouldSwap = false;
        else keepControls();
    });

    // On a phone the rail folds into the open section's icon and name as the title, with a caret, as the staff pages' do
    // (_StaffPick): the phone's own list of the open group's sections lies invisible over it, and the menu has the groups
    // (_Layout). Added here, so the pages' rails stay plain lists
    function railPick(rail) {
        var pick = rail.querySelector(":scope > .rail-pick");
        if (pick) return pick;
        pick = document.createElement("label");
        pick.className = "title-pick rail-pick";
        var select = document.createElement("select");
        select.setAttribute("aria-label", t("Sections"));
        select.setAttribute("autocomplete", "off");
        // Picking one opens it as a click on its rail item does
        select.addEventListener("change", function () {
            var item = rail.querySelector('.rail-item[data-tab="' + select.value + '"]');
            if (item) item.click();
        });
        pick.appendChild(select);
        rail.insertBefore(pick, rail.firstChild);
        return pick;
    }

    function railLabel(item) {
        var rail = item.closest(".rail");
        if (!rail) return;
        var pick = railPick(rail), select = pick.querySelector("select");
        Array.prototype.slice.call(pick.children).forEach(function (child) { if (child !== select) child.remove(); });
        var icon = item.querySelector(".ic");
        if (icon) {
            icon = icon.cloneNode(true);
            icon.setAttribute("aria-hidden", "true");
            pick.insertBefore(icon, select);
        }
        var name = document.createElement("span");
        name.setAttribute("aria-hidden", "true");
        name.textContent = (item.querySelector("span") || item).textContent;
        pick.insertBefore(name, select);
        var caret = document.createElementNS("http://www.w3.org/2000/svg", "svg");
        caret.setAttribute("class", "ic caret");
        caret.setAttribute("aria-hidden", "true");
        var use = document.createElementNS("http://www.w3.org/2000/svg", "use");
        use.setAttribute("href", iconUrl("caret"));
        caret.appendChild(use);
        pick.insertBefore(caret, select);
        // The list: the sections under the same group name in the rail as the open one (all of them in a rail with no groups)
        var first = item, last = item;
        while (first.previousElementSibling && first.previousElementSibling.classList.contains("rail-item")) first = first.previousElementSibling;
        while (last.nextElementSibling && last.nextElementSibling.classList.contains("rail-item")) last = last.nextElementSibling;
        select.textContent = "";
        for (var el = first; el; el = el === last ? null : el.nextElementSibling) {
            var option = document.createElement("option"), count = el.querySelector(".count");
            option.value = el.dataset.tab;
            option.textContent = (el.querySelector("span") || el).textContent.trim() + (count && count.textContent.trim() ? " (" + count.textContent.trim() + ")" : "");
            select.appendChild(option);
        }
        select.value = item.dataset.tab;
        // One section alone: nothing to pick, so no caret
        if (select.options.length < 2) caret.setAttribute("hidden", "");   // An SVG has no .hidden property
    }

    document.addEventListener("click", function (event) {
        var item = event.target.closest(".rail-item");
        if (item) {
            saveTab(item.dataset.tab);
            showTab(item.dataset.tab);
        }
        // The sidebar's server list and the header's menus close on a click anywhere else
        ["switcher", "account", "nav-menu", "loadout-more", "credits-menu"].forEach(function (id) {
            var menu = document.getElementById(id);
            if (menu && menu.open && !event.target.closest("#" + id)) menu.open = false;
        });
    });



    // The header's pages never get cut off: while they don't fit, the next step is added (site.css), ending with only the menu button
    var fitting = 0;
    function fitHeader() {
        fitting = 0;
        var bar = document.querySelector(".site-top"), nav = bar && bar.querySelector(".top-nav");
        if (!nav) return;
        function fits() { return nav.scrollWidth <= nav.clientWidth + 1; }   // Hidden (a narrow window) measures 0: it fits
        var steps = ["nav-short", "nav-fold", "nav-tight"];
        bar.classList.remove("nav-short", "nav-fold", "nav-tight", "nav-drawer");
        for (var i = 0; i < steps.length && !fits(); i++) bar.classList.add(steps[i]);
        if (fits()) return;
        bar.classList.remove("nav-short", "nav-fold", "nav-tight");
        bar.classList.add("nav-drawer");
    }
    function fitSoon() { if (!fitting) fitting = requestAnimationFrame(fitHeader); }
    fitHeader();
    window.addEventListener("resize", fitSoon);
    if (document.fonts && document.fonts.ready) document.fonts.ready.then(fitSoon);
    document.addEventListener("htmx:afterSettle", function (event) {
        if (event.target.closest && event.target.closest(".site-top")) fitSoon();   // The bell arrives after the page
    });

    // The menu (from the right): a modal dialog, so Escape and the focus work on their own; a click on the dimmed page closes it
    (function () {
        var drawer = document.getElementById("drawer");
        var open = document.getElementById("menu-button");
        if (!drawer || !open || !drawer.showModal) return;
        function shut() { if (drawer.open) drawer.close(); }
        open.addEventListener("click", function () {
            drawer.showModal();
            open.setAttribute("aria-expanded", "true");
            var on = drawer.querySelector(".drawer-link.on") || drawer.querySelector(".drawer-link");
            // Focus on the page you're on (for the keyboard), but the menu opens at its top: no jump down to it
            if (on) on.focus({ focusVisible: false, preventScroll: true });
            var list = drawer.querySelector(".drawer-body");
            if (list) list.scrollTop = 0;
        });
        drawer.addEventListener("close", function () { open.setAttribute("aria-expanded", "false"); open.focus(); });
        // A section of this page opens behind the menu: shut it
        drawer.addEventListener("click", function (event) {
            var link = event.target.closest(".staff-cats a");
            if (event.target === drawer || (link && link.pathname === location.pathname)) shut();
        });
        document.getElementById("drawer-close").addEventListener("click", shut);
    })();

    // Copy buttons (the setup wizard's config snippets): data-copy names the element whose text is copied
    document.addEventListener("click", function (event) {
        var button = event.target.closest("[data-copy]");
        var source = button && document.getElementById(button.dataset.copy);
        if (source) copyText(source.textContent);
    });

    // After a ban, unban, mute ...: reload the list that's open (the others load fresh when they're opened)
    document.body.addEventListener("refreshList", function () {
        var list = document.querySelector("#mod-body .pane.on [data-list]");
        if (list && window.htmx && !Array.from(waiting.values()).includes(list)) window.htmx.trigger(list, "load-list");   // One that waits is asked for anyway
        document.querySelectorAll("#mod-body .pane:not(.on)[data-loaded]").forEach(function (pane) { delete pane.dataset.loaded; });
    });

    // Back to a searched or filtered list: the browser fills in the search again once the list has loaded without it
    window.addEventListener("pageshow", function (event) {
        var pane = !event.persisted && document.querySelector("#mod-body .pane.on[data-loaded]");
        var kept = pane && [].some.call(pane.querySelectorAll(".mod-tools input, .mod-tools select"), function (field) { return field.options ? field.selectedIndex > 0 : field.value; });
        if (kept && window.htmx) window.htmx.trigger(pane.querySelector("[data-list]"), "load-list");
    });

    // The dashboard's map pictures: the address is in data-art, set through CSSOM (the CSP forbids style= attributes)
    function showArt() {
        document.querySelectorAll(".card-art[data-art]").forEach(function (art) {
            var url = art.dataset.art;
            if (url && /^\/(media|maps)\/[^"'()\\]+$/.test(url)) art.style.backgroundImage = 'url("' + url + '")';
        });
    }

    // ---------- 2b. Questions ----------

    var dialog = document.getElementById("dlg");

    // choices: [{ label, kind: "go" | "danger" | "cancel" | "wait", run }]. Escape or a click outside is the last (cancel) choice;
    // "wait" is that too, but the usual answer (green) when the others in the list are extra
    // One answer and Cancel: both as buttons at the bottom right, like any pop-up. Several answers (a setting's follow-up
    // question): a list of them, as in game, and Cancel at the bottom right.
    // from: the button that asks; with data-receipt ("label|credits" lines, the total last) the pop-up shows the item and the sum
    // facts: [["server", "Servers", "Arena, Surf"], ...] (icon, label, value) under the text
    function ask(title, text, choices, from, facts) {
        if (!dialog || !dialog.showModal) return;
        document.getElementById("dlg-title").textContent = title;
        document.getElementById("dlg-text").textContent = text || "";
        var sums = document.getElementById("dlg-sums"), picture = document.getElementById("dlg-picture");
        sums.textContent = "";
        picture.textContent = "";
        sums.hidden = picture.hidden = !(from && from.dataset.receipt);
        sums.className = facts ? "dlg-facts" : "receipt";
        (facts || []).forEach(function (fact) {
            var row = document.createElement("div"), what = document.createElement("dt"), value = document.createElement("dd");
            what.innerHTML = '<svg class="ic" aria-hidden="true"><use/></svg>';
            what.querySelector("use").setAttribute("href", iconUrl(fact[0]));
            what.append(fact[1]);
            value.textContent = fact[2];
            row.append(what, value);
            sums.appendChild(row);
        });
        if (facts) sums.hidden = false;
        else if (!sums.hidden) {
            from.dataset.receipt.split("\n").forEach(function (line, i, lines) {
                var parts = line.split("|"), row = document.createElement("div"), what = document.createElement("dt"), amount = document.createElement("dd");
                what.textContent = parts[0];
                if (i === lines.length - 1) {
                    amount.innerHTML = '<svg class="ic coin" aria-hidden="true"><use/></svg>';
                    amount.querySelector("use").setAttribute("href", iconUrl("coin"));
                }
                amount.appendChild(document.createTextNode(parts[1]));
                row.className = parts[1].charAt(0) === "+" ? "plus" : parts[1].charAt(0) === "−" ? "minus" : "";
                row.appendChild(what);
                row.appendChild(amount);
                sums.appendChild(row);
            });
            var good = from.closest(".good");
            good.querySelectorAll(".good-art, .good-chat").forEach(function (art) { picture.appendChild(art.cloneNode(true)); });
            picture.hidden = !picture.firstChild;
        }
        var list = document.getElementById("dlg-choices");
        var actions = document.getElementById("dlg-actions");
        list.textContent = "";
        actions.textContent = "";
        var answers = choices.filter(function (c) { return c.kind !== "cancel" && c.kind !== "wait"; });
        var wait = choices.filter(function (c) { return c.kind === "wait"; })[0];
        var cancels = choices.filter(function (c) { return c.kind === "cancel"; });
        function make(choice, className) {
            var button = document.createElement("button");
            button.type = "button";
            button.className = className;
            button.textContent = choice.label;
            // A tag after it saying which way it is from where they are (Upgrade, Downgrade; Current, greyed out), and a note on the right
            if (choice.dir) {
                var tag = document.createElement("span");
                tag.className = "dlg-tag " + choice.dir;
                tag.textContent = t(choice.dir === "up" ? "Upgrade" : choice.dir === "down" ? "Downgrade" : "Current");
                button.appendChild(tag);
                if (choice.dir === "now") { button.disabled = true; button.setAttribute("aria-current", "true"); }
            }
            if (choice.note) {
                var note = document.createElement("span");
                note.className = "dlg-note";
                note.textContent = choice.note;
                button.appendChild(note);
            }
            button.addEventListener("click", function () {
                dialog.close();
                if (choice.run) choice.run();
            });
            return button;
        }
        var single = answers.length === 1 && !wait;
        var cancel = null;
        cancels.forEach(function (c) { var made = actions.appendChild(make(c, "small dlg-cancel")); cancel = cancel || made; });
        if (single)
            actions.appendChild(make(answers[0], "small " + (answers[0].kind === "danger" ? "danger-solid" : "primary yes-solid")));
        else
            answers.forEach(function (c) { list.appendChild(make(c, "dlg-choice " + (c.kind || "go"))); });
        if (wait) actions.appendChild(make(wait, "small primary yes-solid"));
        list.hidden = single;
        actions.hidden = actions.children.length === 0;
        dialog.showModal();
        // Something that can't be undone (a ban, a delete): Cancel has the focus, so a stray Enter or Space does nothing harmful
        var danger = answers.some(function (c) { return c.kind === "danger"; });
        var first = danger && cancel ? cancel : (single || wait ? actions.lastElementChild : list.querySelector("button:not(:disabled)"));
        if (first) first.focus();
    }

    if (dialog) {
        dialog.addEventListener("click", function (event) { if (event.target === dialog) dialog.close(); });
        dialog.addEventListener("close", drawWaiting);
    }

    // data-ask="name" on a form's button: a pop-up asks for that field (data-ask-title, -label, -value, -max, -yes),
    // then the form goes with it (a loadout's name, a message to a player)
    document.addEventListener("submit", function (event) {
        var form = event.target, submitter = event.submitter;
        if (form.hasAttribute("hx-post") || !submitter || !submitter.dataset.ask || !dialog || !dialog.showModal) return;
        if (form.dataset.asked) { delete form.dataset.asked; return; }
        event.preventDefault();
        askField(form, submitter, function () {
            form.dataset.asked = "1";
            form.requestSubmit(submitter);
        });
    });

    function askField(form, submitter, send) {
        var label = document.createElement("label"), input = document.createElement("input");
        function go() {
            var field = form.querySelector("input[data-asked-field]") || document.createElement("input");
            field.type = "hidden";
            field.setAttribute("data-asked-field", "");
            field.name = submitter.dataset.ask;
            field.value = input.value.trim();
            form.appendChild(field);
            send();
        }
        ask(submitter.dataset.askTitle, "", [{ label: submitter.dataset.askYes, kind: "go", run: go }, { label: t("Cancel"), kind: "cancel" }]);
        var list = document.getElementById("dlg-choices"), yes = document.getElementById("dlg-actions").lastElementChild;
        label.className = "dlg-field";
        label.textContent = submitter.dataset.askLabel;
        input.type = "text";
        input.maxLength = +submitter.dataset.askMax || 100;
        input.value = submitter.dataset.askValue || "";
        label.appendChild(input);
        list.appendChild(label);
        list.hidden = false;
        function check() { yes.disabled = !input.value.trim(); }
        input.addEventListener("input", check);
        input.addEventListener("keydown", function (key) { if (key.key === "Enter" && !key.isComposing) { key.preventDefault(); yes.click(); } });
        check();
        input.select();
        input.focus();
    }

    // A length as a number and a unit, in minutes; Permanent is a unit with no number (0 minutes). Months are 30 days,
    // years 365. Starts at the largest unit that gives a whole number of 2 or more (43200 shows as 30 days, not 1 month)
    var UNITS = [[1, "minute", "minutes"], [60, "hour", "hours"], [1440, "day", "days"], [10080, "week", "weeks"], [43200, "month", "months"], [525600, "year", "years"]];
    function lengthPicker(minutes) {
        var box = document.createElement("span"), number = document.createElement("input"), unit = document.createElement("select");
        var start = Math.max(0, Math.floor(+minutes || 0)), pick = UNITS[0];
        box.className = "length-pick";
        number.type = "number";
        number.min = "1";
        number.max = "999";
        number.step = "1";
        number.setAttribute("aria-label", t("How long"));
        unit.setAttribute("aria-label", t("Unit"));
        UNITS.forEach(function (u) {
            var option = document.createElement("option");
            option.value = String(u[0]);
            unit.appendChild(option);
            if (start % u[0] === 0 && start / u[0] >= 2) pick = u;
        });
        var forever = document.createElement("option");
        forever.value = "0";
        forever.textContent = t("Permanent");
        unit.appendChild(forever);
        number.value = start === 0 ? "1" : String(start / pick[0]);
        unit.value = start === 0 ? "0" : String(pick[0]);
        // "1 day", "2 days": the units' names follow the number
        function names() {
            var count = Math.max(0, +number.value || 0);
            UNITS.forEach(function (u, i) { unit.options[i].textContent = tn(count, u[1], u[2]); });
            number.disabled = unit.value === "0";
        }
        number.addEventListener("input", names);
        unit.addEventListener("change", names);
        names();
        box.append(number, unit);
        var whole = function () { var n = +number.value; return n >= 1 && n <= 999 && Math.floor(n) === n; };
        return {
            el: box,
            valid: function () { return unit.value === "0" || whole(); },
            minutes: function () { return unit.value === "0" ? 0 : +number.value * +unit.value; },
            onChange: function (run) { number.addEventListener("input", run); unit.addEventListener("change", run); },
            focus: function () { (number.disabled ? unit : number).focus(); if (!number.disabled) number.select(); },
            enter: function (run) { number.addEventListener("keydown", function (key) { if (key.key === "Enter" && !key.isComposing) { key.preventDefault(); run(); } }); }
        };
    }

    // A form's data-length-field="minutes" box: the picker, keeping the hidden field beside it in minutes (Add VIP)
    function buildLengths(root) {
        (root.querySelectorAll ? root : document).querySelectorAll("[data-length-field]:not([data-built])").forEach(function (box) {
            var input = box.querySelector('input[name="' + box.dataset.lengthField + '"]'), picker = lengthPicker(box.dataset.lengthValue);
            if (!input) return;
            box.setAttribute("data-built", "");
            box.appendChild(picker.el);
            function sync() { input.value = picker.valid() ? String(picker.minutes()) : ""; }
            picker.onChange(sync);
            sync();
        });
    }
    buildLengths(document);
    document.addEventListener("htmx:load", function (event) { buildLengths(event.target); });

    // data-ask-length="minutes" on a form's button: a pop-up asks how long (the picker), then the form goes with that field in
    // minutes. With data-length-ends (when their time ends, Unix seconds) and time still left, it says how much, and the new
    // length is added to it (Add) or replaces it (Replace); otherwise it counts from now (Save)
    function askLength(form, submitter, send) {
        var field = submitter.dataset.askLength, picker = lengthPicker(submitter.dataset.lengthValue);
        var left = Math.max(0, Math.floor(((+submitter.dataset.lengthEnds || 0) * 1000 - Date.now()) / 60000));
        function go(adding) {
            var minutes = picker.minutes();
            if (adding && minutes > 0) minutes += left;
            var input = form.querySelector('input[name="' + field + '"]') || document.createElement("input");
            input.type = "hidden";
            input.name = field;
            input.value = String(minutes);
            form.appendChild(input);
            send();
        }
        // How much is left, in the largest unit that gives 2 or more: "20 hours", "12 days"
        var unit = UNITS[0];
        UNITS.forEach(function (u) { if (left >= 2 * u[0]) unit = u; });
        var amount = Math.floor(left / unit[0]), text = left > 0 && submitter.dataset.lengthWho
            ? t("{0} has {1} left.").replace("{0}", submitter.dataset.lengthWho).replace("{1}", amount + " " + tn(amount, unit[1], unit[2]))
            : submitter.dataset.confirm || "";
        ask(submitter.dataset.confirmTitle || t("How long"), text,
            [{ label: left > 0 ? t("Add") : t("Save"), kind: "go", run: function () { go(left > 0); } }, { label: t("Cancel"), kind: "cancel" }]);
        var list = document.getElementById("dlg-choices"), actions = document.getElementById("dlg-actions"), yes = actions.lastElementChild, replace = null;
        if (left > 0) {
            replace = document.createElement("button");
            replace.type = "button";
            replace.className = "small";
            replace.textContent = t("Replace");
            replace.addEventListener("click", function () { dialog.close(); go(false); });
            actions.insertBefore(replace, yes);
        }
        var row = document.createElement("div");
        row.className = "dlg-field dlg-length";
        row.appendChild(picker.el);
        list.appendChild(row);
        list.hidden = false;
        // Permanent can't be added to: only Replace then
        function check() {
            var ok = picker.valid();
            yes.disabled = !ok || (replace != null && picker.minutes() === 0);
            if (replace) replace.disabled = !ok;
        }
        picker.onChange(check);
        picker.enter(function () { var first = yes.disabled ? replace : yes; if (first && !first.disabled) first.click(); });
        check();
        picker.focus();
    }

    // Plain (non-htmx) forms: a submit button's data-confirm asks first too (the Panel page's Remove buttons)
    document.addEventListener("submit", function (event) {
        var form = event.target;
        var submitter = event.submitter;
        if (form.hasAttribute("hx-post") || form.hasAttribute("hx-get") || !submitter || !(submitter.dataset.confirm || submitter.dataset.receipt)) return;
        if (form.dataset.confirmed) { delete form.dataset.confirmed; return; }
        event.preventDefault();
        function go() { form.dataset.confirmed = "1"; form.requestSubmit(submitter); }
        var answers = [{ label: submitter.dataset.confirmYes || t("Yes"), kind: submitter.dataset.confirmDanger === "true" ? "danger" : "go", run: go }];
        // data-confirm-also: a second way to say yes, which also sends data-confirm-also-name=true (a loadout's "Save it first")
        if (submitter.dataset.confirmAlso)
            answers.unshift({ label: submitter.dataset.confirmAlso, kind: "go", run: function () {
                var also = document.createElement("input");
                also.type = "hidden";
                also.name = submitter.dataset.confirmAlsoName;
                also.value = "true";
                form.appendChild(also);
                go();
            } });
        ask(submitter.dataset.confirmTitle || t("Are you sure?"), submitter.dataset.confirm, answers.concat({ label: t("Cancel"), kind: "cancel" }), submitter);
    });

    // data-confirm-facts="server|Server|Arena\nrandom|Map|aim_map → {0}" (icon, label, value): the pop-up's lines. {0} is what's picked in data-confirm-from's field
    // and {map} the map that goes with it; a line with nothing to say is left out, and "X → X" is just X
    function pickFacts(lines, option) {
        return lines.split("\n").map(function (line) {
            var parts = line.split("|"), value = parts.slice(2).join("|")
                .split("{0}").join(option ? option.dataset.label || option.textContent.trim() : "")
                .split("{map}").join(option && option.dataset.map || "");
            var sides = value.split(" → ");
            return [parts[0], parts[1], sides.length === 2 && sides[0] === sides[1] ? sides[0] : value];
        }).filter(function (fact) { return fact[1] && fact[2]; });
    }

    // What Run now is about to do: the task as its list names it, where (not with one server: nothing to pick), and the two
    // ticks. Null when no server is ticked: the panel's own answer says so
    function taskFacts(form) {
        var fields = form.elements, text = function (field) { return field.options ? field.options[field.selectedIndex].text.trim() : field.value.trim(); };
        var task = text(fields.kind), every = fields.kind.value === "sayall";
        var picked = Array.prototype.map.call(form.querySelectorAll("#task-fields select, #task-fields input[type='text']"), text).filter(Boolean).join(" · ");
        var boxes = form.querySelectorAll("input[name='servers']"), on = form.querySelectorAll("input[name='servers']:checked");
        if (!every && boxes.length && !on.length) return null;
        var icons = { mode: "trophy", nextmode: "trophy", map: "random", setting: "check", rotation: "refresh", action: "fast", say: "chat", sayall: "chat", console: "terminal" };
        var facts = [["list", t("Task"), task]];
        if (picked) facts.push([icons[fields.kind.value] || "list", fields.target ? t("Setting") : fields.text ? t("Message") : fields.line ? t("Command") : form.querySelector("#task-fields label").firstChild.textContent.trim(), picked]);
        if (boxes.length) facts.push(["server", t("Servers"), every || on.length === boxes.length ? t("All servers") : Array.prototype.map.call(on, function (box) { return box.dataset.name; }).join(", ")]);
        if (fields.onlyPlayers.checked) facts.push(["teamplayer", t("Skips"), boxes.length ? t("Empty servers") : t("When empty")]);
        return facts;
    }

    // The server page's command address, for follow-up commands
    function send(command, values) {
        var body = document.getElementById("server-body");
        if (!body || !window.htmx) return;
        var data = values || {};
        data.command = command;
        window.htmx.ajax("POST", body.dataset.post, { target: "#toasts", swap: "beforeend", values: data });
    }

    // Every htmx request passes here first. A form's submit button can carry data-confirm (with data-confirm-title,
    // -yes, -danger); a value setting's form checks whether the chosen value turns on sv_cheats.
    document.addEventListener("htmx:confirm", function (event) {
        var trigger = event.detail.triggeringEvent;
        var submitter = trigger && trigger.submitter;
        var form = event.detail.elt;

        // htmx forgets which button was pressed once a dialog takes the focus, so keep its value in the form
        if (submitter && submitter.name && form && form.tagName === "FORM") {
            var kept = form.querySelector('input[data-submitter]');
            if (!kept) {
                kept = document.createElement("input");
                kept.type = "hidden";
                kept.setAttribute("data-submitter", "");
                form.appendChild(kept);
            }
            kept.name = submitter.name;
            kept.value = submitter.value;
        }

        if (submitter && submitter.dataset.ask && dialog && dialog.showModal) {
            event.preventDefault();
            askField(form, submitter, function () { event.detail.issueRequest(true); });
            return;
        }
        if (submitter && submitter.dataset.askLength && dialog && dialog.showModal) {
            event.preventDefault();
            askLength(form, submitter, function () { event.detail.issueRequest(true); });
            return;
        }

        var question = submitter && submitter.dataset.confirm;
        var title = submitter && submitter.dataset.confirmTitle;
        var yes = submitter && submitter.dataset.confirmYes;
        var danger = submitter && submitter.dataset.confirmDanger === "true";

        // data-confirm-from="map": the title's {0} is what's picked in that field, so the question names it
        var source = submitter && submitter.dataset.confirmFrom && form.elements[submitter.dataset.confirmFrom];
        var option = source && source.options && source.options[source.selectedIndex];
        if (option && title) title = title.split("{0}").join(option.dataset.label || option.textContent.trim());

        if (!question && form && form.dataset && form.dataset.cheatsCheck) {
            var chosen = form.querySelector("select option:checked");
            if (chosen && chosen.dataset.cheats) {
                question = t("{0} turns on sv_cheats. Every player can use cheat commands like noclip and god mode until it's turned off.").replace("{0}", chosen.value);
                title = t("Turn on sv_cheats?");
                yes = t("Turn it on");
                danger = true;
                var confirmInput = form.querySelector('input[name="confirm"]') || document.createElement("input");
                confirmInput.type = "hidden";
                confirmInput.name = "confirm";
                confirmInput.value = "true";
                form.appendChild(confirmInput);
            }
        }

        var facts = null;
        if (submitter && submitter.hasAttribute("data-confirm-task")) {
            facts = taskFacts(form);
            if (!facts) return;
        } else if (submitter && submitter.dataset.confirmFacts) {
            facts = pickFacts(submitter.dataset.confirmFacts, option);
        }

        // A task with "Also save in GameModeManager.json" ticked: say what that does to the file first (Run now and Schedule)
        if (form && form.querySelector && form.querySelector('input[name="save"]:checked')) {
            question = t("It also writes the change into GameModeManager.json on each ticked server, so it lasts after a restart. The file's comments go. A copy from before the panel's first change is kept as GameModeManager.json.before-panel.bak. A deploy that uploads its own GameModeManager.json replaces it.");
            title = t("Save to GameModeManager.json?");
            yes = submitter && submitter.classList.contains("w-later-btn") ? t("Schedule it") : t("Save it");
            danger = false;
        }

        if (!question && !facts) return;
        event.preventDefault();

        // data-confirm-choose="minutes" with data-choices="60=1 hour|1440=1 day|...": the question's buttons are the
        // choices, and the one picked fills that field (how long a ban from a report lasts)
        var field = submitter && submitter.dataset.confirmChoose;
        if (field && submitter.dataset.choices) {
            // data-choice-notes="Gold=$10 a month|..." and data-choice-dirs="Gold=up|Silver=now|...": a note on the right and an
            // arrow (up, down; now = where they are, greyed out) for some of the choices
            function byValue(text) {
                var map = {};
                (text || "").split("|").forEach(function (pair) { var at = pair.indexOf("="); if (at > 0) map[pair.slice(0, at)] = pair.slice(at + 1); });
                return map;
            }
            var notes = byValue(submitter.dataset.choiceNotes), dirs = byValue(submitter.dataset.choiceDirs);
            var buttons = submitter.dataset.choices.split("|").map(function (pair) {
                var at = pair.indexOf("="), value = pair.slice(0, at), label = pair.slice(at + 1);
                return { label: label, note: notes[value], dir: dirs[value], kind: danger ? "danger" : "go", run: function () {
                    var input = form.querySelector('input[name="' + field + '"]') || document.createElement("input");
                    input.type = "hidden";
                    input.name = field;
                    input.value = value;
                    form.appendChild(input);
                    event.detail.issueRequest(true);
                } };
            });
            buttons.push({ label: t("Cancel"), kind: "cancel" });
            ask(title || t("Are you sure?"), question, buttons);
            return;
        }

        ask(title || t("Are you sure?"), question, [
            { label: yes || t("Yes"), kind: danger ? "danger" : "go", run: function () { event.detail.issueRequest(true); } },
            { label: t("Cancel"), kind: "cancel" }
        ], null, facts);
    });

    // GameModeManager's follow-up after a setting change, the same choices its menus give
    document.body.addEventListener("followup", function (event) {
        var f = event.detail && (event.detail.kind ? event.detail : event.detail.value);
        if (!f) return;
        // The setting is saved already: what changed, when it applies, how to apply it sooner, and Undo, which sets the old value
        // again (not offered when the server couldn't say what it was). Its value was allowed before, so cheats aren't asked about
        var undo = f.from && f.from !== f.to ? [{ label: t("Undo"), kind: "cancel", run: function () {
            var back = { setting: f.setting, undo: "true", confirm: "true" };
            if (f.command === "set_setting") back.on = f.from === "On" ? "true" : "false";
            else back.value = f.from;
            send(f.command, back);
        } }] : [];
        var facts = [["check", f.settings, (f.from && f.from !== f.to ? t(f.from) + " → " : "") + t(f.to || "")], ["clock", t("Applies"), t(f.kind === "restart" ? "After a restart" : "Next round")]];
        // Only the answers this person may give (f.may...: the server refuses the others); without any, the question is only news
        if (f.kind === "restart") {
            ask(t("Setting changed"), "", undo.concat(f.mayRestart ? [
                { label: t("Restart now"), kind: "go", run: function () { send("restart_match", { settings: f.settings }); } },
                { label: t("Restart later"), kind: "cancel" }
            ] : [{ label: t("OK"), kind: "cancel" }]), null, facts);
        } else if (f.kind === "round") {
            var choices = undo.slice();
            if (f.canReplay && f.mayReplay) choices.push({ label: t("Replay round"), kind: "go", run: function () { send("replay_round"); } });
            if (f.canEndRound && f.mayEnd) choices.push({ label: t("End round"), kind: "go", run: function () { send("end_round", { settings: f.settings }); } });
            if (f.mayRestart) choices.push({ label: t("Restart match"), kind: "go", run: function () { send("restart_match", { settings: f.settings }); } });
            var sooner = choices.length > undo.length;
            choices.push({ label: sooner ? t("Wait") : t("OK"), kind: "wait" });
            ask(t("Setting changed"), "", choices, null, facts);
            // Over the choices that apply it sooner (only "Restart match" when the round can't be replayed or ended)
            if (sooner) {
                var or = document.createElement("div");
                or.className = "dlg-or";
                or.textContent = t("Apply it sooner");
                document.getElementById("dlg-choices").prepend(or);
            }
        }
    });

    // A list being sorted, paged or searched dims until the new page arrives, so a slow answer doesn't look like nothing
    document.addEventListener("htmx:beforeRequest", function (event) {
        var list = event.detail.target && event.detail.target.closest && event.detail.target.closest("[data-list]");
        if (list) list.classList.add("list-busy");
    });
    document.addEventListener("htmx:afterRequest", function (event) {
        var list = event.detail.target && event.detail.target.closest && event.detail.target.closest("[data-list]");
        if (list) list.classList.remove("list-busy");
    });

    // A player bar's fill (the server list): its share from data-fill, set through CSSOM (the CSP forbids style= attributes)
    function fillBars() {
        document.querySelectorAll("[data-fill]").forEach(function (bar) {
            var share = Math.max(0, Math.min(100, Number(bar.getAttribute("data-fill")) || 0));
            bar.style.width = share + "%";
        });
    }
    fillBars();

    // A list's appeal or report row opens its ticket; a link, button or field inside it keeps its own job
    document.addEventListener("click", function (event) {
        var row = event.target.closest && event.target.closest("tr.row-link[data-href]");
        if (!row || event.defaultPrevented || event.target.closest("a, button, summary, input, select, label")) return;   // Prevented: staff.js opened it beside the list
        if (window.getSelection && String(window.getSelection()).length > 0) return;   // Selecting text to copy it
        window.location.href = row.getAttribute("data-href");
    });

    // Text to the clipboard with a toast. Plain http (a LAN address) has no clipboard API, and some browsers refuse it:
    // the older select-and-copy then
    function copyText(text) {
        function fallback() {
            // Beside the toasts, so in the pop-up on top when one is open: behind it nothing can be selected, and the
            // browser says it copied all the same
            var area = document.createElement("textarea"), from = document.activeElement;
            area.value = text;
            area.setAttribute("readonly", "");
            area.className = "sr-copy";
            document.getElementById("toasts").parentNode.appendChild(area);
            area.focus({ preventScroll: true });
            area.select();
            var ok = false;
            try { ok = document.activeElement === area && document.execCommand("copy"); } catch (e) { ok = false; }
            area.remove();
            if (from) from.focus({ preventScroll: true });
            toast(ok ? t("Copied") : t("Couldn't copy."), ok);
        }
        if (!navigator.clipboard || !navigator.clipboard.writeText) { fallback(); return; }
        navigator.clipboard.writeText(text).then(function () { toast(t("Copied"), true); }, fallback);
    }

    // A file dragged over a file picker lights it up (dropping it is the browser's own)
    ["dragenter", "dragover"].forEach(function (type) {
        document.addEventListener(type, function (event) { if (event.target.matches && event.target.matches('input[type="file"]')) event.target.classList.add("drop"); });
    });
    ["dragleave", "drop"].forEach(function (type) {
        document.addEventListener(type, function (event) { if (event.target.matches && event.target.matches('input[type="file"]')) event.target.classList.remove("drop"); });
    });

    // A copy icon beside a value (a SteamID in a list): copies what its data-copy-text holds (data-copy, above, copies an element)
    document.addEventListener("click", function (event) {
        var button = event.target.closest && event.target.closest("[data-copy-text]");
        if (button) copyText(button.getAttribute("data-copy-text"));
    });

    // Leaving a settings form with changes not saved asks first, as GitHub's settings do. Plain POST forms only (htmx ones
    // save as they go); a form marked data-no-guard (an export) never asks. A form counts as changed only when its values
    // differ from when it was first touched: phones fire input and change with nothing changed (autofill, a list opened and
    // closed on the same choice, a form put back on Back), which asked "Leave page?" for nothing. Each form is its own: one
    // sent, or put back as it was, leaves the others' changes to ask about
    var unsaved = new Set(), before = new WeakMap();
    function guarded(form) { return form && form.matches("main form[method=post]:not([hx-post]):not([data-no-guard])"); }
    function values(form) {
        var out = [];
        new FormData(form).forEach(function (value, key) { out.push(key + "=" + (typeof value === "string" ? value : value.name + ":" + value.size)); });
        return out.join("&");
    }
    document.addEventListener("focusin", function (event) {   // Before anything is typed or picked: the values as they were
        var form = event.target.form;
        if (guarded(form) && !before.has(form)) before.set(form, values(form));
    }, true);
    function check(event) {
        var form = event.target.form;
        if (!guarded(form) || !before.has(form)) return;   // Changed without being touched (autofill on load): not the person's edit
        if (values(form) !== before.get(form)) unsaved.add(form);
        else unsaved.delete(form);
    }
    document.addEventListener("input", check);
    document.addEventListener("change", check);
    // Sent: its own changes are on their way. A submit that a confirm pop-up or a check stopped isn't (defaultPrevented, read
    // once every handler has had its say); a cancelled one keeps its warning. A second press before the answer is there (a
    // double click) sends nothing: a report would go in twice
    var leaving = null, sending = null;
    window.addEventListener("submit", function (event) {
        var form = event.target;
        if (!event.defaultPrevented && form === sending) event.preventDefault();
        leaving = event.defaultPrevented ? null : form;
        if (leaving && form.method === "post" && (!form.matches("[data-no-guard]") || form.enctype === "multipart/form-data")) {   // Restore too, an upload
            sending = form;
            window.setTimeout(function () { if (sending === form) sending = null; }, 10000);
        }
    });
    window.addEventListener("pageshow", function () { sending = null; });
    window.addEventListener("beforeunload", function (event) {
        var sent = leaving, left = false;
        leaving = null;
        if (sent && sent.method === "get" && sent.matches("[data-no-guard]")) return;   // A download: the page stays, and so does what was typed
        unsaved.forEach(function (form) { if (form !== sent && document.contains(form) && values(form) !== before.get(form)) left = true; });
        if (!left) return;
        sending = null;   // They may stay, and press Save again
        event.preventDefault();
        event.returnValue = "";
    });

    // ---------- 2d. The look: each person's theme, and Site settings' preview ----------

    // The theme button in the header
    (function () {
        var picks = document.querySelectorAll("[data-look-theme]");
        if (!window.GmmLook) return;
        function show() {
            var dark = document.documentElement.dataset.theme !== "light";
            picks.forEach(function (one) { one.setAttribute("aria-checked", dark ? "true" : "false"); });
        }
        picks.forEach(function (one) { one.addEventListener("click", window.GmmLook.flip); });
        document.addEventListener("gmm-theme", show);   // Pressed here, or the system changed
        show();
    })();

    // ---------- Header: "scrolled" on the page once it's off the top, so light mode's header can lift off what slides under it ----------

    (function () {
        var root = document.documentElement;
        var mark = function () { root.classList.toggle("scrolled", window.scrollY > 0); };
        window.addEventListener("scroll", mark, { passive: true });
        mark();
    })();

    // ---------- 2e. Details pop-up (Bans): one record in full, from the row's data-details ----------

    (function () {
        var dialog = document.getElementById("details-dlg");
        if (!dialog) return;
        var title = document.getElementById("details-title");
        var list = document.getElementById("details-list");
        var profile = document.getElementById("details-profile");
        var steam = document.getElementById("details-steam");
        var leetify = document.getElementById("details-leetify");
        var face = document.getElementById("details-face"), letter = document.getElementById("details-letter");
        var staffView = document.getElementById("details-staff");
        // It didn't load: their letter, as below (the picture stays for the next record)
        if (face && letter) face.addEventListener("error", function () { face.hidden = true; letter.hidden = false; });
        document.addEventListener("click", function (event) {
            var button = event.target.closest && event.target.closest("[data-details]");
            if (!button) return;
            var record;
            try { record = JSON.parse(button.dataset.details); } catch (e) { return; }
            title.textContent = record.title || "";
            // Their picture by the name, as on every player card: Steam's, else their first letter
            if (face && letter) {
                face.hidden = !record.avatar;
                if (record.avatar) face.src = record.avatar; else face.removeAttribute("src");
                letter.hidden = !!record.avatar;
                // As Avatar.Letter and Avatar.Tone: "?" for a name that's only digits (a SteamID), the tone from the SteamID
                var first = (record.title || "").match(/[\p{L}\p{N}]/u);
                letter.textContent = !first || /^[\d\s]*$/.test(record.title || "") ? "?" : first[0].toUpperCase();
                letter.className = "avatar letter" + (/^\d{17}$/.test(record.steamid || "") ? " tone-" + (Number(record.steamid.slice(-3)) % 8) : "");
            }
            // The copy icon copies their SteamID (the copy icons' own handler, above), and shows it on hover
            var copy = document.getElementById("details-copy");
            if (copy) { copy.setAttribute("data-copy-text", record.steamid || ""); copy.title = copy.getAttribute("aria-label") + " · " + (record.steamid || ""); copy.hidden = !record.steamid; }
            list.textContent = "";
            (record.rows || []).forEach(function (pair) {
                if (!pair[1]) return;
                var term = document.createElement("dt");
                term.textContent = pair[0];
                var value = document.createElement("dd");
                if (pair[2]) {
                    var dot = document.createElement("span");   // A status: the coloured dot, as in the table
                    dot.className = "ind " + pair[2];
                    dot.textContent = pair[1];
                    value.appendChild(dot);
                } else {
                    value.textContent = pair[1];
                }
                list.appendChild(term);
                list.appendChild(value);
            });
            var id = /^7656119\d{10}$/.test(record.steamid || "") ? record.steamid : null;
            steam.hidden = leetify.hidden = !id;
            // The name opens the public profile, when there is one (Off: no public profiles on this site)
            if (id && !profile.dataset.off) profile.href = "/u/" + id; else profile.removeAttribute("href");
            if (id) {
                steam.href = "https://steamcommunity.com/profiles/" + id;
                leetify.href = "https://leetify.com/app/profile/" + id;
            }
            // Staff: their player page (bans, notes, Act), beside Steam and Leetify
            if (staffView) { staffView.hidden = !id; if (id) staffView.href = "/players/" + id; }
            // An Admin list's row: its actions, copied from the row and made live, so a phone needs nothing else. Picking one
            // closes the pop-up once its own question (if any) is answered and it's sent
            var acts = document.getElementById("details-acts");
            if (acts) {
                acts.textContent = "";
                var source = button.closest("td") && button.closest("td").querySelector(".acts-list");
                // Coloured as the pop-ups' own buttons: green for what lifts a sanction, red for what's risky (as in the row)
                if (source) source.querySelectorAll("form").forEach(function (form) {
                    var copy = form.cloneNode(true), act = copy.querySelector('input[name="action"]'), go = copy.querySelector("button");
                    if (go && act && /^un(ban|mute|gag|silence)$/.test(act.value)) go.classList.add("primary", "yes-solid");
                    else if (go && go.classList.contains("danger")) { go.classList.remove("danger"); go.classList.add("danger-solid"); }
                    acts.appendChild(copy);
                });
                acts.hidden = !acts.firstChild;
                if (acts.firstChild && window.htmx) window.htmx.process(acts);
            }
            dialog.showModal();
        });
        document.body.addEventListener("htmx:beforeRequest", function (event) {
            if (dialog.open && event.target.closest && event.target.closest("#details-acts")) dialog.close();
        });
        document.getElementById("details-close").addEventListener("click", function () { dialog.close(); });
        dialog.addEventListener("click", function (event) { if (event.target === dialog) dialog.close(); });   // A click outside
    })();

    // ---------- 2f. Pop-ups drawn by the page (a report or appeal on the profile): data-dlg opens, data-dlg-close shuts ----------

    document.addEventListener("click", function (event) {
        var opener = event.target.closest && event.target.closest("[data-dlg]");
        if (opener) {
            var target = document.getElementById(opener.dataset.dlg);
            // A pop-up inside a hidden tab (the banner's pencil opens one from the Profile tab) can't draw there: it moves to the page first
            if (target && target.showModal && target.closest(".pane") && !target.closest(".pane").offsetParent) document.body.appendChild(target);
            if (target && target.showModal) target.showModal();
            return;
        }
        var closer = event.target.closest && event.target.closest("[data-dlg-close]");
        if (closer && closer.closest("dialog")) { closer.closest("dialog").close(); return; }
        // A click outside, begun there too: letting go of the mouse there after selecting text isn't one. Not the new token's
        // pop-up: it's shown once, and only its button closes it
        if (event.target === pressed && event.target.matches && event.target.matches("dialog.ticket-dlg:not([data-dlg-open])")) event.target.close();
    });
    var pressed = null;
    document.addEventListener("pointerdown", function (event) { pressed = event.target; }, true);

    // A pop-up the page wants open as it loads (a new server's token, shown once)
    Array.prototype.forEach.call(document.querySelectorAll("dialog[data-dlg-open]"), function (dialog) {
        if (dialog.showModal) dialog.showModal();
    });

    // A colour picker's hex code beside it (a community link's Edit pop-up)
    document.addEventListener("input", function (event) {
        var id = event.target.dataset && event.target.dataset.colourCode;
        var code = id && document.getElementById(id);
        if (code) code.textContent = event.target.value;
    });

    // ---------- 3. Backdrop ----------

    var bg = document.getElementById("bg");
    var still = document.getElementById("bg-still");
    var video = document.getElementById("bg-video");
    var canvas = document.getElementById("bg-dust");
    var band = document.querySelector(".home-band-back");   // The Servers page's carousel: the same motion and dust, in a band
    var choices = [];
    try { choices = JSON.parse(bg ? bg.dataset.backgrounds : "[]"); } catch (e) { choices = []; }

    // Motion: each viewer's own pick, else the site's (Site settings).
    // Without a pick, a device that asks for less motion gets a still backdrop
    var calm = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    var motion = load("gmm.motion") ? load("gmm.motion") === "on" : !calm && !((bg || band) && (bg || band).dataset.motion === "off");
    // The page's kind: "map" (a server's pages: its map's scene), "pick" (the viewer's own pick, else the site's
    // default) or "player". Without a scene it's the lit room in the accent colour, with the dust
    var scenery = document.documentElement.dataset.scenery || "";
    var choice = load("gmm.bg") || "";
    if (choice === "auto") choice = "";   // Older versions' "by map"
    var shown;   // The scene on screen; null for the lit room

    function find(id) {
        for (var i = 0; i < choices.length; i++) if (choices[i].id === id) return choices[i];
        return null;
    }

    // Like CS2's menu, a server's page shows the scene of the map it's playing: the background named after it. Null: none
    function resolve() {
        var own = find(choice) || find(bg.dataset.default || "");
        if (scenery === "player") return choices[0] || null;   // A profile: the one its player picked
        if (scenery === "site") return find(bg.dataset.default || "");   // A profile without one: the site's, the same for every visitor
        if (scenery !== "map") return own;
        var onScreen = document.querySelector(".info-banner[data-map], .sv-banner[data-map]");
        var map = ((onScreen && onScreen.dataset.map) || "").toLowerCase();
        for (var i = 0; map && i < choices.length; i++) if ((choices[i].map || "").toLowerCase() === map) return choices[i];
        return own;
    }

    // A video only where it's worth its weight: motion on, data not being saved, a screen bigger than a phone's. Else the
    // same map's picture, or the lit room
    var lean = !!(navigator.connection && navigator.connection.saveData) || window.matchMedia("(prefers-reduced-data: reduce), (max-width: 640px)").matches;
    function playable(next) {
        if (!next || next.kind !== "video" || (motion && !lean)) return next;
        var map = (next.map || "").toLowerCase();
        for (var i = 0; map && i < choices.length; i++) if (choices[i].kind === "still" && (choices[i].map || "").toLowerCase() === map) return choices[i];
        return null;
    }

    function apply() {
        document.documentElement.classList.toggle("no-motion", !motion);   // On plain pages too: map tiles move as well
        document.documentElement.classList.toggle("motion", motion);   // Motion turned on by hand: site.css lets the backdrop move even where the device asks for less
        if (!bg) return;
        var next = playable(resolve()), kind = next ? next.kind : "";
        if (shown !== undefined && (next && next.id) === (shown && shown.id)) { syncVideo(); return; }
        shown = next;

        bg.classList.toggle("has-scenes", !!next && kind !== "room");
        if (kind === "room") document.documentElement.setAttribute("data-room", next.map);   // A drawn room: site.css lights it
        else document.documentElement.removeAttribute("data-room");
        still.hidden = kind !== "still";
        video.hidden = kind !== "video";
        if (kind === "still") still.style.backgroundImage = 'url("' + next.url + '")';
        if (scenery !== "player") save("gmm.bg.shown." + scenery, kind === "still" ? next.url : kind === "room" ? "room:" + next.map : "");   // appearance.js preloads it on the next page like this
        if (kind === "video") {
            video.src = next.url;
        } else {
            video.removeAttribute("src");
            video.load();
        }
        syncVideo();
        renderOptions();
    }

    function syncVideo() {
        if (video.hidden || !video.getAttribute("src")) return;
        if (motion) {
            var playing = video.play();
            if (playing && playing.catch) playing.catch(function () { });
        } else {
            video.pause();
        }
    }

    // ---------- The picker ----------

    var button = document.getElementById("bg-button");
    var menu = document.getElementById("bg-menu");
    var options = document.getElementById("bg-options");
    // The footer sits at the end of the page: as it scrolls into view, lift the button by as much of it as shows
    var picker = button && button.closest(".bg-picker"), foot = document.querySelector(".site-foot");
    if (picker && foot) {
        var lift = function () {
            var shown = Math.max(0, window.innerHeight - foot.getBoundingClientRect().top);
            picker.style.setProperty("--foot-lift", Math.min(shown, foot.offsetHeight) + "px");
        };
        window.addEventListener("scroll", lift, { passive: true });
        window.addEventListener("resize", lift);
        window.addEventListener("load", lift);   // Again once pictures and fonts have settled the page's height
        lift();
    }

    function option(id, name, note) {
        var item = document.createElement("button");
        item.type = "button";
        item.className = "bg-option";
        item.setAttribute("role", "option");
        item.setAttribute("aria-selected", choice === id ? "true" : "false");
        item.dataset.choice = id;
        var label = document.createElement("span");
        label.textContent = name;
        item.appendChild(label);
        if (note) {
            var small = document.createElement("small");
            small.textContent = note;
            item.appendChild(small);
        }
        return item;
    }

    function renderOptions() {
        if (!options) return;
        options.textContent = "";
        options.appendChild(option("", t("Default")));
        choices.forEach(function (c) {
            options.appendChild(option(c.id, c.name, c.kind === "video" ? t("video") : c.scene || c.kind === "room" ? "" : t("yours")));
        });
    }

    if (button && menu) {
        // Up, Down, Home and End move between the choices, as in any list of options
        if (options) options.addEventListener("keydown", function (event) {
            var all = [].slice.call(options.querySelectorAll(".bg-option")), at = all.indexOf(document.activeElement);
            var to = { ArrowDown: Math.min(at + 1, all.length - 1), ArrowUp: Math.max(at - 1, 0), Home: 0, End: all.length - 1 }[event.key];
            if (at < 0 || to === undefined) return;
            event.preventDefault();
            all[to].focus();
        });
        button.addEventListener("click", function () {
            var open = menu.hidden;
            menu.hidden = !open;
            button.setAttribute("aria-expanded", open ? "true" : "false");
            if (open) renderOptions();
        });
        document.addEventListener("click", function (event) {
            if (!menu.hidden && !event.target.closest(".bg-picker")) {
                menu.hidden = true;
                button.setAttribute("aria-expanded", "false");
            }
        });
        document.addEventListener("keydown", function (event) {
            if (event.key === "Escape" && !menu.hidden) {
                menu.hidden = true;
                button.setAttribute("aria-expanded", "false");
                button.focus();
            }
        });
        if (options) options.addEventListener("click", function (event) {
            var item = event.target.closest(".bg-option");
            if (!item) return;
            choice = item.dataset.choice;
            save("gmm.bg", choice);
            shown = undefined;
            apply();
            // Picked, so the menu closes, and the keyboard is back on its button
            menu.hidden = true;
            button.setAttribute("aria-expanded", "false");
            button.focus();
        });
    }

    // Motion (_LookPicks), in the background menu
    var motionSwitches = document.querySelectorAll("[data-look-motion]");
    function showMotion() {
        motionSwitches.forEach(function (one) {
            one.classList.toggle("on", motion);
            one.setAttribute("aria-checked", motion ? "true" : "false");
        });
    }
    motionSwitches.forEach(function (one) {
        one.addEventListener("click", function () {
            motion = !motion;
            save("gmm.motion", motion ? "on" : "off");
            apply();
            showMotion();
            dust.toggle();
        });
    });
    showMotion();

    // ---------- Dust drifting through the light ----------

    var dust = (function () {
        var context = canvas ? canvas.getContext("2d") : null;
        var motes = [];
        var running = false;
        var last = 0;
        var seen = !band;   // The band's dust only moves while the band is in the window

        function size() {
            var ratio = Math.min(window.devicePixelRatio || 1, 2);
            canvas.width = Math.floor(window.innerWidth * ratio);
            canvas.height = Math.floor(window.innerHeight * ratio);
            context.setTransform(ratio, 0, 0, ratio, 0, 0);
        }

        function seed() {
            var count = Math.round(Math.min(90, window.innerWidth * window.innerHeight / 16000));
            motes = [];
            for (var i = 0; i < count; i++) {
                motes.push({
                    x: Math.random() * window.innerWidth,
                    y: Math.random() * window.innerHeight,
                    r: 0.6 + Math.random() * 1.8,
                    vx: 4 + Math.random() * 10,          // pixels a second, drifting right like the camera's light
                    vy: -3 + Math.random() * 6,
                    a: 0.12 + Math.random() * 0.4,
                    t: Math.random() * Math.PI * 2
                });
            }
        }

        function frame(now) {
            if (!running) return;
            var dt = Math.min(0.05, (now - last) / 1000 || 0);
            last = now;
            var w = window.innerWidth, h = window.innerHeight;
            context.clearRect(0, 0, w, h);
            // Only in the drawn rooms (Default, Smoke, Plain): a map picture or video has its own light, so none over it, and
            // it only looks once a second whether that's still so
            if (bg && bg.classList.contains("has-scenes")) { wait = window.setTimeout(function () { next = window.requestAnimationFrame(frame); }, 1000); return; }
            // Warm on a dark scene. In the light theme's pale room pure white at full strength, a little larger: dust catching the light
            var day = document.documentElement.getAttribute("data-theme") === "light";
            var colour = day ? "rgba(255, 255, 255, " : "rgba(255, 214, 160, ";
            for (var i = 0; i < motes.length; i++) {
                var m = motes[i];
                m.t += dt * 0.6;
                m.x += (m.vx + Math.sin(m.t) * 3) * dt;
                m.y += (m.vy + Math.cos(m.t * 0.8) * 2) * dt;
                if (m.x > w + 10) m.x = -10;
                if (m.y < -10) m.y = h + 10;
                if (m.y > h + 10) m.y = -10;
                var alpha = day ? 1 : m.a * (0.75 + Math.sin(m.t * 1.7) * 0.25), r = day ? m.r * 1.2 : m.r;
                context.beginPath();
                context.fillStyle = colour + alpha.toFixed(3) + ")";
                context.arc(m.x, m.y, r, 0, Math.PI * 2);
                context.fill();
            }
            next = window.requestAnimationFrame(frame);
        }

        function start() {
            if (!context || running || !motion || !seen || document.hidden) return;
            running = true;
            last = performance.now();
            next = window.requestAnimationFrame(frame);
        }

        // The frame already asked for goes too: left, it would run beside the next start's, one more with every return to the tab
        var next = 0, wait = 0;
        function stop() {
            running = false;
            window.cancelAnimationFrame(next);
            window.clearTimeout(wait);
            if (context) context.clearRect(0, 0, canvas.width, canvas.height);
        }

        if (context) {
            size();
            seed();
            window.addEventListener("resize", function () { size(); seed(); });
            if (band) new IntersectionObserver(function (now) { seen = now[now.length - 1].isIntersecting; if (seen) start(); else stop(); }).observe(band.parentNode);
            // No drawing while the tab is in the background
            document.addEventListener("visibilitychange", function () { if (document.hidden) stop(); else start(); });
        }

        return {
            start: start,
            toggle: function () { if (motion) start(); else stop(); }
        };
    })();

    // ---------- The Servers page's carousel (_HomeCarousel) ----------

    // The slides take turns, 8 seconds each: not while the pointer or the keyboard is on them, while they're out of view or
    // without motion. The arrows and a swipe turn them too, and that slide gets its full time
    (function () {
        var box = band && band.parentNode, arrows = box ? box.querySelectorAll(".band-arrow") : [];
        if (arrows.length < 2) return;
        var slides = box.querySelectorAll(".band-slide"), at = 0, held = false, seen = false, from = null, timer = 0;

        function show(next) {
            at = (next + slides.length) % slides.length;
            slides.forEach(function (one, i) { one.classList.toggle("on", i === at); });
            window.clearInterval(timer);
            if (motion) timer = window.setInterval(turn, 8000);
        }

        function turn() {
            var reading = held || box.contains(document.activeElement) && document.activeElement.matches(":focus-visible");
            if (seen && !reading && !document.hidden) show(at + 1);
        }

        arrows.forEach(function (one, i) {
            one.hidden = false;
            one.addEventListener("click", function () { show(at + (i ? 1 : -1)); });
        });
        box.addEventListener("pointerenter", function (e) { if (e.pointerType === "mouse") held = true; });
        box.addEventListener("pointerleave", function () { held = false; });
        box.addEventListener("touchstart", function (e) { from = e.touches.length === 1 ? e.touches[0] : null; }, { passive: true });
        box.addEventListener("touchend", function (e) {
            var to = e.changedTouches[0], x = from ? to.clientX - from.clientX : 0;
            if (Math.abs(x) > 40 && Math.abs(x) > 2 * Math.abs(to.clientY - from.clientY)) show(at + (x < 0 ? 1 : -1));
            from = null;
        }, { passive: true });
        new IntersectionObserver(function (now) { seen = now[now.length - 1].isIntersecting; }).observe(box);
        show(0);
    })();

    // ---------- Skins: the preview follows the pick, the wear slider follows its number, and 3D loads when it's opened ----------

    (function () {
        var form = document.getElementById("skin-form");
        if (!form) return;
        var image = document.getElementById("skin-image"), name = document.getElementById("skin-name"), plain = image.src;
        var slide = document.getElementById("skin-slide"), wear = form.elements.wear, grade = document.getElementById("skin-grade");
        var mode = document.getElementById("skin-mode"), room = document.getElementById("skin-3d"), note = document.getElementById("skin-note");
        var deep = false, viewer = null, changed = false, shape = null;

        var save = form.querySelector(".skin-bar .primary");

        function picked() { return form.querySelector("input[name='paint']:checked"); }
        function canSave() { if (save) save.disabled = !picked(); }   // Nothing to save until a skin is picked
        canSave();

        // The game's own steps between its names for wear, inside what the picked finish can have (its data-min, data-max:
        // SkinFloats.cs); a finish that can't be Factory New starts its slider at its own least wear
        function showWear() {
            var pick = picked(), low = pick && pick.dataset.min ? +pick.dataset.min : 0, high = pick && pick.dataset.max ? +pick.dataset.max : 1;
            slide.min = wear.min = low;
            slide.max = wear.max = high;
            var typed = parseFloat(wear.value), value = Math.min(high, Math.max(low, isNaN(typed) ? low : typed));

            slide.value = value;
            grade.textContent = slide.dataset.grades.split("|")[[0.07, 0.15, 0.38, 0.45].filter(function (step) { return value >= step; }).length];
            if (shape) shape.wear(value);
        }
        slide.hidden = false;
        slide.addEventListener("input", function () { wear.value = slide.value; showWear(); });
        wear.addEventListener("input", showWear);
        // Out of the finish's range: brought in once they're done typing, or when another finish is picked
        function fitWear() { var typed = parseFloat(wear.value), low = +slide.min, high = +slide.max; if (!isNaN(typed) && (typed < low || typed > high)) wear.value = Math.min(high, Math.max(low, typed)); }
        wear.addEventListener("change", fitWear);
        showWear();

        function flat(text) {
            room.hidden = true;
            image.hidden = false;
            note.textContent = text;
        }
        function show() {
            var pick = picked(), card = pick && pick.closest(".skin"), picture = card && card.querySelector("img");
            if (card) name.textContent = card.querySelector("b").textContent;
            image.src = picture ? picture.src : plain;
            canSave();
            if (!mode) return;
            if (!deep) { flat(""); return; }
            var flags = pick ? pick.dataset.flags : "0";
            if (!flags) { flat(note.dataset.none); return; }
            note.textContent = note.dataset.loading;
            if (!viewer) viewer = import("/js/skins3d.js?" + build).then(function (code) { return code.create(room, form.dataset.source, form.dataset.model, form.dataset.cloth === "true"); });
            viewer.then(async function (view) {
                if (!await view.show(pick ? +pick.value : 0, +flags) || !deep || picked() !== pick) return;
                image.hidden = true;
                room.hidden = false;
                view.fit();
                shape = view;
                showWear();
                note.textContent = note.dataset.about;
            }).catch(function () {
                if (!room.firstChild) viewer = null;   // Never opened: the next try starts again
                if (deep && picked() === pick) flat(note.dataset.failed);
            });
        }
        if (mode && form.dataset.model) {
            mode.hidden = false;
            mode.addEventListener("click", function (event) {
                var button = event.target.closest("button");
                if (!button) return;
                deep = button.dataset.mode === "3d";
                mode.querySelectorAll("button").forEach(function (one) {
                    one.classList.toggle("on", one === button);
                    one.setAttribute("aria-pressed", one === button ? "true" : "false");
                });
                show();
            });
        }

        // Stickers and the charm: a click on a slot opens the pop-up to pick, adjust or remove what's in it. A sticker's value
        // is id;x;y;wear;scale;rotation, a charm's id;x;y;z;seed, as SkinExtras.cs has them
        var slots = (function () {
            var box = document.getElementById("skin-slots"), popup = document.getElementById("extra-dlg");
            if (!box || !popup) return null;
            var stickers = form.elements.stickers, charm = form.elements.charm, have = {}, at = null, asked = 0, timer = 0;
            var grid = document.getElementById("extra-grid"), search = document.getElementById("extra-search"), now = document.getElementById("extra-now");

            function read(json) { try { return JSON.parse(json || "null"); } catch (e) { return null; } }
            function load(list, one) {
                have = {};
                (read(list) || []).forEach(function (sticker, slot) { if (sticker) have[slot] = sticker; });
                if (read(one)) have.charm = read(one);
                draw();
            }
            function draw() {
                stickers.value = [0, 1, 2, 3, 4].map(function (slot) { return have[slot] ? have[slot].value : ""; }).join("|");
                charm.value = have.charm ? have.charm.value : "";
                box.querySelectorAll(".slot").forEach(function (button) {
                    var extra = have[button.dataset.slot];
                    var label = button.dataset.slot === "charm" ? box.dataset.charm : box.dataset.sticker + " " + (+button.dataset.slot + 1);
                    button.textContent = extra ? "" : "+";
                    button.title = extra ? label + " · " + extra.name : label;
                    button.setAttribute("aria-label", button.title);
                    if (extra) {
                        var picture = document.createElement("img");
                        picture.src = extra.image;
                        picture.alt = "";
                        button.appendChild(picture);
                    }
                });
            }
            function detail() {
                var extra = have[at], kind = at === "charm" ? "charm" : "sticker";
                document.getElementById("extra-title").textContent = kind === "charm" ? box.dataset.charm : box.dataset.sticker + " " + (+at + 1);
                document.getElementById("extra-remove").hidden = !extra;
                document.getElementById("extra-all").hidden = !extra || kind === "charm";
                now.hidden = !extra;
                if (extra) {
                    var parts = extra.value.split(";");
                    now.querySelector("img").src = extra.image;
                    now.querySelectorAll("[data-for]").forEach(function (part) { part.hidden = part.dataset.for !== kind; });
                    now.querySelectorAll("[data-for='" + kind + "'] input").forEach(function (input) {
                        input.value = parts[+input.dataset.part];
                        input.nextElementSibling.textContent = +parts[+input.dataset.part];
                    });
                }
                var id = extra ? extra.value.split(";")[0] : "";
                grid.querySelectorAll(".extra").forEach(function (button) {
                    button.classList.toggle("on", button.dataset.id === id);
                    button.setAttribute("aria-pressed", button.dataset.id === id ? "true" : "false");
                });
            }
            // The list comes a page at a time; only the latest question's answer is used
            function find(from) {
                var turn = ++asked;
                fetch(box.dataset.url + "&kind=" + (at === "charm" ? "charm" : "sticker") + "&from=" + from + "&search=" + encodeURIComponent(search.value.trim())).then(function (answer) {
                    if (!answer.ok) throw new Error();
                    return answer.text();
                }).then(function (html) {
                    if (turn !== asked) return;
                    var more = grid.querySelector(".extra-more"), had = from === 1 ? 0 : grid.querySelectorAll(".extra").length;
                    if (from === 1) { grid.textContent = ""; grid.scrollTop = 0; } else if (more) more.remove();
                    grid.insertAdjacentHTML("beforeend", html);
                    detail();
                    // Show more is gone: on to the first one it brought
                    var next = had && lostFocus() && grid.querySelectorAll(".extra")[had];
                    if (next) next.focus({ preventScroll: true });
                }).catch(function () {
                    var more = grid.querySelector(".extra-more");
                    if (turn !== asked) return;
                    if (from === 1) { grid.textContent = grid.dataset.failed; return; }
                    if (!more) return;
                    more.disabled = false;
                    if (lostFocus()) more.focus({ preventScroll: true });
                });
            }
            function edited() { changed = true; draw(); detail(); }

            box.addEventListener("click", function (event) {
                var button = event.target.closest(".slot");
                if (!button) return;
                at = button.dataset.slot;
                search.value = "";
                grid.textContent = "";
                detail();
                popup.showModal();
                find(1);
            });
            search.addEventListener("input", function () { clearTimeout(timer); timer = setTimeout(function () { find(1); }, 300); });
            grid.addEventListener("click", function (event) {
                var more = event.target.closest(".extra-more"), pick = event.target.closest(".extra");
                if (more) { more.disabled = true; find(+more.dataset.from); return; }
                if (!pick) return;
                // Another one in a filled slot keeps where the last one was
                var rest = have[at] ? have[at].value.split(";").slice(1) : at === "charm" ? [0, 0, 0, 0] : [0, 0, 0, 1, 0];
                have[at] = { value: [pick.dataset.id].concat(rest).join(";"), name: pick.dataset.name, image: pick.dataset.image };
                edited();
            });
            now.addEventListener("input", function (event) {
                var parts = have[at].value.split(";");
                parts[+event.target.dataset.part] = event.target.value;
                have[at].value = parts.join(";");
                edited();
            });
            document.getElementById("extra-remove").addEventListener("click", function () {
                delete have[at];
                edited();
                document.getElementById("extra-done").focus();   // Remove is gone with it
            });
            document.getElementById("extra-all").addEventListener("click", function () {
                [0, 1, 2, 3, 4].forEach(function (slot) { if (slot !== +at) have[slot] = Object.assign({}, have[at]); });
                edited();
            });
            document.getElementById("extra-done").addEventListener("click", function () { popup.close(); });
            popup.addEventListener("click", function (event) { if (event.target === popup) popup.close(); });
            load(stickers.dataset.state, charm.dataset.state);
            return { load: load };
        })();

        // Another team shows what that team has, unless something was already changed for it
        form.addEventListener("change", function (event) {
            var input = event.target;
            if (input.name === "paint") { show(); showWear(); fitWear(); }
            if (input.name !== "team") { changed = true; return; }
            if (changed || !input.dataset.paint) return;
            var own = form.querySelector("input[name='paint'][value='" + input.dataset.paint + "']");
            if (own) own.checked = true;
            wear.value = input.dataset.wear;
            form.elements.seed.value = input.dataset.seed;
            if (form.elements.nametag) form.elements.nametag.value = input.dataset.nametag;
            if (form.elements.stattrak) form.elements.stattrak.checked = input.dataset.stattrak === "true";
            if (slots) slots.load(input.dataset.stickers, input.dataset.charm);
            showWear();
            show();
        });
    })();

    // On a phone the weapon kinds, and loadouts, scroll sideways: start at the shown one
    (function () {
        var on = document.querySelector(".skin-group.on, .loadout.on");
        if (on) on.parentNode.scrollLeft = on.offsetLeft - (on.parentNode.clientWidth - on.offsetWidth) / 2;
    })();

    // Search in the middle of the screen: the header's icon or Ctrl+K opens it; Escape or a click outside closes it. No
    // one-letter shortcut: speech input types letters, and people who use it couldn't turn it off
    (function () {
        var dialog = document.getElementById("search-dlg");
        var box = document.getElementById("palette-input");
        if (!dialog || !box || !dialog.showModal) return;
        function open() {
            if (!dialog.open) dialog.showModal();
            box.focus();
            box.select();
        }
        var button = document.getElementById("search-open");
        if (button) button.addEventListener("click", open);
        dialog.addEventListener("click", function (event) { if (event.target === dialog) dialog.close(); });
        document.addEventListener("keydown", function (event) {
            if (event.key === "k" && (event.ctrlKey || event.metaKey)) {
                event.preventDefault();
                open();
            }
        });
        box.addEventListener("keydown", function (event) {
            // A search box's first Escape only clears its text: here it closes the pop-up straight away
            if (event.key === "Escape") { event.preventDefault(); dialog.close(); return; }
            // Up and Down pick a result; Enter opens the picked one, or the first when none is
            var hits = [].slice.call(document.querySelectorAll("#search-results .search-hit"));
            var at = hits.findIndex(function (h) { return h.classList.contains("on"); });
            if (event.key === "ArrowDown" || event.key === "ArrowUp") {
                if (!hits.length) return;
                event.preventDefault();
                at = event.key === "ArrowDown" ? Math.min(hits.length - 1, at + 1) : Math.max(0, at - 1);
                mark(hits, at);
                hits[at].scrollIntoView({ block: "nearest" });
            }
            if (event.key === "Enter") {
                event.preventDefault();
                enter = at < 0 && box.value !== shown;   // Typed on since: the first of the new ones, once they're here
                var pick = hits[at >= 0 ? at : 0];
                if (pick && !enter) location.href = pick.getAttribute("href");
            }
        });
        var shown = "", enter = false;   // What the results are for
        box.addEventListener("input", function () { enter = false; mark([], -1); });   // A result picked for the words before isn't picked any more
        document.addEventListener("htmx:beforeRequest", function (event) { if (event.detail.elt === box) box.dataset.asked = box.value; });
        // The mouse takes over from the arrow keys, so two results are never marked at once
        dialog.addEventListener("mousemove", function (event) {
            var hit = event.target.closest(".search-hit"), on = dialog.querySelector(".search-hit.on");
            if (hit && on && on !== hit) mark([], -1);
        });
        // For screen readers the box is a combobox over a list box of the results: the one picked with the arrows is read
        // out (aria-activedescendant), and so is how many there are, or the hint when there are none
        var results = document.getElementById("search-results"), count = document.getElementById("search-count");
        function mark(hits, at) {
            if (!results) return;
            [].forEach.call(results.querySelectorAll(".search-hit"), function (h) { var on = h === hits[at]; h.classList.toggle("on", on); h.setAttribute("aria-selected", on ? "true" : "false"); });
            if (hits[at]) box.setAttribute("aria-activedescendant", hits[at].id); else box.removeAttribute("aria-activedescendant");
        }
        document.addEventListener("htmx:afterSwap", function (event) {
            if (!results || event.detail.target !== results) return;
            var hits = [].slice.call(results.querySelectorAll(".search-hit"));
            shown = box.dataset.asked || "";
            if (enter && hits.length && shown === box.value) { location.href = hits[0].getAttribute("href"); return; }
            hits.forEach(function (h, i) { h.id = "search-hit-" + i; h.setAttribute("role", "option"); });
            if (hits.length) { results.setAttribute("role", "listbox"); results.setAttribute("aria-label", t("Search")); }
            else { results.removeAttribute("role"); results.removeAttribute("aria-label"); }
            box.setAttribute("aria-expanded", hits.length ? "true" : "false");
            mark(hits, -1);
            var hint = results.querySelector(".search-hint");
            if (count) count.textContent = hits.length ? tn(hits.length, "{0} result", "{0} results").replace("{0}", hits.length) : hint ? hint.textContent : "";
        });
        dialog.addEventListener("close", function () {
            enter = false;   // Closed before the results came: nothing opens
            box.setAttribute("aria-expanded", "false");
            box.removeAttribute("aria-activedescendant");
        });
    })();

    // Site settings: filter the map pictures by name; a missing map's chip fills the upload form's map name
    (function () {
        var filter = document.querySelector("[data-map-filter]");
        if (filter) filter.addEventListener("input", function () {
            var q = filter.value.trim().toLowerCase();
            document.querySelectorAll(".map-thumb, .skin").forEach(function (t) { t.hidden = q !== "" && t.dataset.name.indexOf(q) < 0; });
        });
    })();

    // A select that applies itself (the footer's language, a page's view) or opens another page (data-go, above). Picked with
    // the mouse or a tap, at once; changed with the keys (the arrows change a closed one in place), on Enter or when the focus
    // leaves it, so the first arrow doesn't reload the page
    function autoSelect(el) { return el && el.matches && (el.matches("select[data-autosubmit]") && el.form || el.matches("select[data-go]")) ? el : null; }
    function applySelect(select) {
        select.dataset.was = select.value;   // A section opens on this page: the next pick starts from it
        if (select.matches("[data-go]")) follow(select); else select.form.submit();
    }
    document.addEventListener("focusin", function (event) { var select = autoSelect(event.target); if (select) select.dataset.was = select.value; });
    document.addEventListener("pointerdown", function (event) { var select = autoSelect(event.target); if (select) delete select.dataset.keyed; });
    document.addEventListener("keydown", function (event) {
        var select = autoSelect(event.target);
        if (!select || event.altKey || event.ctrlKey || event.metaKey) return;
        if (event.key === "Enter") { if (select.value !== select.dataset.was) { event.preventDefault(); delete select.dataset.keyed; applySelect(select); } return; }
        if (/^(Arrow|Page|Home$|End$)/.test(event.key) || /^[^ ]$/.test(event.key)) select.dataset.keyed = "1";
    });
    document.addEventListener("change", function (event) {
        var select = autoSelect(event.target);
        if (select && !select.dataset.keyed) applySelect(select);
    });
    document.addEventListener("focusout", function (event) {
        var select = autoSelect(event.target);
        if (!select || !select.dataset.keyed) return;
        delete select.dataset.keyed;
        if (select.value !== select.dataset.was) applySelect(select);
    });

    // ---------- The bell's menu: opening marks the notices read, a click elsewhere closes it, the refresh waits while open ----------

    document.addEventListener("toggle", function (event) {
        var menu = event.target;
        if (!menu.matches || !menu.matches("details[data-bell]") || !menu.open) return;
        var meta = document.querySelector('meta[name="request-token"]');
        fetch("/bell?handler=Read", { method: "POST", headers: { "RequestVerificationToken": meta ? meta.content : "" } }).catch(function () { });
        var badge = menu.querySelector(".bell-count");
        if (badge) badge.remove();
        var bell = menu.querySelector("summary");
        bell.classList.remove("on");
        bell.title = bell.dataset.name;   // Without how many are new, as its badge
        bell.setAttribute("aria-label", bell.dataset.name);
    }, true);
    // "Clear all": their own notices go (staff's open reports and appeals stay); the menu stays open
    document.addEventListener("click", function (event) {
        var clear = event.target.closest && event.target.closest("[data-bell-clear]");
        if (!clear) return;
        var list = clear.closest(".bell-list");
        var meta = document.querySelector('meta[name="request-token"]');
        fetch("/bell?handler=Clear", { method: "POST", headers: { "RequestVerificationToken": meta ? meta.content : "" } }).then(function (r) {
            if (!r.ok) { toast(t("Couldn't clear."), false); return; }
            list.querySelectorAll("[data-mine]").forEach(function (n) { n.remove(); });
            if (!list.querySelector(".notice")) {
                var empty = document.createElement("div");
                empty.className = "bell-empty";
                empty.textContent = clear.getAttribute("data-empty");
                list.appendChild(empty);
            }
            var bell = clear.closest("details").querySelector("summary");
            clear.remove();
            bell.focus();   // Not lost with the button
        }, function () { toast(t("Couldn't clear."), false); });
    });
    document.addEventListener("click", function (event) {
        document.querySelectorAll("details[data-bell][open]").forEach(function (menu) {
            if (!menu.contains(event.target)) menu.open = false;
        });
    });
    document.addEventListener("htmx:beforeRequest", function (event) {
        var elt = event.detail.elt;
        if (elt && elt.classList && elt.classList.contains("bell-slot") && elt.querySelector("details[data-bell][open]")) event.preventDefault();
    });

    // Esc closes an open header menu (bell, account) or the sidebar's server list and puts the focus back on its button
    document.addEventListener("keydown", function (event) {
        if (event.key !== "Escape") return;
        document.querySelectorAll("header details[open], #switcher[open], #loadout-more[open], #credits-menu[open]").forEach(function (menu) {
            menu.open = false;
            var summary = menu.querySelector("summary");
            if (summary) summary.focus();
        });
    });

    // A list too wide for its box: hide its ph-N columns (the ones phones hide), right to left, until it fits, and show Details
    // (its pop-up has the rest), as on phones. Scrolling sideways instead slid columns under the pinned row buttons, so a
    // heading sat over the wrong cells
    var phoneWidth = window.matchMedia("(max-width: 640px)");
    function fitTable(table) {
        var wrap = table.parentElement;
        (table.dataset.fitHide || "").split(" ").forEach(function (n) { if (n) table.classList.remove("fit-hide-" + n); });
        table.classList.remove("fit-hid");
        table.style.removeProperty("--cols");
        table.dataset.fitHide = "";
        if (phoneWidth.matches || !wrap.clientWidth) return;   // Phones hide them all already (site.css)
        // The columns to hide, in turn: the table's own order (appeals, reports), else the phone ones from the right
        var spare = table.dataset.fitOrder ? table.dataset.fitOrder.split(" ").map(Number)
            : (table.className.match(/\bph-\d\b/g) || []).map(function (c) { return +c.slice(3); }).sort(function (a, b) { return b - a; });
        var hidden = [];
        while (wrap.scrollWidth > wrap.clientWidth + 1 && spare.length) {
            var n = spare.shift();
            hidden.push(n);
            table.classList.add("fit-hide-" + n, "fit-hid");
            // Wide windows lay a list out as a grid of --cols columns (+ the buttons): count only the ones still shown
            var shown = Array.prototype.filter.call(table.querySelectorAll("thead th"), function (th) { return getComputedStyle(th).display !== "none"; }).length;
            table.style.setProperty("--cols", table.classList.contains("with-acts") ? shown - 1 : shown);
        }
        table.dataset.fitHide = hidden.join(" ");
    }
    var fitWatch = window.ResizeObserver ? new ResizeObserver(function (entries) {
        entries.forEach(function (entry) { var table = entry.target.querySelector(":scope > table.data.fit-cols"); if (table) fitTable(table); });
    }) : null;
    function fitTables() {
        document.querySelectorAll(".table-wrap > table.data.fit-cols").forEach(function (table) {
            if (!/\bph-\d\b/.test(table.className) && !table.dataset.fitOrder) return;
            fitTable(table);
            if (fitWatch && !table.parentElement.dataset.fitWatched) { table.parentElement.dataset.fitWatched = "1"; fitWatch.observe(table.parentElement); }
        });
    }
    fitTables();
    document.addEventListener("htmx:afterSettle", fitTables);
    if (phoneWidth.addEventListener) phoneWidth.addEventListener("change", fitTables);

    // A long table's header row stays under the site's header: .stuck fills it while rows pass behind it (site.css)
    var stickWaits = false;
    function stickHeads() {
        stickWaits = false;
        var heads = document.querySelectorAll(".table-wrap:not(.scroll) > table.data > thead");
        if (!heads.length) return;
        var line = parseFloat(getComputedStyle(document.documentElement).getPropertyValue("--top-height")) || 0;
        heads.forEach(function (head) { head.classList.toggle("stuck", head.parentElement.getBoundingClientRect().top < line - 0.5); });
    }
    function stickSoon() { if (!stickWaits) { stickWaits = true; requestAnimationFrame(stickHeads); } }
    stickHeads();
    window.addEventListener("scroll", stickSoon, { passive: true });
    window.addEventListener("resize", stickSoon);
    document.addEventListener("htmx:afterSwap", stickHeads);   // Before the new rows are drawn, so a refresh doesn't flash

    // List rows' Actions menus: open (just the buttons) when wide, folded when narrow, matching the 900px rule in site.css
    var narrow = window.matchMedia("(max-width: 900px)");
    function foldActions() {
        var fold = narrow.matches ? "folded" : "open";
        document.querySelectorAll("details.acts-menu:not(.single)").forEach(function (menu) {
            if (menu.dataset.fold === fold) return;   // Set already: one someone opened stays, when the bell or a message loads
            menu.dataset.fold = fold;
            menu.open = !narrow.matches;
        });
    }
    if (narrow.addEventListener) narrow.addEventListener("change", foldActions);
    document.addEventListener("htmx:afterSettle", foldActions);
    // Folded, it's a pop-up: one open at a time, and a click outside it, Escape or picking an action closes it
    function closeActions(except) {
        if (!narrow.matches) return;
        document.querySelectorAll("details.acts-menu:not(.single)[open]").forEach(function (menu) {
            if (menu === except) return;
            if (menu.querySelector(".acts-list").contains(document.activeElement)) menu.querySelector("summary").focus({ preventScroll: true });   // Not lost with the list
            menu.open = false;
        });
    }
    document.addEventListener("click", function (event) {
        var menu = event.target.closest && event.target.closest("details.acts-menu");
        closeActions(menu && !event.target.closest(".acts-list") ? menu : null);
    });
    document.addEventListener("keydown", function (event) { if (event.key === "Escape") closeActions(null); });
    // The table scrolls sideways, which would cut the pop-up off: it's placed against the window, under its button, and
    // scrolling or resizing closes it
    document.addEventListener("toggle", function (event) {
        var menu = event.target;
        if (!menu.matches || !menu.matches("details.acts-menu:not(.single)")) return;
        var list = menu.querySelector(".acts-list");
        if (!menu.open || !narrow.matches) { list.style.position = list.style.top = list.style.right = ""; return; }
        list.style.position = "fixed";   // First: open in the row, it widens the table and moves the button
        var at = menu.querySelector("summary").getBoundingClientRect();
        list.style.top = Math.round(at.bottom + 4) + "px";
        list.style.right = Math.round(document.documentElement.clientWidth - at.right) + "px";
        // A frame on the page can move what fixed is measured from: nudged so it lines up with the button all the same
        var placed = list.getBoundingClientRect();
        list.style.right = Math.round(parseFloat(list.style.right) - (at.right - placed.right)) + "px";
        list.style.top = Math.round(parseFloat(list.style.top) - (placed.top - at.bottom - 4)) + "px";
        // No room below: above the button instead
        if (at.bottom + 4 + placed.height > window.innerHeight && at.top - 4 - placed.height > 0)
            list.style.top = Math.round(parseFloat(list.style.top) - (at.bottom - at.top) - 8 - placed.height) + "px";
    }, true);
    window.addEventListener("scroll", function () { closeActions(null); }, { passive: true, capture: true });
    window.addEventListener("resize", function () { closeActions(null); });

    // Toasts leave once they've slid out (so the ones after them move up), and a tap or their × closes one early
    (function () {
        var toasts = document.getElementById("toasts");
        if (!toasts) return;
        // However one arrives (a swap, an out-of-band swap, made here), four at most
        if (window.MutationObserver) new MutationObserver(function () { trimToasts(toasts); }).observe(toasts, { childList: true });
        toasts.addEventListener("animationend", function (event) {
            if (event.animationName === "toast-out" && event.target.parentNode === toasts) toasts.removeChild(event.target);
        });
        toasts.addEventListener("click", function (event) {
            var toast = event.target.closest && event.target.closest(".toast:not(.wait)");
            if (toast && (event.target.closest(".toast-close") || !event.target.closest("a, button"))) toast.classList.add("dismiss");
        });

        // An open pop-up makes the page behind it inert: a toast out there is blurred, can't be closed and is never read out.
        // So the toasts are in the pop-up on top while one is open, and back on the page once it closes. There they're a
        // popover, so the pop-up's own edges and scrolling can't cut them off. Watched instead of asked for, as pop-ups open
        // and close in many places, and a refresh can take one away with the toasts in it
        if (!window.MutationObserver) return;
        var page = toasts.parentNode, open = [].slice.call(document.querySelectorAll("dialog[open]"));   // The last one is on top
        function place() {
            var into = open.length ? open[open.length - 1] : page, move = into.moveBefore && toasts.isConnected;
            if (toasts.parentNode !== into)   // First in a pop-up, whose last part has the round corners. Moved, a toast's clock goes on; inserted, it starts again
                into[move ? "moveBefore" : "insertBefore"](toasts, into === page ? null : into.firstChild);
            if (!toasts.showPopover) return;   // An older browser: over the pop-up all the same, only not over its edges
            toasts.removeAttribute("popover");   // Which hides it: shown again, it's over a pop-up that opened since
            if (into === page) return;
            toasts.setAttribute("popover", "manual");
            toasts.showPopover();
        }
        new MutationObserver(function (changes) {
            var moved = !toasts.isConnected;
            changes.forEach(function (change) {
                if (change.type !== "attributes" || change.target.tagName !== "DIALOG") return;
                moved = true;
                open = open.filter(function (one) { return one !== change.target; });
                if (change.target.open) open.push(change.target);
            });
            if (!moved) return;
            open = open.filter(function (one) { return one.open && one.isConnected; });
            place();
        }).observe(document.body, { subtree: true, childList: true, attributes: true, attributeFilter: ["open"] });
        if (open.length) place();
    })();

    // ---------- Steam pictures that don't load ----------

    // Steam's picture host down or blocked: the letter tile players without a picture have, in their own colour (its letter and
    // tone are on the picture, Avatar.Face), not the browser's broken one. An error doesn't bubble, so it's caught on its way
    // down, whenever the picture came. One that failed is remembered: a refresh that brings it back shows its tile at once
    var lostFaces = {};
    function letterTile(picture) {
        var face = picture.dataset.face.split(" "), tile = document.createElement("span");
        lostFaces[picture.src] = true;
        tile.className = picture.className;
        tile.classList.add("avatar", "letter");
        if (face[1]) tile.classList.add(face[1]);
        tile.textContent = face[0];
        if (picture.alt) { tile.setAttribute("role", "img"); tile.setAttribute("aria-label", picture.alt); }
        else tile.setAttribute("aria-hidden", "true");
        picture.replaceWith(tile);
    }
    document.addEventListener("error", function (event) {
        if (event.target.matches && event.target.matches("img[data-face]")) letterTile(event.target);
    }, true);
    function letterTiles() {
        document.querySelectorAll("img[data-face]").forEach(function (picture) {
            if (lostFaces[picture.src] || (picture.complete && !picture.naturalWidth)) letterTile(picture);   // Or it failed before this script ran
        });
    }
    document.addEventListener("htmx:afterSwap", letterTiles);
    letterTiles();

    // ---------- Start, and after every refresh ----------

    // A server's page drawn before its first report: only how to connect it, no sections
    var unreported = !!document.getElementById("server-body") && !document.querySelector("#server-body .pane");
    document.addEventListener("htmx:afterSwap", function (event) {
        // Its first report since the panel started: the sidebar was drawn without this server's sections, so draw the page again,
        // on the section the address names. Only once the sections are here: any other answer (the bell's) changes nothing
        if (unreported && document.querySelector("#server-body .pane")) { unreported = false; location.reload(); return; }
        if (document.getElementById("server-body")) showTab(openTab || loadTab() || "");
        restoreControls();   // After the section is shown again: a hidden control can't take the focus
        setButtons();        // For the value it kept
        apply();  // The map may have changed, which a server's page follows
        showArt();
        fillBars();
        scrollBoxes();
    });

    // A box that scrolls by itself (a table too wide for the window, a log) with nothing in it to Tab to: a Tab stop named
    // by its section's title, so the arrow keys can scroll it
    var boxTitles = 0;
    function scrollBoxes() {
        document.querySelectorAll(".table-wrap, .scroll").forEach(function (box) {
            var scrolls = box.scrollWidth > box.clientWidth + 1 || box.scrollHeight > box.clientHeight + 1;
            var reachable = box.querySelector("a[href], button, input, select, textarea, [tabindex]");
            if (!scrolls || reachable) {
                if (box.dataset.region) { box.removeAttribute("tabindex"); box.removeAttribute("role"); box.removeAttribute("aria-labelledby"); delete box.dataset.region; }
                return;
            }
            if (box.dataset.region) return;
            box.dataset.region = "1";
            box.tabIndex = 0;
            var part = box.closest(".pane, section, .frame-body"), title = part && part.querySelector("h1, h2, h3, .group-title");
            if (!title) return;
            if (!title.id) title.id = "box-title-" + (++boxTitles);
            box.setAttribute("role", "region");
            box.setAttribute("aria-labelledby", title.id);
        });
    }
    document.addEventListener("DOMContentLoaded", scrollBoxes);
    window.addEventListener("resize", function () { window.clearTimeout(scrollBoxes.later); scrollBoxes.later = window.setTimeout(scrollBoxes, 200); });

    // A refresh keeps where each box was scrolled to (the 5-second one swaps the whole section, which would put them back
    // at the top). A box is known by the section it's in and its place there
    function boxKeys() {
        var seen = {};
        return [].map.call(document.querySelectorAll(".table-wrap, .scroll"), function (box) {
            var home = box.parentElement && box.parentElement.closest("[data-pane], [id]");
            var key = home ? home.dataset.pane || home.id : "";
            seen[key] = (seen[key] || 0) + 1;
            return { box: box, key: key + ":" + seen[key] };
        });
    }
    var boxScroll = null;
    document.addEventListener("htmx:beforeSwap", function (event) {
        var target = event.detail.target;
        if (!target || !target.contains) return;
        boxScroll = {};
        boxKeys().forEach(function (b) { if (target.contains(b.box) && (b.box.scrollTop || b.box.scrollLeft)) boxScroll[b.key] = [b.box.scrollTop, b.box.scrollLeft]; });
    });
    document.addEventListener("htmx:afterSettle", function () {
        var saved = boxScroll;
        boxScroll = null;
        if (!saved) return;
        boxKeys().forEach(function (b) { var at = saved[b.key]; if (at) { b.box.scrollTop = at[0]; b.box.scrollLeft = at[1]; } });
    });

    // After htmx has set up the page (its DOMContentLoaded handler was added first), so a list's load-list is heard
    // A link to a section (#reports from the bell, or ?tab=tickets, which survives Steam's sign-in where a # doesn't) opens it;
    // else the one picked last time. The ?tab= then leaves the address, so a reload opens the section picked since
    var named = false;   // The address names the section that opens
    function startTab() {
        var query = new URLSearchParams(location.search), asked = query.get("tab");
        var wanted = location.hash.slice(1) || asked || "";
        var body = tabBody();
        if (asked) {
            query.delete("tab");
            window.history.replaceState(window.history.state, "", location.pathname + (query.toString() ? "?" + query : "") + location.hash);
        }
        named = !!(wanted && body && body.querySelector('.pane[data-pane="' + CSS.escape(wanted) + '"]'));
        if (named) { saveTab(wanted); return wanted; }
        return loadTab() || "";
    }
    document.addEventListener("DOMContentLoaded", function () {
        showTab(startTab());
        document.documentElement.classList.remove("opening");   // Set in appearance.js: the section is picked
        // Not on a reload or on the way back, which keep where the page was scrolled to
        var visit = window.performance && performance.getEntriesByType("navigation")[0];
        if (named && !(visit && /^(reload|back_forward)$/.test(visit.type))) toSection();
    });
    // A #section link on the same page (the bell, a note) switches the section without a reload
    window.addEventListener("hashchange", function () {
        // Skip to content's #main is no section: the open one stays, and so does its name in the address
        if (location.hash === "#main") { sideLinks(openTab); return; }
        var t = startTab();
        if (!t) return;
        showTab(t);
        if (document.getElementById("staff-side")) window.scrollTo(0, 0);
        if (named) toSection();
    });
    showArt();
    // Graph marks: a faint line and a label every 6 hours (24 hours: "6 PM"), at each midnight (7 days: the day's name in
    // the middle of its day) or each Monday (30 days: its date), in this viewer's own time zone and language. Graph.cs leaves
    // the times on the wrapper; positions are set here (the CSP allows that)
    function graphMarks() {
        var lang = document.documentElement.lang || "en";
        document.querySelectorAll(".graph-wrap[data-from]").forEach(function (wrap) {
            if (wrap.dataset.marked) return;
            wrap.dataset.marked = "1";
            var from = +wrap.dataset.from, to = +wrap.dataset.to, kind = wrap.dataset.marks;
            var plot = wrap.querySelector(".graph-plot") || wrap, axis = wrap.querySelector(".graph-axis");
            var at = new Date(from);
            at.setMinutes(0, 0, 0);
            if (kind === "hours") at.setHours(Math.ceil((at.getHours() + 1) / 6) * 6);
            else {
                at.setHours(24);
                if (kind === "weeks") while (at.getDay() !== 1) at.setDate(at.getDate() + 1);
            }
            var next = function () { if (kind === "hours") at.setHours(at.getHours() + 6); else at.setDate(at.getDate() + (kind === "weeks" ? 7 : 1)); };
            for (; at.getTime() < to; next()) {
                var x = (at.getTime() - from) / (to - from) * 100;
                if (x < 2 || x > 98) continue;
                var mark = document.createElement("span");
                mark.className = "graph-mark";
                mark.style.setProperty("left", x + "%");
                plot.appendChild(mark);
                var text = document.createElement("span");
                var labelX = kind === "days" ? (at.getTime() + 43200000 - from) / (to - from) * 100 : x;
                if (labelX > 97) continue;
                text.style.setProperty("left", labelX + "%");
                try {
                    text.textContent = kind === "days" ? at.toLocaleDateString(lang, { weekday: "short" })
                        : kind === "weeks" ? at.toLocaleDateString(lang, { month: "short", day: "numeric" })
                        : at.toLocaleTimeString(lang, { hour: "numeric" });
                } catch (e) { text.textContent = kind === "hours" ? at.getHours() + ":00" : at.toDateString().slice(0, kind === "days" ? 3 : 10); }
                axis.appendChild(text);
            }
        });
    }
    // An act form's button names the action picked in its "pick" list ("Ban player", "Close only"), and so does its
    // confirm pop-up ("Ban player?"), instead of a generic "Do it"
    function actLabels() {
        document.querySelectorAll("button[data-act-from]").forEach(function (button) {
            var pick = button.form && button.form.querySelector("select[name='" + button.dataset.actFrom + "']");
            if (!pick || pick.dataset.actBound) return;
            pick.dataset.actBound = "1";
            var question = button.dataset.confirm;
            var name = function () {
                var option = pick.options[pick.selectedIndex];
                var text = option ? option.dataset.yes || option.text.trim() : "";   // "Kick", not "Kick (from Arena)"
                if (!text) return;
                button.textContent = text;
                button.dataset.confirmTitle = t("{0}?").replace("{0}", text);
                button.dataset.confirmYes = text;
                // Only the fields the choice uses: "Close only" needs no length or reason, a kick no length
                if (option.hasAttribute("data-fields")) {
                    var wanted = option.dataset.fields.split(" ");
                    button.form.querySelectorAll("[data-field]").forEach(function (field) {
                        field.hidden = wanted.indexOf(field.dataset.field) < 0;
                    });
                }
                // Closing without an action isn't a dangerous step: a plain button and confirm
                var calm = option.dataset.calm === "true";
                button.classList.toggle("danger", !calm);
                button.classList.toggle("primary", calm);
                button.dataset.confirmDanger = calm ? "false" : "true";
                // A message is typed and sent: no "Message?" in between
                if (option.dataset.askFirst === "false") delete button.dataset.confirm;
                else if (question) button.dataset.confirm = question;
            };
            pick.addEventListener("change", name);
            name();
        });
    }
    document.body.addEventListener("messageSent", function () {
        document.querySelectorAll(".act-form input[name='text']").forEach(function (input) { input.value = ""; });
    });
    document.addEventListener("htmx:afterSettle", actLabels);
    actLabels();
    document.addEventListener("htmx:afterSettle", graphMarks);
    graphMarks();

    // Country names in the page's language ("DE" -> "Germany", "Deutschland" ...): the browser knows them all
    var regionNamer = null;
    try { regionNamer = new Intl.DisplayNames([document.documentElement.lang || "en"], { type: "region" }); } catch (e) { }
    function regionNames() {
        if (!regionNamer) return;
        document.querySelectorAll("[data-region]:not([data-named])").forEach(function (el) {
            el.dataset.named = "1";
            try {
                var name = regionNamer.of(el.dataset.region) || el.dataset.region;
                // A flag: its name on hover. A country on the world map: its share too
                if (el.tagName === "IMG") { el.title = name; el.alt = name; } else el.textContent = name + (el.dataset.share ? " " + el.dataset.share : "");
            } catch (e) { }
        });
    }
    document.addEventListener("htmx:afterSettle", regionNames);
    regionNames();
    foldActions();
    apply();
    renderOptions();
    dust.start();
})();
// Banners (profiles, server pages): a picture much narrower than the banner would show blurry when stretched, so it shows whole
// and sharp in the middle, over a blurred, darkened copy of itself that fills the rest (as music apps do with small covers)
(function () {
    "use strict";
    function fit(img) {
        var banner = img.parentElement;
        if (!img.naturalWidth || img.naturalWidth >= banner.clientWidth * 0.75) return;
        if (banner.classList.contains("small-pic")) return;
        var back = img.cloneNode();
        back.className = "banner-blur";
        back.alt = "";
        back.setAttribute("aria-hidden", "true");
        banner.insertBefore(back, img);
        banner.classList.add("small-pic");
    }
    document.querySelectorAll(".pp-banner > img, .sv-banner > img").forEach(function (img) {
        if (img.complete) fit(img); else img.addEventListener("load", function () { fit(img); }, { once: true });
    });
})();

// ---------- The back link at a page's top (a report, a player, a server, a weapon): to the page you came from ----------
// Each page notes its address (with its open section) and name as you leave it, for this browser tab only. The next page's
// back link then goes there, named after it ("‹ Dev Player" from a player's Appeals & reports), not to its fixed default; a page
// opened from a bookmark or another site keeps the default.
(function () {
    var KEY = "gmm.from";
    function pageName() {
        if (document.getElementById("server-body") || document.getElementById("mod-body")) {
            var lit = document.querySelector("#staff-side .side-link.on span");
            if (lit) return lit.textContent.trim();
        }
        var heading = document.querySelector("main h1");
        if (heading && heading.textContent.trim()) return heading.textContent.trim();
        var parts = document.title.split(" · ");
        return parts.length > 1 ? parts.slice(0, -1).join(" · ") : document.title;
    }
    var from = null;
    try { from = JSON.parse(window.sessionStorage.getItem(KEY) || "null"); } catch (e) { }
    var back = document.querySelector(".crumbs .crumb-back");
    if (back && from && from.path && from.name && from.path !== location.pathname && document.referrer && new URL(document.referrer).origin === location.origin) {
        back.href = from.path + (from.search || "") + (from.hash || "");   // With its search and page number
        back.querySelector("span").textContent = from.name;
    }
    window.addEventListener("pagehide", function () {
        try { window.sessionStorage.setItem(KEY, JSON.stringify({ path: location.pathname, search: location.search, hash: location.hash, name: pageName().slice(0, 40) })); } catch (e) { }
    });
})();

// ---------- Server page: the players graph's range switch and readout ----------
// The players graphs: their range switch (a server's page) and a readout on each point
(function () {
    "use strict";
    var text = window.GmmText || { t: function (s) { return s; }, tn: function (n, one, many) { return n === 1 ? one : many; } };
    var lang = document.documentElement.lang || "en";

    // The range switch is links (?range=7d), so it works without this script and a shared link keeps the range: here it
    // shows that range's graph and facts in place, and the address follows for a reload
    document.addEventListener("click", function (event) {
        var link = event.target.closest && event.target.closest("a.graph-range[data-range]");
        var section = link && link.closest("[data-ranges]");
        if (!section || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        var range = link.dataset.range;
        section.querySelectorAll("[data-range]").forEach(function (el) {
            if (el.classList.contains("graph-range")) {
                if (el.dataset.range === range) el.setAttribute("aria-current", "true");
                else el.removeAttribute("aria-current");
            } else el.hidden = el.dataset.range !== range;
        });
        try { window.history.replaceState(window.history.state, "", link.href); } catch (e) { }
    });

    // A point's time, as the graph's buckets go: 10 minutes ("6:10 PM"), an hour ("Mon 6 PM") or 4 hours ("Mon, Dec 14, 4 PM")
    function when(ms, kind) {
        var options = kind === "hours" ? { hour: "numeric", minute: "2-digit" }
            : kind === "days" ? { weekday: "short", hour: "numeric" }
            : { weekday: "short", month: "short", day: "numeric", hour: "numeric" };
        try { return new Date(ms).toLocaleString(lang, options); } catch (e) { return new Date(ms).toLocaleString(); }
    }
    function count(players) {
        if (players === null) return text.t("Offline");
        var number = players;
        try { number = players.toLocaleString(lang); } catch (e) { }
        return text.tn(players, "{0} player", "{0} players").replace("{0}", number);
    }
    function part(cls) {
        var el = document.createElement(cls === "graph-tip" ? "div" : "span");
        el.className = cls;
        el.setAttribute("aria-hidden", "true");
        return el;
    }

    // The readout: the pointer over a graph, or the arrow keys once it has the focus (a slider over its points, so a screen
    // reader says each one), shows a line, a dot and the point's time and count. Graph.cs leaves each bucket's count in
    // data-points (empty: offline), its length in data-step and the scale's top in data-top
    function readouts() {
        document.querySelectorAll(".graph-wrap[data-points]").forEach(function (wrap) {
            var plot = wrap.querySelector(".graph-plot"), svg = plot && plot.querySelector("svg");
            if (!svg || wrap.dataset.read) return;
            wrap.dataset.read = "1";
            var points = wrap.dataset.points.split(",").map(function (p) { return p === "" ? null : +p; });
            var from = +wrap.dataset.from, to = +wrap.dataset.to, step = +wrap.dataset.step, top = +wrap.dataset.top, kind = wrap.dataset.marks;
            var last = points.length - 1;
            while (last > 0 && points[last] === null) last--;
            var guide = part("graph-guide"), dot = part("graph-dot"), tip = part("graph-tip");
            plot.append(guide, dot, tip);
            plot.setAttribute("role", "slider");
            plot.tabIndex = 0;
            plot.setAttribute("aria-label", svg.getAttribute("aria-label") || "");
            plot.setAttribute("aria-valuemin", "0");
            plot.setAttribute("aria-valuemax", String(points.length - 1));
            svg.setAttribute("aria-hidden", "true");
            // A slider has a value from the start: the last point the server was on
            function describe(i) {
                plot.setAttribute("aria-valuenow", String(i));
                plot.setAttribute("aria-valuetext", when(from + i * step, kind) + ", " + count(points[i]));
            }
            var at = -1;
            describe(Math.max(0, last));
            function show(i) {
                at = Math.max(0, Math.min(points.length - 1, i));
                var players = points[at], start = from + at * step;
                var x = Math.min(100, (at + 0.5) * step / (to - from) * 100);
                guide.style.setProperty("left", x + "%");
                dot.classList.toggle("off", players === null);
                dot.style.setProperty("left", x + "%");
                dot.style.setProperty("bottom", (players || 0) / top * 100 + "%");
                var time = document.createElement("span");
                time.textContent = when(start, kind);
                tip.replaceChildren(time, document.createTextNode(count(players)));
                plot.classList.add("reading");
                // The time and count beside the line, kept inside the graph
                var width = plot.clientWidth, tipWidth = tip.offsetWidth;
                var left = Math.max(0, Math.min(width - tipWidth, x / 100 * width - tipWidth / 2));
                tip.style.setProperty("left", left + "px");
                describe(at);
            }
            function hide() { plot.classList.remove("reading"); }
            plot.addEventListener("pointermove", function (event) {
                var box = plot.getBoundingClientRect();
                if (box.width > 0) show(Math.floor((event.clientX - box.left) / box.width * (to - from) / step));
            });
            plot.addEventListener("pointerleave", function () { if (document.activeElement !== plot) hide(); });
            plot.addEventListener("focus", function () { show(at < 0 ? last : at); });
            plot.addEventListener("blur", hide);
            plot.addEventListener("keydown", function (event) {
                var page = Math.max(1, Math.round(points.length / 12));
                var moves = { ArrowLeft: -1, ArrowDown: -1, ArrowRight: 1, ArrowUp: 1, PageDown: -page, PageUp: page };
                var next = event.key === "Home" ? 0 : event.key === "End" ? points.length - 1 : event.key in moves ? (at < 0 ? last : at) + moves[event.key] : null;
                if (next === null) return;
                event.preventDefault();
                show(next);
            });
        });
    }
    document.addEventListener("htmx:afterSettle", readouts);
    readouts();
})();

// ---------- Tabs that scroll sideways ----------
// Tabs that run out of room scroll sideways (site.css): the open one in view when the page opens, and a fade on each side that
// has more, kept up as they scroll and resize. Tabs htmx swaps in (VIP's, a server's) get the same
(function () {
    var rows = ".page-tabs";
    function edges(row) {
        var max = row.scrollWidth - row.clientWidth;
        row.classList.toggle("more-l", max > 1 && row.scrollLeft > 1);
        row.classList.toggle("more-r", max > 1 && row.scrollLeft < max - 1);
    }
    function inView(row) {
        var on = row.querySelector(".tab.on, .tab[aria-current='page']");
        if (!on || row.scrollWidth <= row.clientWidth) return;
        var box = row.getBoundingClientRect(), tab = on.getBoundingClientRect();
        row.scrollLeft += tab.left + tab.width / 2 - (box.left + box.width / 2);
    }
    var sized = window.ResizeObserver ? new ResizeObserver(function (seen) { seen.forEach(function (s) { edges(s.target); }); }) : null;
    function setUp(root) {
        if (!root || !root.querySelectorAll) return;
        var found = Array.prototype.slice.call(root.querySelectorAll(rows));
        if (root.matches && root.matches(rows)) found.push(root);
        found.forEach(function (row) {
            if (row.dataset.edges) { edges(row); return; }
            row.dataset.edges = "on";
            inView(row);
            edges(row);
            row.addEventListener("scroll", function () { edges(row); }, { passive: true });
            if (sized) sized.observe(row);
        });
    }
    setUp(document);
    // The fonts change how wide the tabs are
    if (document.fonts && document.fonts.ready) document.fonts.ready.then(function () { document.querySelectorAll(rows).forEach(function (row) { inView(row); edges(row); }); });
    document.addEventListener("htmx:afterSettle", function (event) { setUp(event.target); });
})();

// ---------- Bans and mutes: a row opens its Details ----------
// Bans and mutes: the whole row opens its Details pop-up, as its chevron does (the button the keyboard reaches); a link,
// button or field inside it keeps its own job, as on the appeal and report rows
(function () {
    "use strict";
    document.addEventListener("click", function (event) {
        var row = event.target.closest && event.target.closest(".data tbody tr");
        var go = row && row.querySelector("td.acts > .row-go[data-details]");
        if (!go || event.target.closest("a, button, summary, input, select, label")) return;
        if (window.getSelection && String(window.getSelection()).length > 0) return;   // Selecting text to copy it
        go.click();
    });
    // A ban's Appeal button is in its Details pop-up too, after what section 2e put there (a phone hides it in the row)
    document.addEventListener("click", function (event) {
        var go = event.target.closest && event.target.closest("td.acts > .row-go[data-details]");
        var appeal = go && go.parentNode.querySelector("a.button");
        var acts = document.getElementById("details-acts");
        if (!appeal || !acts) return;
        var copy = appeal.cloneNode(true);
        copy.classList.remove("small");
        copy.classList.add("primary");
        acts.appendChild(copy);
        acts.hidden = false;
    });
})();

// ---------- VIP: the tier you came back for ----------
// Back from signing in to get a tier (/vip?tier=Gold), that tier's card is in view
(function () {
    var picked = document.querySelector(".tier.picked");
    if (picked) picked.scrollIntoView({ block: "nearest" });
})();

// ---------- Search openers on a page ----------
// A button that opens search (the 404 page's Search): the header's own opener, so it's the same pop-up as Ctrl K's
(function () {
    "use strict";
    document.addEventListener("click", function (event) {
        var button = event.target.closest && event.target.closest("[data-open-search]");
        var open = document.getElementById("search-open");
        if (button && open) open.click();
    });
})();
