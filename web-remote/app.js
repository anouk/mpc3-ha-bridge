(function () {
  "use strict";

  const cfg = window.MPC3_CONFIG;
  if (!cfg) {
    document.body.innerHTML = "<pre style='color:#ff5252;padding:20px'>" +
      "config.js missing. Copy config.example.js to config.js and edit.</pre>";
    return;
  }

  const $ = (sel) => document.querySelector(sel);
  const $$ = (sel) => Array.from(document.querySelectorAll(sel));

  const ledTopic = (name) => `${cfg.baseTopic}/led/${name}/state`;
  const volStateTopic = `${cfg.baseTopic}/volume/state`;
  const volSetTopic   = `${cfg.baseTopic}/volume/set`;
  const muteStateTopic = `${cfg.baseTopic}/mute/state`;
  const statusTopic = `${cfg.baseTopic}/status`;
  const btnEventTopic = (name) => `${cfg.baseTopic}/button/${name}/event`;

  $("#topic-base").textContent = cfg.baseTopic;
  $("#cfg-toggle").addEventListener("click", (e) => {
    e.preventDefault();
    const dump = { ...cfg, password: cfg.password ? "(set, " + cfg.password.length + " chars)" : "(empty)" };
    $("#cfg-dump").textContent = JSON.stringify(dump, null, 2);
    $("#cfg-dialog").showModal();
  });

  Object.entries(cfg.buttonLabels || {}).forEach(([name, label]) => {
    const el = document.getElementById("lbl-" + name);
    if (el && label) el.textContent = " " + label;
  });

  const buttons = {};
  $$("[data-name]").forEach((el) => {
    const name = el.dataset.name;
    buttons[name] = el;
    el.addEventListener("click", () => sendPress(name));
  });

  $$("[data-vol]").forEach((el) => {
    el.addEventListener("click", (e) => {
      e.stopPropagation();
      nudgeVolume(parseInt(el.dataset.vol, 10));
    });
  });

  function setLed(name, on) {
    const el = buttons[name];
    if (!el) return;
    el.classList.toggle("lit", on);
  }

  let currentVolume = null;
  const arcFill = document.querySelector(".arc-fill");
  function setVolume(pct) {
    pct = Math.max(0, Math.min(100, pct | 0));
    currentVolume = pct;
    $("#vol-num").textContent = String(pct);
    if (arcFill) {
      // pathLength="100", so dasharray "<V> <100-V>" draws V% of the ring.
      arcFill.setAttribute("stroke-dasharray", `${pct} ${100 - pct}`);
      arcFill.style.stroke = pct >= 90 ? "var(--led-red)"
                           : pct >= 75 ? "var(--led-amber)"
                           : "var(--led-blue)";
    }
  }

  function setConn(state, detail) {
    const dot = $("#conn-dot");
    const txt = $("#conn-text");
    dot.classList.remove("ok", "bad", "warn");
    if (state === "ok") { dot.classList.add("ok"); txt.textContent = "connected"; }
    else if (state === "warn") { dot.classList.add("warn"); txt.textContent = detail || "reconnecting"; }
    else { dot.classList.add("bad"); txt.textContent = detail || "disconnected"; }
  }

  function setAvail(s) {
    const dot = $("#avail-dot");
    const txt = $("#avail-text");
    dot.classList.remove("ok", "bad", "warn");
    if (s === "online")  { dot.classList.add("ok");  txt.textContent = "bridge: online";  document.body.classList.remove("stale"); }
    else if (s === "offline") { dot.classList.add("bad"); txt.textContent = "bridge: offline"; document.body.classList.add("stale"); }
    else { dot.classList.add("warn"); txt.textContent = "bridge: ?"; }
  }

  setConn("warn", "connecting…");
  setAvail("?");

  const client = mqtt.connect(cfg.brokerUrl, {
    username: cfg.username,
    password: cfg.password,
    clientId: "mpc3-web-" + Math.random().toString(16).slice(2, 10),
    reconnectPeriod: 2000,
    connectTimeout: 8000,
    clean: true,
  });

  client.on("connect", () => {
    setConn("ok");
    client.subscribe([
      `${cfg.baseTopic}/led/+/state`,
      volStateTopic,
      muteStateTopic,
      statusTopic,
    ], (err) => {
      if (err) console.error("subscribe failed", err);
    });
  });

  client.on("reconnect", () => setConn("warn", "reconnecting…"));
  client.on("close",     () => setConn("bad"));
  client.on("offline",   () => setConn("bad", "offline"));
  client.on("error",     (e) => { console.error(e); setConn("bad", "error"); });

  client.on("message", (topic, payload) => {
    const msg = payload.toString();
    if (topic === statusTopic) {
      setAvail(msg);
      return;
    }
    if (topic === volStateTopic) {
      const v = parseInt(msg, 10);
      if (!Number.isNaN(v)) setVolume(v);
      return;
    }
    if (topic === muteStateTopic) {
      setLed("mute", msg === "ON");
      return;
    }
    // led/<name>/state
    const m = topic.match(/\/led\/([^/]+)\/state$/);
    if (m) setLed(m[1], msg === "ON");
  });

  function sendPress(name) {
    const el = buttons[name];
    if (el) {
      el.classList.add("pressing");
      setTimeout(() => el.classList.remove("pressing"), 120);
    }
    if (!client.connected) return;
    client.publish(btnEventTopic(name), "pressed", { qos: 0, retain: false });
    setTimeout(() => {
      client.publish(btnEventTopic(name), "released", { qos: 0, retain: false });
    }, cfg.pressHoldMs || 80);
  }

  function nudgeVolume(delta) {
    if (!client.connected || currentVolume === null) return;
    const next = Math.max(0, Math.min(100, currentVolume + delta));
    client.publish(volSetTopic, String(next), { qos: 0, retain: false });
  }
})();
