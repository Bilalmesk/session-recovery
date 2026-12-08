(function () {
  "use strict";

  var root = document.documentElement;
  var themeNames = {
    aurora: "Aurora",
    daylight: "Daylight",
    sakura: "Sakura",
    solar: "Solar"
  };
  var themeColors = {
    aurora: "#080c12",
    daylight: "#f4f7fc",
    sakura: "#fdf6f9",
    solar: "#fdf7f0"
  };
  var themeButtons = Array.prototype.slice.call(document.querySelectorAll("[data-theme-choice]"));
  var themeNote = document.getElementById("theme-note");
  var themeColorMeta = document.querySelector('meta[name="theme-color"]');

  function applyTheme(name, persist) {
    if (!themeNames[name]) name = "aurora";
    root.dataset.theme = name;
    if (themeColorMeta) themeColorMeta.setAttribute("content", themeColors[name]);
    themeButtons.forEach(function (button) {
      button.setAttribute("aria-pressed", button.dataset.themeChoice === name ? "true" : "false");
    });
    if (themeNote) {
      themeNote.textContent = "Previewing " + themeNames[name] + ". This changes only this page.";
    }
    if (persist) {
      try { localStorage.setItem("sr-site-theme", name); } catch (error) { /* private mode */ }
    }
  }

  themeButtons.forEach(function (button) {
    button.addEventListener("click", function () {
      applyTheme(button.dataset.themeChoice, true);
    });
  });

  applyTheme(root.dataset.theme || "aurora", false);

  if (window.matchMedia) {
    var lightQuery = window.matchMedia("(prefers-color-scheme: light)");
    var onSchemeChange = function (event) {
      var saved = null;
      try { saved = localStorage.getItem("sr-site-theme"); } catch (error) { /* ignore */ }
      if (!saved) applyTheme(event.matches ? "daylight" : "aurora", false);
    };
    if (lightQuery.addEventListener) lightQuery.addEventListener("change", onSchemeChange);
    else if (lightQuery.addListener) lightQuery.addListener(onSchemeChange);
  }

  Array.prototype.slice.call(document.querySelectorAll("[data-copy-target]")).forEach(function (button) {
    button.addEventListener("click", function () {
      var target = document.getElementById(button.dataset.copyTarget);
      if (!target) return;
      var text = target.textContent.trim();
      var status = button.parentElement.querySelector(".copy-status");
      var done = function (ok) {
        if (!status) return;
        status.textContent = ok ? "Copied" : "Select and copy";
        window.setTimeout(function () { status.textContent = ""; }, 1800);
      };
      if (navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(text).then(function () { done(true); }, function () { done(false); });
      } else {
        var field = document.createElement("textarea");
        field.value = text;
        field.setAttribute("readonly", "");
        field.style.position = "fixed";
        field.style.opacity = "0";
        document.body.appendChild(field);
        field.select();
        var ok = false;
        try { ok = document.execCommand("copy"); } catch (error) { ok = false; }
        document.body.removeChild(field);
        done(ok);
      }
    });
  });

  var year = document.getElementById("year");
  if (year) year.textContent = String(new Date().getFullYear());
}());
