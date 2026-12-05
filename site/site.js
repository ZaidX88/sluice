// Sluice site: light/dark switch, tabs and visit counts. Without JavaScript the page still shows every panel.
(function () {
  var root = document.documentElement;
  root.classList.add("js");

  // Theme: the system's until the visitor picks one; the choice is remembered in this browser only.
  var toggle = document.getElementById("theme-toggle");
  function current() {
    if (root.dataset.theme) return root.dataset.theme;
    return window.matchMedia && matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
  }
  toggle.addEventListener("click", function () {
    var next = current() === "dark" ? "light" : "dark";
    root.dataset.theme = next;
    try { localStorage.setItem("sluice-theme", next); } catch (e) {}
  });

  // Tabs (WAI-ARIA pattern: click, or arrow keys inside the tab list).
  document.querySelectorAll("[data-tabs]").forEach(function (list) {
    var tabs = Array.prototype.slice.call(list.querySelectorAll('[role="tab"]'));
    function select(tab, focus) {
      tabs.forEach(function (t) {
        var on = t === tab;
        t.setAttribute("aria-selected", on ? "true" : "false");
        t.tabIndex = on ? 0 : -1;
        document.getElementById(t.getAttribute("aria-controls")).hidden = !on;
      });
      if (focus) tab.focus();
    }
    tabs.forEach(function (tab, i) {
      tab.addEventListener("click", function () { select(tab, false); });
      tab.addEventListener("keydown", function (e) {
        var j = e.key === "ArrowRight" ? i + 1 : e.key === "ArrowLeft" ? i - 1 : e.key === "Home" ? 0 : e.key === "End" ? tabs.length - 1 : null;
        if (j === null) return;
        e.preventDefault();
        select(tabs[(j + tabs.length) % tabs.length], true);
      });
    });
    select(tabs.filter(function (t) { return t.getAttribute("aria-selected") === "true"; })[0] || tabs[0], false);
  });

  // Visit counts (#311): GoatCounter, no cookies, nothing stored in the browser. Sends the page view, the referrer and
  // clicks on the download links (data-count="<event name>"). Only the published site counts; a local preview logs.
  var COUNT_URL = "https://sluice.goatcounter.com/count";
  var counting = location.hostname === "zaidx88.github.io";
  function count(params) {
    params.rnd = Math.random().toString(36).slice(2);
    var url = COUNT_URL + "?" + Object.keys(params).map(function (k) {
      return k + "=" + encodeURIComponent(params[k]);
    }).join("&");
    if (!counting) { if (window.console) console.log("count (not sent from " + location.host + "):", url); return; }
    if (!(navigator.sendBeacon && navigator.sendBeacon(url))) new Image().src = url;
  }
  count({ p: location.pathname, t: document.title, r: document.referrer, q: location.search, s: screen.width });
  document.querySelectorAll("[data-count]").forEach(function (link) {
    link.addEventListener("click", function () {
      var name = link.getAttribute("data-count");
      count({ p: name, t: name, e: "true" });
    });
  });

  // One-click downloads and the star count. Two calls to GitHub's public API (no token, nothing stored). If they
  // fail, every link keeps pointing at the releases page and the hero button scrolls to the Download section.
  var REPO = "https://api.github.com/repos/ZaidX88/sluice";
  function getJson(url, done) {
    if (!window.fetch) return;
    fetch(url, { headers: { Accept: "application/vnd.github+json" } })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (data) { if (data) done(data); })
      .catch(function () {});
  }
  function megabytes(bytes) { return (bytes / 1e6).toFixed(bytes < 1e7 ? 1 : 0) + " MB"; }
  function shortCount(n) { return n >= 1000 ? (n / 1000).toFixed(n >= 10000 ? 0 : 1).replace(/\.0$/, "") + "k" : String(n); }

  // The visitor's system: "windows", "deb" (a browser that says it runs on Ubuntu), "linux", or null (macOS, phones…).
  function detectSystem() {
    var ua = navigator.userAgent || "";
    var platform = (navigator.userAgentData && navigator.userAgentData.platform) || navigator.platform || "";
    if (/Android|iPhone|iPad|iPod/i.test(ua)) return null;
    if (/Win/i.test(platform) || /Windows NT/i.test(ua)) return "windows";
    if (/Linux/i.test(platform) || /Linux/i.test(ua)) return /Ubuntu/i.test(ua) ? "deb" : "linux";
    return null;
  }

  getJson(REPO + "/releases/latest", function (release) {
    var version = String(release.tag_name || "").replace(/^v/, "");
    var date = release.published_at ? new Date(release.published_at).toLocaleDateString("en-GB", { day: "numeric", month: "short", year: "numeric" }) : "";
    var assets = release.assets || [];
    var found = {};
    document.querySelectorAll(".dl[data-asset]").forEach(function (card) {
      var pattern = new RegExp(card.getAttribute("data-asset"));
      var asset = assets.filter(function (a) { return pattern.test(a.name); })[0];
      if (!asset) return;
      var sum = assets.filter(function (a) { return a.name === asset.name + ".sha256"; })[0];
      found[card.id] = asset;
      card.querySelector(".file code").textContent = asset.name;
      card.querySelector(".btn").href = asset.browser_download_url;
      card.querySelector(".btn").setAttribute("aria-label", card.querySelector(".btn").textContent + ": " + asset.name + ", " + megabytes(asset.size));
      var sha = card.querySelector(".sha");
      if (sum && sha) { sha.href = sum.browser_download_url; sha.hidden = false; }
    });
    var latest = document.getElementById("dl-latest");
    if (latest && version) {
      latest.insertAdjacentText("afterbegin", "Latest: Sluice " + version + (date ? ", " + date : "") + ". ");
    }

    var hero = document.getElementById("dl-hero");
    var meta = document.getElementById("dl-hero-meta");
    var system = detectSystem();
    var label = null, asset = null;
    if (system === "windows") { asset = found["dl-windows"]; label = "Download for Windows"; }
    else if (system === "deb") { asset = found["dl-deb"]; label = "Download for Ubuntu"; }
    else if (system === "linux") { label = "Download for Linux"; }   // .deb or tar.gz: the visitor picks below
    if (hero && label) {
      hero.textContent = label;
      hero.setAttribute("data-count", "download-hero-" + system);
      if (asset) hero.href = asset.browser_download_url;
    }
    if (meta && version) {
      meta.textContent = "Version " + version + (date ? " · " + date : "") + (asset ? " · " + megabytes(asset.size) : "") +
        (system === "linux" ? " · .deb for Ubuntu 24.04+, tar.gz for other distributions" : "") +
        (system === null ? " · for Windows and Linux" : "");
      meta.hidden = false;
    }
  });

  getJson(REPO, function (repo) {
    var n = repo.stargazers_count;
    var el = document.getElementById("star-count");
    if (!el || typeof n !== "number" || n < 1) return;
    el.textContent = shortCount(n);
    el.setAttribute("aria-label", n + " stars");
    el.hidden = false;
  });
})();
