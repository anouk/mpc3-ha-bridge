(function () {
  "use strict";

  var $ = function (s) { return document.querySelector(s); };
  var $$ = function (s) { return Array.prototype.slice.call(document.querySelectorAll(s)); };

  var buttons = {};
  $$("[data-name]").forEach(function (el) {
    buttons[el.getAttribute("data-name")] = el;
    el.addEventListener("click", function (e) {
      if (e.target.closest && e.target.closest(".vol-step")) return; // children own their clicks
      press(el.getAttribute("data-name"));
    });
  });
  $$("[data-vol]").forEach(function (el) {
    el.addEventListener("click", function (e) {
      e.stopPropagation();
      nudgeVolume(parseInt(el.getAttribute("data-vol"), 10));
    });
  });

  var arcFill = document.querySelector(".arc-fill");
  var currentVolume = 50;

  function setLed(name, on) {
    var el = buttons[name];
    if (el) el.classList.toggle("lit", !!on);
  }
  function setVolume(pct) {
    pct = Math.max(0, Math.min(100, pct | 0));
    currentVolume = pct;
    $("#vol-num").textContent = String(pct);
    if (arcFill) {
      arcFill.setAttribute("stroke-dasharray", pct + " " + (100 - pct));
      arcFill.style.stroke = pct >= 90 ? "var(--led-red)"
                          : pct >= 75 ? "var(--led-amber)"
                          : "var(--led-blue)";
    }
  }
  function applyState(s) {
    if (!s) return;
    if (s.leds) {
      Object.keys(s.leds).forEach(function (k) { setLed(k, s.leds[k]); });
    }
    if (typeof s.volume === "number") setVolume(s.volume);
    if (typeof s.muted === "boolean") setLed("mute", s.muted);
  }
  function setConn(state, detail) {
    var dot = $("#conn-dot"), txt = $("#conn-text");
    dot.classList.remove("ok", "bad", "warn");
    if (state === "ok") { dot.classList.add("ok"); txt.textContent = "connected"; }
    else if (state === "warn") { dot.classList.add("warn"); txt.textContent = detail || "reconnecting"; }
    else { dot.classList.add("bad"); txt.textContent = detail || "disconnected"; }
  }

  // ---- Config / labels ----
  var currentConfig = { title: "MPC3 Panel", labels: {} };

  function applyConfig(c) {
    if (!c) return;
    currentConfig = c;
    if (c.title) {
      document.title = c.title;
      var h = $("#page-title");
      if (h) h.textContent = c.title;
    }
    var labels = c.labels || {};
    Object.keys(labels).forEach(function (k) {
      var node = document.getElementById("lbl-" + k);
      if (node) node.textContent = labels[k] || "";
    });
    // Push to dialog inputs too so they reflect current state.
    Array.prototype.slice.call(document.querySelectorAll("#cfg-form input[name]")).forEach(function (inp) {
      inp.value = labels[inp.name] || "";
    });
    var t = $("#cfg-title");
    if (t) t.value = c.title || "";
  }

  function loadConfig() {
    return fetch("/api/config").then(function (r) { return r.json(); }).then(applyConfig);
  }

  // Dialog handlers
  $("#cfg-open").addEventListener("click", function () {
    var d = $("#cfg-dialog");
    if (d.showModal) d.showModal();
    else d.setAttribute("open", "open"); // fallback
  });

  $("#cfg-form").addEventListener("submit", function (e) {
    var which = (e.submitter && e.submitter.value) || "save";
    if (which !== "save") return; // cancel
    e.preventDefault();
    var body = { title: $("#cfg-title").value, labels: {} };
    Array.prototype.slice.call(document.querySelectorAll("#cfg-form input[name]")).forEach(function (inp) {
      body.labels[inp.name] = inp.value;
    });
    fetch("/api/config", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body)
    }).then(function (r) { return r.json(); }).then(function (saved) {
      applyConfig(saved);
      $("#cfg-dialog").close();
    }).catch(function (err) {
      console.warn("save failed", err);
      alert("Save failed: " + err.message);
    });
  });

  setConn("warn", "connecting…");

  function press(name) {
    var el = buttons[name];
    if (el) {
      el.classList.add("pressing");
      setTimeout(function () { el.classList.remove("pressing"); }, 120);
    }
    fetch("/api/press", {
      method: "POST",
      headers: { "Content-Type": "text/plain" },
      body: name
    }).catch(function (err) { console.warn("press failed", err); });
  }

  function nudgeVolume(delta) {
    var next = Math.max(0, Math.min(100, currentVolume + delta));
    fetch("/api/volume", {
      method: "POST",
      headers: { "Content-Type": "text/plain" },
      body: String(next)
    }).catch(function (err) { console.warn("volume failed", err); });
  }

  // Initial load: state + config in parallel, then open SSE.
  Promise.all([
    fetch("/api/state").then(function (r) { return r.json(); }),
    loadConfig()
  ]).then(function (results) {
    applyState(results[0]);
    setConn("ok");
  }).catch(function () { setConn("bad", "load failed"); });

  function openStream() {
    var es = new EventSource("/api/events");
    es.addEventListener("state", function (e) {
      try { applyState(JSON.parse(e.data)); setConn("ok"); }
      catch (err) { console.warn("bad state frame", err); }
    });
    es.onopen  = function () { setConn("ok"); };
    es.onerror = function () { setConn("warn", "reconnecting…"); };
  }
  openStream();
})();
