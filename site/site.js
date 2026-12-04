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
})();
