(function () {
  "use strict";

  var REPO = "Erekle2909/rdr2-coop";
  var API_LATEST = "https://api.github.com/repos/" + REPO + "/releases/latest";
  var RELEASES_PAGE = "https://github.com/" + REPO + "/releases/latest";

  function formatMb(bytes) {
    if (!bytes || typeof bytes !== "number") return "";
    return (bytes / (1024 * 1024)).toFixed(1) + " MB";
  }

  function loadLatestRelease() {
    var btn = document.getElementById("download-btn");
    var meta = document.getElementById("download-meta");
    if (!btn || !meta || typeof fetch !== "function") return;

    var controller = typeof AbortController !== "undefined" ? new AbortController() : null;
    var timer = controller ? setTimeout(function () { controller.abort(); }, 6000) : null;

    fetch(API_LATEST, controller ? { signal: controller.signal, headers: { Accept: "application/vnd.github+json" } } : {})
      .then(function (res) {
        if (!res.ok) throw new Error("HTTP " + res.status);
        return res.json();
      })
      .then(function (rel) {
        if (timer) clearTimeout(timer);
        var assets = Array.isArray(rel.assets) ? rel.assets : [];
        var mainZip = null;
        for (var i = 0; i < assets.length; i++) {
          var a = assets[i];
          if (/^RDR2-Coop-\d.*\.zip$/i.test(a.name) && !/Server|Linux|\.sig$/i.test(a.name)) {
            mainZip = a;
            break;
          }
        }
        if (!mainZip) {
          for (var j = 0; j < assets.length; j++) {
            if (/^RDR2-Coop-Latest\.zip$/i.test(assets[j].name)) {
              mainZip = assets[j];
              break;
            }
          }
        }
        if (mainZip && mainZip.browser_download_url) {
          btn.href = mainZip.browser_download_url;
          var parts = [];
          if (rel.tag_name) parts.push(rel.tag_name);
          var size = formatMb(mainZip.size);
          if (size) parts.push(size);
          parts.push("Direct ZIP (" + mainZip.name + ")");
          meta.textContent = parts.join(" \u2022 ");
        } else {
          btn.href = RELEASES_PAGE;
          meta.textContent = "Opens GitHub Releases \u2014 download RDR2-Coop-<version>.zip";
        }
      })
      .catch(function () {
        if (timer) clearTimeout(timer);
        btn.href = RELEASES_PAGE;
        meta.textContent = "Opens GitHub Releases \u2014 download RDR2-Coop-<version>.zip (not Source code)";
      });
  }

  function setupTabs(tablist) {
    var tabs = Array.prototype.slice.call(tablist.querySelectorAll('[role="tab"]'));
    if (!tabs.length) return;

    function activate(tab) {
      tabs.forEach(function (t) {
        var selected = t === tab;
        t.setAttribute("aria-selected", selected ? "true" : "false");
        t.tabIndex = selected ? 0 : -1;
        var panelId = t.getAttribute("aria-controls");
        var panel = panelId ? document.getElementById(panelId) : null;
        if (panel) panel.hidden = !selected;
      });
    }

    tabs.forEach(function (tab, index) {
      tab.addEventListener("click", function () {
        activate(tab);
      });
      tab.addEventListener("keydown", function (e) {
        var next = null;
        if (e.key === "ArrowRight") next = tabs[(index + 1) % tabs.length];
        else if (e.key === "ArrowLeft") next = tabs[(index - 1 + tabs.length) % tabs.length];
        else if (e.key === "Home") next = tabs[0];
        else if (e.key === "End") next = tabs[tabs.length - 1];
        if (next) {
          e.preventDefault();
          activate(next);
          next.focus();
        }
      });
    });

    return activate;
  }

  function setupCopyButtons() {
    var live = document.getElementById("copy-status");
    var buttons = document.querySelectorAll("[data-copy]");
    buttons.forEach(function (btn) {
      btn.addEventListener("click", function () {
        var text = btn.getAttribute("data-copy");
        if (!text) return;
        var done = function () {
          var original = btn.textContent;
          btn.textContent = "Copied";
          btn.classList.add("copied");
          if (live) live.textContent = "Copied " + text;
          setTimeout(function () {
            btn.textContent = original;
            btn.classList.remove("copied");
          }, 1500);
        };
        if (navigator.clipboard && navigator.clipboard.writeText) {
          navigator.clipboard.writeText(text).then(done).catch(function () {});
        } else {
          var ta = document.createElement("textarea");
          ta.value = text;
          ta.style.position = "fixed";
          ta.style.opacity = "0";
          document.body.appendChild(ta);
          ta.select();
          try { document.execCommand("copy"); done(); } catch (err) {}
          document.body.removeChild(ta);
        }
      });
    });
  }

  function handleHashRouting(tabActivators) {
    var hash = (window.location.hash || "").toLowerCase();
    if (hash === "#tailscale" && tabActivators.tailscale) {
      tabActivators.tailscale();
      var sec = document.getElementById("connect");
      if (sec) sec.scrollIntoView();
    } else if (hash === "#playit" && tabActivators.playit) {
      tabActivators.playit();
      var sec2 = document.getElementById("connect");
      if (sec2) sec2.scrollIntoView();
    } else if (hash === "#host" && tabActivators.host) {
      tabActivators.host();
    } else if (hash === "#guest" && tabActivators.guest) {
      tabActivators.guest();
    }
  }

  document.addEventListener("DOMContentLoaded", function () {
    loadLatestRelease();
    setupCopyButtons();

    var activators = {};
    document.querySelectorAll('[role="tablist"]').forEach(function (list) {
      var activate = setupTabs(list);
      if (!activate) return;
      list.querySelectorAll('[role="tab"][data-tab-key]').forEach(function (tab) {
        activators[tab.getAttribute("data-tab-key")] = function () { activate(tab); };
      });
    });

    handleHashRouting(activators);
    window.addEventListener("hashchange", function () {
      handleHashRouting(activators);
    });
  });
})();
