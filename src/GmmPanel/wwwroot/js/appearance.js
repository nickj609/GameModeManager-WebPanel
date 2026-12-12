// The viewer's look from the Appearance page: theme, accent colour, warnings colour, panel opacity and blur, header and footer
// opacity, and how dark the backdrop is. Loaded in <head> without defer, so the saved look is set before the page first draws. Stored in
// this browser only (gmm.look); with nothing saved, or storage blocked, the site's look (theme.css: the Appearance
// page's Site look, set by panel admins) and site.css apply.
(function () {
    "use strict";

    // The defaults are the site's look (this script runs after the stylesheets load, so theme.css is read here)
    // theme "" = the site's (Site settings: dark, light or auto, on <html data-site-theme>)
    var defaults = { theme: "", accent: "#d4801a", warn: "#ef5350", glass: 0.88, blur: 16, bars: 0.94, dim: 0.05, pattern: "", pstrength: 6 };   // pattern "" = the site's (Site settings)
    try {
        var siteAccent = getComputedStyle(document.documentElement).getPropertyValue("--accent").trim();
        if (/^#[0-9a-fA-F]{6}$/.test(siteAccent)) defaults.accent = siteAccent;
        var siteWarn = getComputedStyle(document.documentElement).getPropertyValue("--warn").trim();
        if (/^#[0-9a-fA-F]{6}$/.test(siteWarn)) defaults.warn = siteWarn;
        var css = getComputedStyle(document.documentElement);   // Site settings' starting look
        var siteDim = parseFloat(css.getPropertyValue("--dim"));
        if (siteDim >= 0 && siteDim <= 1) defaults.dim = siteDim;
        var siteGlass = parseFloat(css.getPropertyValue("--glass"));
        if (siteGlass >= 0.4 && siteGlass <= 1) defaults.glass = siteGlass;
        var siteBlur = parseFloat(css.getPropertyValue("--blur"));
        if (siteBlur >= 0 && siteBlur <= 32) defaults.blur = siteBlur;
        var siteBars = parseFloat(css.getPropertyValue("--bar-alpha"));
        if (siteBars >= 0.4 && siteBars <= 1) defaults.bars = siteBars;
    } catch (e) { }
    // The background picture the last page showed (panel.js keeps it): asked for now, from the <head>, so it's usually
    // loaded and decoded by the first frame instead of being fetched only when the backdrop is drawn
    try {
        var shown = window.localStorage.getItem("gmm.bg.shown");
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

    var key = "gmm.look";

    // Older versions saved every value, the untouched ones at the built-in starting look: those are read as unset, so the
    // site's look (Site settings) applies to them again
    var builtIn = { accent: "#d4801a", warn: "#ef5350", glass: 0.88, blur: 16, bars: 0.94, dim: 0.05, pattern: "", pstrength: 6 };
    function stored() {
        var look = {};
        try { look = JSON.parse(window.localStorage.getItem(key) || "{}") || {}; } catch (e) { look = {}; }
        Object.keys(builtIn).forEach(function (name) { if (look[name] === builtIn[name]) delete look[name]; });
        return look;
    }

    function read() {
        var look = stored();
        var result = {};
        Object.keys(defaults).forEach(function (name) { result[name] = look[name] === undefined ? defaults[name] : look[name]; });
        return result;
    }

    function valid(look) {
        return (look.theme === "" || look.theme === "dark" || look.theme === "light") && /^#[0-9a-fA-F]{6}$/.test(look.accent) && /^#[0-9a-fA-F]{6}$/.test(look.warn) && look.glass >= 0.4 && look.glass <= 1 && look.blur >= 0 && look.blur <= 32 &&
            look.bars >= 0.4 && look.bars <= 1 && look.dim >= 0 && look.dim <= 1 &&
            ["", "none", "dots", "grid", "lines"].indexOf(look.pattern) >= 0 && look.pstrength >= 1 && look.pstrength <= 20;
    }

    // A viewer's accent is kept bright enough to see in the dark look (text on it adapts); the notifications colour bright
    // enough to read on dark, or deep enough not to vanish on light. A colour outside that is nudged towards black or white
    // until it fits (the limits of SiteLook.ColourProblem on the server, for this theme)
    function luminance(hex) {
        function ch(i) { var c = parseInt(hex.substr(i, 2), 16) / 255; return c <= 0.04045 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4); }
        return 0.2126 * ch(1) + 0.7152 * ch(3) + 0.0722 * ch(5);
    }
    function mix(hex, toward, share) {
        var out = "#";
        for (var i = 1; i < 7; i += 2) {
            var c = parseInt(hex.substr(i, 2), 16);
            out += ("0" + Math.round(c + (toward - c) * share).toString(16)).slice(-2);
        }
        return out;
    }
    // What follows from the accent: the same sums as SiteLook on the server (OnAccent, AccentHover, Shade)
    function contrast(a, b) {
        var x = luminance(a), y = luminance(b);
        return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05);
    }
    function onAccent(hex) { return contrast(hex, "#050505") >= contrast(hex, "#ffffff") ? "#050505" : "#ffffff"; }
    function shade(hex, surface, min, toward, start) {
        var out = mix(hex, toward, start);
        for (var step = 1; contrast(out, surface) < min && start + step * 0.04 < 1; step++) out = mix(hex, toward, start + step * 0.04);
        return out;
    }
    function readable(hex, min, max) {
        for (var step = 1; step <= 20; step++) {
            var l = luminance(hex);
            if (l > max) hex = mix(hex, 0, 0.08);
            else if (l < min) hex = mix(hex, 255, 0.08);
            else break;
        }
        return hex;
    }

    // The theme in use: the viewer's pick, else the site's; "auto" follows the device. Set on <html> before the first paint
    var html = document.documentElement;
    var device = window.matchMedia ? window.matchMedia("(prefers-color-scheme: light)") : null;
    function siteTheme() { return html.getAttribute("data-site-theme") || "dark"; }
    function theme() {
        var pick = read().theme;
        if (!valid(read())) pick = "";
        var wanted = pick || siteTheme();
        if (wanted === "auto") wanted = device && device.matches ? "light" : "dark";
        return wanted === "light" ? "light" : "dark";
    }
    function applyTheme() {
        html.setAttribute("data-theme", theme());
        if (saved() || html.style.getPropertyValue("--accent")) apply(read());   // The colours depend on the theme
    }

    function apply(look) {
        if (!valid(look)) look = defaults;
        var root = html.style;
        var light = theme() === "light";
        var accent = readable(look.accent, light ? 0 : 0.03, 1), on = onAccent(accent);
        var surface = light ? "#e6e6ea" : "#26262b", toward = light ? 0 : 255;
        root.setProperty("--accent", accent);
        root.setProperty("--on-accent", on);
        root.setProperty("--accent-hover", mix(accent, on === "#050505" ? 255 : 0, 0.18));
        root.setProperty("--accent-text", shade(accent, surface, 4.5, toward, light ? 0.30 : 0.32));
        root.setProperty("--icon", shade(accent, surface, 3, toward, light ? 0.18 : 0.12));
        root.setProperty("--focus", shade(accent, surface, 3, toward, 0));
        root.setProperty("--warn", readable(look.warn, 0.15, light ? 0.75 : 1));
        root.setProperty("--glass", String(look.glass));
        root.setProperty("--blur", look.blur + "px");
        root.setProperty("--bar-alpha", String(look.bars));
        root.setProperty("--dim", String(look.dim));
        // Their own pattern on the panel, over the site's (site.css :root[data-pattern])
        if (look.pattern) html.setAttribute("data-pattern", look.pattern); else html.removeAttribute("data-pattern");
        root.setProperty("--pattern-a", String(look.pstrength / 100));
    }

    // Only what the viewer changed from the site's look is kept, so the rest follows Site settings when an admin changes it
    function save(look) {
        var own = {};
        Object.keys(defaults).forEach(function (name) {
            var mine = look[name], site = defaults[name];
            if (typeof mine === "string" && typeof site === "string" ? mine.toLowerCase() !== site.toLowerCase() : mine !== site) own[name] = mine;
        });
        try {
            if (Object.keys(own).length) window.localStorage.setItem(key, JSON.stringify(own));
            else window.localStorage.removeItem(key);
        } catch (e) { }
        html.setAttribute("data-theme", theme());
        apply(look);
    }

    // Back to the site's look: drop this browser's own values
    function reset() {
        try { window.localStorage.removeItem(key); } catch (e) { }
        html.setAttribute("data-theme", theme());
        var root = html.style;
        ["--accent", "--on-accent", "--accent-hover", "--accent-text", "--icon", "--focus", "--warn", "--glass", "--blur", "--bar-alpha", "--dim", "--pattern-a"]
            .forEach(function (name) { root.removeProperty(name); });
        html.removeAttribute("data-pattern");
    }

    function saved() {
        try { return !!window.localStorage.getItem(key); } catch (e) { return false; }
    }

    window.GmmLook = { defaults: defaults, read: read, apply: apply, save: save, reset: reset, theme: theme };
    // Only a look this browser saved: otherwise the site's look stands
    applyTheme();
    if (device) {
        var follow = function () { applyTheme(); };
        if (device.addEventListener) device.addEventListener("change", follow); else if (device.addListener) device.addListener(follow);
    }
})();
