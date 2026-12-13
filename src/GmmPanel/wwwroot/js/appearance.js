// The viewer's own theme (the account menu or the footer: _LookPicks), kept in this browser only (gmm.look). Loaded in <head>
// without defer, so it's set before the page first draws. Everything else about the look is the site's (theme.css).
(function () {
    "use strict";

    // The background picture the last page of this kind showed (panel.js keeps it; html data-scenery): asked for now, from the <head>, so it's usually
    // loaded and decoded by the first frame instead of being fetched only when the backdrop is drawn
    try {
        var scenery = document.documentElement.getAttribute("data-scenery");
        var shown = scenery && window.localStorage.getItem("gmm.bg.shown." + scenery);
        if (shown && /^\/media\/[^"'()\\]+$/.test(shown)) {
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

    var key = "gmm.look", html = document.documentElement;
    var device = window.matchMedia ? window.matchMedia("(prefers-color-scheme: light)") : null;

    // "dark", "light", or "" for the site's. Older versions kept an accent and more here too: those no longer count
    function pick() {
        try {
            var theme = (JSON.parse(window.localStorage.getItem(key) || "{}") || {}).theme;
            return theme === "dark" || theme === "light" ? theme : "";
        } catch (e) { return ""; }
    }

    // The viewer's pick, else the site's (Site settings, on <html data-site-theme>); "auto" follows the device
    function apply() {
        var wanted = pick() || html.getAttribute("data-site-theme") || "dark";
        if (wanted === "auto") wanted = device && device.matches ? "light" : "dark";
        html.setAttribute("data-theme", wanted === "light" ? "light" : "dark");
    }

    function save(theme) {
        try {
            if (theme) window.localStorage.setItem(key, JSON.stringify({ theme: theme }));
            else window.localStorage.removeItem(key);
        } catch (e) { }
        apply();
    }

    window.GmmLook = { pick: pick, save: save };
    apply();
    if (device) {
        if (device.addEventListener) device.addEventListener("change", apply); else if (device.addListener) device.addListener(apply);
    }
})();
