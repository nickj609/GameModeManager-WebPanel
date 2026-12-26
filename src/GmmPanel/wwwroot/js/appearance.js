// The viewer's own theme (the header's button), kept in this browser only (gmm.look). Loaded in <head>
// without defer, so it's set before the page first draws. Everything else about the look is the site's (theme.css).
(function () {
    "use strict";

    // The background picture the last page of this kind showed (panel.js keeps it; html data-scenery): asked for now, from the <head>, so it's usually
    // loaded and decoded by the first frame instead of being fetched only when the backdrop is drawn
    try {
        var scenery = document.documentElement.getAttribute("data-scenery");
        var shown = scenery && window.localStorage.getItem("gmm.bg.shown." + scenery);
        if (shown && /^room:[a-z]+$/.test(shown))
            document.documentElement.setAttribute("data-room", shown.slice(5));   // A drawn room: lit from the first frame
        else if (shown && /^\/media\/[^"'()\\]+$/.test(shown)) {
            var link = document.createElement("link");
            link.rel = "preload";
            link.as = "image";
            link.href = shown;
            document.head.appendChild(link);
            var picture = new Image();   // And decoded early: preload alone only fetches
            picture.src = shown;
            if (picture.decode) picture.decode().catch(function () { });
        }
    } catch (e) { }

    // Motion turned on by hand (the picker's switch): the backdrop may move from the first frame, even where the device asks
    // for less (site.css holds it still there otherwise; panel.js keeps the class up to date)
    try { if (window.localStorage.getItem("gmm.motion") === "on") document.documentElement.classList.add("motion"); } catch (e) { }

    // A page opened on one of its sections (#maps): nothing of the first one until panel.js has picked, or a slow device
    // draws that and then jumps. Shown all the same once the page has loaded, should panel.js be missing
    if (location.hash.length > 1 && location.hash !== "#overview") {
        document.documentElement.classList.add("opening");
        window.addEventListener("load", function () { document.documentElement.classList.remove("opening"); });
    }

    var key = "gmm.look", html = document.documentElement;
    var device = window.matchMedia ? window.matchMedia("(prefers-color-scheme: light)") : null;

    // "dark", "light", or "" for the site's. Older versions kept an accent and more here too: those no longer count
    function pick() {
        try {
            var theme = (JSON.parse(window.localStorage.getItem(key) || "{}") || {}).theme;
            return theme === "dark" || theme === "light" ? theme : "";
        } catch (e) { return ""; }
    }

    // The site's (Site settings, on <html data-site-theme>); "auto" follows the device
    function site() {
        var theme = html.getAttribute("data-site-theme") || "auto";
        return theme === "light" || (theme === "auto" && device && device.matches) ? "light" : "dark";
    }

    function apply() {
        var theme = pick() || site();
        html.setAttribute("data-theme", theme);
        var scheme = document.querySelector('meta[name="color-scheme"]');   // "only": browsers leave our colours alone
        if (scheme) scheme.content = "only " + theme;
        document.dispatchEvent(new Event("gmm-theme"));
    }

    function save(theme) {
        try {
            if (theme) window.localStorage.setItem(key, JSON.stringify({ theme: theme }));
            else window.localStorage.removeItem(key);
        } catch (e) { }
        apply();
    }

    // The theme switch: the other one. Back on the site's own, it follows that (and the device) again. The new one grows
    // out of the switch as a circle (site.css, theme-reveal); with motion off or reduced, the two just fade into each other
    function flip(event) {
        var next = html.getAttribute("data-theme") === "light" ? "dark" : "light";
        var change = function () { save(next === site() ? "" : next); };
        var from = event && event.currentTarget && event.currentTarget.getBoundingClientRect ? event.currentTarget.getBoundingClientRect() : null;
        var calm = html.classList.contains("no-motion") || (window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches);
        if (!document.startViewTransition) { change(); return; }
        if (calm || !from) {
            html.classList.add("theme-fade");
            document.startViewTransition(change).finished.finally(function () { html.classList.remove("theme-fade"); });
            return;
        }
        var x = from.left + from.width / 2, y = from.top + from.height / 2;
        html.style.setProperty("--reveal-at", x + "px " + y + "px");
        html.style.setProperty("--reveal-size", Math.hypot(Math.max(x, innerWidth - x), Math.max(y, innerHeight - y)) + "px");
        html.classList.add("theme-flip");
        document.startViewTransition(change).finished.finally(function () { html.classList.remove("theme-flip"); });
    }

    window.GmmLook = { flip: flip };
    apply();
    if (device) {
        if (device.addEventListener) device.addEventListener("change", apply); else if (device.addListener) device.addListener(apply);
    }
})();
