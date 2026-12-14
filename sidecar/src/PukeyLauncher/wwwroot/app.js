(() => {
  const host = window.chrome && window.chrome.webview;

  const post = (payload) => {
    if (host) {
      host.postMessage(payload);
    }
  };

  let state = {
    config: {
      role: "host",
      transportMode: "steam",
      hostIp: "192.168.1.209",
      matchPort: 7777,
      syncPort: 7778,
      steamPort: 7779,
      relayUrl: "",
      roomId: "",
      gameDirectory: "",
      showUe4ssConsole: false,
    },
    running: false,
    sidecarAlive: false,
    lanIps: [],
    gameDirValid: false,
    ue4ssInstalled: false,
    installingUe4ss: false,
    modInstalled: false,
    modVersion: "0.1.0",
    update: { checking: false, available: false, latestVersion: "0.1.0", hasDownload: false },
    room: { raw: "Вне комнаты", hostStatus: "offline", guestStatus: "offline", matchState: "idle" },
    steam: { raw: "Steam: не подключён", connected: false, lobbyId: "", overlayOn: null, peerName: "", peerId: "" },
    matchOutcome: null,
    isMaximized: false,
  };

  const logLines = [];
  const $ = (id) => document.getElementById(id);

  // ==================== TABS ====================
  const switchTab = (tabName) => {
    document.querySelectorAll(".tab").forEach((btn) => {
      const active = btn.dataset.tab === tabName;
      btn.classList.toggle("active", active);
      btn.setAttribute("aria-selected", active ? "true" : "false");
    });
    document.querySelectorAll(".tab-panel").forEach((panel) => {
      panel.classList.toggle("active", panel.id === `panel-${tabName}`);
    });
    if (tabName === "console" && $("chk-autoscroll").checked) {
      const box = $("log-box");
      box.scrollTop = box.scrollHeight;
    }
  };

  document.querySelectorAll(".tab").forEach((btn) => {
    btn.addEventListener("click", () => switchTab(btn.dataset.tab));
  });

  $("btn-open-console").addEventListener("click", () => switchTab("console"));
  $("btn-change-transport").addEventListener("click", () => switchTab("settings"));

  // ==================== WINDOW CONTROLS & DRAG ====================
  const titlebar = $("titlebar");
  titlebar.addEventListener("mousedown", (e) => {
    if (e.button !== 0) return;
    if (e.target.closest("button, input, select, a")) return;
    post({ type: "windowDrag" });
  });
  titlebar.addEventListener("dblclick", (e) => {
    if (e.target.closest("button, input, select, a")) return;
    post({ type: "windowToggleMaximize" });
  });

  $("btn-min").addEventListener("click", () => post({ type: "windowMinimize" }));
  $("btn-max").addEventListener("click", () => post({ type: "windowToggleMaximize" }));
  $("btn-close").addEventListener("click", () => post({ type: "windowClose" }));

  // ==================== ROLE & CONFIG ====================
  const pushConfigPatch = (patch, notify = false) => {
    state.config = { ...state.config, ...patch };
    render();
    post({ type: "saveConfig", ...state.config, notify });
  };

  $("role-host").addEventListener("click", () => {
    if (!state.running) pushConfigPatch({ role: "host" });
  });
  $("role-guest").addEventListener("click", () => {
    if (!state.running) pushConfigPatch({ role: "guest" });
  });

  const bindInputSave = (el, key, isInt = false) => {
    el.addEventListener("change", () => {
      const val = isInt ? parseInt(el.value, 10) || 7777 : el.value.trim();
      pushConfigPatch({ [key]: val });
    });
  };

  bindInputSave($("inp-host-ip"), "hostIp");
  bindInputSave($("inp-match-port"), "matchPort", true);
  bindInputSave($("inp-sync-port"), "syncPort", true);
  bindInputSave($("inp-lan-room"), "roomId");
  bindInputSave($("inp-relay-url"), "relayUrl");
  bindInputSave($("inp-relay-room"), "roomId");

  $("btn-gen-lan-room").addEventListener("click", () => post({ type: "generateRoomCode" }));
  $("btn-gen-relay-room").addEventListener("click", () => post({ type: "generateRoomCode" }));

  $("btn-copy-lobby").addEventListener("click", () => {
    if (state.steam.lobbyId) post({ type: "copyText", text: state.steam.lobbyId });
  });
  $("btn-copy-lan-ip").addEventListener("click", () => {
    const val = $("inp-host-ip").value.trim();
    if (val) post({ type: "copyText", text: val });
  });
  $("btn-copy-lan-room").addEventListener("click", () => {
    const val = $("inp-lan-room").value.trim();
    if (val) post({ type: "copyText", text: val });
  });
  $("btn-copy-relay-room").addEventListener("click", () => {
    const val = $("inp-relay-room").value.trim();
    if (val) post({ type: "copyText", text: val });
  });

  // ==================== ACTIONS ====================
  $("btn-start").addEventListener("click", () => {
    post({ type: "start", config: collectCurrentConfig() });
  });
  $("btn-stop").addEventListener("click", () => post({ type: "stop" }));
  $("btn-launch-game").addEventListener("click", () => {
    post({ type: "launchGame", gameDirectory: $("set-game-dir").value.trim() || state.config.gameDirectory });
  });
  $("btn-steam-invite").addEventListener("click", () => post({ type: "steamInvite" }));

  $("btn-ready-main").addEventListener("click", () => {
    const isHost = state.config.role !== "guest";
    const myStatus = isHost ? state.room.hostStatus : state.room.guestStatus;
    const cmd = myStatus === "ready" ? "unready" : "ready";
    post({ type: "lobbyCommand", command: cmd });
  });

  $("btn-firewall-inline").addEventListener("click", () => post({ type: "openFirewall" }));
  $("btn-firewall-settings").addEventListener("click", () => post({ type: "openFirewall" }));

  // ==================== SETTINGS ====================
  $("btn-detect-game").addEventListener("click", () => post({ type: "detectGameDir" }));
  $("btn-browse-game").addEventListener("click", () => post({ type: "browseGameDir" }));
  $("btn-check-mod").addEventListener("click", () => post({ type: "checkUpdateMod" }));
  $("btn-install-ue4ss").addEventListener("click", () => post({ type: "installUe4ss" }));
  $("btn-check-github").addEventListener("click", () => post({ type: "checkGitHubUpdate" }));
  $("btn-hdr-update").addEventListener("click", () => post({ type: "applyGitHubUpdate" }));
  $("btn-reset-settings").addEventListener("click", () => post({ type: "resetConfig" }));

  $("chk-ue4ss-console").addEventListener("change", (e) => {
    pushConfigPatch({ showUe4ssConsole: !!e.target.checked }, true);
  });

  $("btn-save-settings").addEventListener("click", () => {
    const checkedRadio = document.querySelector('input[name="def-transport"]:checked');
    const patch = {
      gameDirectory: $("set-game-dir").value.trim(),
      transportMode: checkedRadio ? checkedRadio.value : state.config.transportMode,
      matchPort: parseInt($("set-match-port").value, 10) || 7777,
      syncPort: parseInt($("set-sync-port").value, 10) || 7778,
      relayUrl: $("set-relay-url").value.trim(),
      showUe4ssConsole: $("chk-ue4ss-console").checked,
    };
    pushConfigPatch(patch, true);
  });

  // ==================== CONSOLE ====================
  const sendCmd = () => {
    const cmd = $("inp-cmd").value.trim();
    if (!cmd || !state.sidecarAlive) return;
    post({ type: "sidecarCommand", command: cmd });
    $("inp-cmd").value = "";
  };

  $("btn-send-cmd").addEventListener("click", sendCmd);
  $("inp-cmd").addEventListener("keydown", (e) => {
    if (e.key === "Enter") {
      e.preventDefault();
      sendCmd();
    }
  });

  $("btn-clear-log").addEventListener("click", () => {
    logLines.length = 0;
    $("log-box").innerHTML = "";
    $("console-last-line").textContent = "Лог очищен.";
    post({ type: "clearLogs" });
  });

  $("btn-copy-log").addEventListener("click", () => {
    const text = logLines.map((l) => `[${l.time}] ${l.text}`).join("\n");
    if (text) post({ type: "copyText", text });
  });

  // ==================== HELPERS ====================
  function collectCurrentConfig() {
    const cfg = { ...state.config };
    if (cfg.transportMode === "lan") {
      if (cfg.role === "guest") cfg.hostIp = $("inp-host-ip").value.trim();
      cfg.matchPort = parseInt($("inp-match-port").value, 10) || 7777;
      cfg.syncPort = parseInt($("inp-sync-port").value, 10) || 7778;
      cfg.roomId = $("inp-lan-room").value.trim();
    } else if (cfg.transportMode === "relay") {
      cfg.relayUrl = $("inp-relay-url").value.trim();
      cfg.roomId = $("inp-relay-room").value.trim();
    }
    return cfg;
  }

  function setStep(id, status, numText) {
    const el = $(id);
    el.classList.remove("active", "done");
    if (status === "active") el.classList.add("active");
    if (status === "done") el.classList.add("done");
    el.querySelector(".step-num").textContent = status === "done" ? "✓" : numText;
  }

  function applySlotStatus(slotEl, statusEl, status) {
    slotEl.classList.toggle("is-ready", status === "ready");
    slotEl.classList.toggle("is-online", status === "online");
    statusEl.className = "slot-status";

    if (status === "ready") {
      statusEl.classList.add("ready");
      statusEl.innerHTML = '<span class="dot dot-green"></span><span>Готов</span>';
    } else if (status === "online") {
      statusEl.classList.add("online");
      statusEl.innerHTML = '<span class="dot dot-cyan"></span><span>Подключён</span>';
    } else {
      statusEl.innerHTML = '<span class="dot dot-muted"></span><span>Не в сети</span>';
    }
  }

  function showToast(text, kind = "info") {
    const hostEl = $("toast-host");
    const el = document.createElement("div");
    el.className = `toast ${kind}`;
    el.textContent = text;
    hostEl.appendChild(el);
    setTimeout(() => {
      el.style.opacity = "0";
      el.style.transition = "opacity 0.25s";
      setTimeout(() => el.remove(), 260);
    }, 2600);
  }

  function appendLogEntry(entry) {
    logLines.push(entry);
    if (logLines.length > 500) logLines.shift();

    const box = $("log-box");
    const row = document.createElement("div");
    row.className = `log-line log-${entry.level || "info"}`;

    const timeSpan = document.createElement("span");
    timeSpan.className = "log-time";
    timeSpan.textContent = `[${entry.time}]`;

    const textSpan = document.createElement("span");
    textSpan.className = "log-text";
    textSpan.textContent = entry.text;

    row.appendChild(timeSpan);
    row.appendChild(textSpan);
    box.appendChild(row);

    while (box.childElementCount > 500) {
      box.removeChild(box.firstChild);
    }

    if ($("chk-autoscroll").checked) {
      box.scrollTop = box.scrollHeight;
    }

    $("console-last-line").textContent = `[${entry.time}] ${entry.text}`;
  }

  // ==================== RENDER ====================
  function render() {
    const { config, running, sidecarAlive, lanIps, gameDirValid, ue4ssInstalled, installingUe4ss, modInstalled, modVersion, update, room, steam, matchOutcome, isMaximized } = state;
    const isHost = config.role !== "guest";
    const mode = config.transportMode || "steam";
    const bothOnline = room.hostStatus !== "offline" && room.guestStatus !== "offline";
    const matchLive = room.matchState === "playing" || room.matchState === "finished";
    const myStatus = isHost ? room.hostStatus : room.guestStatus;

    // Header
    const verLabel = `v${modVersion}`;
    $("hdr-version").textContent = verLabel;
    $("hdr-mod-text").textContent = `Мод: ${verLabel}`;
    $("hdr-mod-dot").className = `dot ${modInstalled ? "dot-green" : "dot-amber"}`;
    $("btn-max").textContent = isMaximized ? "❐" : "□";

    const netDot = $("hdr-net-dot");
    const netText = $("hdr-net-text");
    if (mode === "steam") {
      netDot.className = `dot ${steam.connected ? "dot-green" : running ? "dot-amber" : "dot-muted"}`;
      netText.textContent = steam.connected ? "Steam: ОК" : "Steam";
    } else if (mode === "lan") {
      netDot.className = `dot ${running ? "dot-green" : "dot-muted"}`;
      netText.textContent = `LAN:${config.matchPort}`;
    } else {
      netDot.className = `dot ${running ? "dot-green" : "dot-muted"}`;
      netText.textContent = "Relay";
    }

    // Subtitle
    const subMap = {
      steam: "Режим: Steam (Пригласить друга)",
      lan: "Режим: LAN / Direct TCP",
      relay: "Режим: WebSocket Relay",
    };
    $("lobby-subtitle").textContent = subMap[mode] || subMap.steam;
    $("step-2-label").textContent = mode === "steam"
      ? (isHost ? "Игра и инвайт" : "Игра и вход")
      : "Подключение";

    // Stepper state (1 -> 2 -> 3 -> 4)
    if (!running) {
      setStep("step-1", "active", "1");
      setStep("step-2", "idle", "2");
      setStep("step-3", "idle", "3");
      setStep("step-4", "idle", "4");
    } else if (!bothOnline && !matchLive) {
      setStep("step-1", "done", "1");
      setStep("step-2", "active", "2");
      setStep("step-3", "idle", "3");
      setStep("step-4", "idle", "4");
    } else if (!matchLive) {
      setStep("step-1", "done", "1");
      setStep("step-2", "done", "2");
      setStep("step-3", "active", "3");
      setStep("step-4", "idle", "4");
    } else {
      setStep("step-1", "done", "1");
      setStep("step-2", "done", "2");
      setStep("step-3", "done", "3");
      setStep("step-4", room.matchState === "finished" ? "done" : "active", "4");
    }

    // Roles
    $("role-host").classList.toggle("active", isHost);
    $("role-guest").classList.toggle("active", !isHost);
    $("role-host").disabled = running;
    $("role-guest").disabled = running;
    $("tag-host-you").classList.toggle("hidden", !isHost);
    $("tag-guest-you").classList.toggle("hidden", isHost);

    // Transport context visibility
    $("ctx-steam").classList.toggle("hidden", mode !== "steam");
    $("ctx-lan").classList.toggle("hidden", mode !== "lan");
    $("ctx-relay").classList.toggle("hidden", mode !== "relay");

    // Steam context + clear next-step hint
    const overlayPill = $("steam-overlay-pill");
    const overlayDot = $("steam-overlay-dot");
    const overlayText = $("steam-overlay-text");
    overlayPill.className = "pill pill-overlay";
    if (steam.overlayOn === true) {
      overlayPill.classList.add("on");
      overlayDot.className = "dot dot-green";
      overlayText.textContent = "Overlay: вкл";
    } else if (steam.overlayOn === false) {
      overlayPill.classList.add("off");
      overlayDot.className = "dot dot-amber";
      overlayText.textContent = "Overlay: выкл";
    } else {
      overlayDot.className = "dot dot-muted";
      overlayText.textContent = "Steam: ожидание";
    }

    $("steam-lobby-wrap").classList.toggle("hidden", !steam.lobbyId);
    $("steam-lobby-id").textContent = steam.lobbyId || "—";

    const hintEl = $("next-action-hint");
    if (!running) {
      hintEl.textContent = isHost
        ? "Шаг 1: нажми «Запустить Host» внизу."
        : "Шаг 1: нажми «Запустить Guest» внизу.";
    } else if (!bothOnline && !matchLive) {
      hintEl.textContent = isHost
        ? "Шаг 2: запусти игру и нажми «Пригласить через Steam» (или F5 в игре)."
        : "Шаг 2: запусти игру и прими приглашение друга в Steam.";
    } else if (!matchLive) {
      hintEl.textContent = myStatus === "ready"
        ? "Ты готов! Ждём подтверждения от второго игрока…"
        : "Шаг 3: оба игрока в комнате! Нажми «Готов к матчу».";
    } else {
      hintEl.textContent = room.matchState === "finished"
        ? "Партия завершена. Можно запустить новую или выйти."
        : "Матч идёт — переключайся в окно игры!";
    }

    // LAN context
    const lanIpInput = $("inp-host-ip");
    if (isHost) {
      $("lan-ip-label").textContent = "Твой LAN IP:";
      lanIpInput.value = lanIps.length > 0 ? lanIps[0] : "не определён";
      lanIpInput.disabled = true;
    } else {
      $("lan-ip-label").textContent = "Host IP:";
      if (document.activeElement !== lanIpInput) lanIpInput.value = config.hostIp || "";
      lanIpInput.disabled = running;
    }
    if (document.activeElement !== $("inp-match-port")) $("inp-match-port").value = config.matchPort;
    if (document.activeElement !== $("inp-sync-port")) $("inp-sync-port").value = config.syncPort;
    if (document.activeElement !== $("inp-lan-room")) $("inp-lan-room").value = config.roomId || "";
    $("inp-match-port").disabled = running;
    $("inp-sync-port").disabled = running;
    $("inp-lan-room").disabled = running;
    $("btn-gen-lan-room").disabled = running;
    $("btn-firewall-inline").classList.toggle("hidden", !isHost);

    // Relay context
    if (document.activeElement !== $("inp-relay-url")) $("inp-relay-url").value = config.relayUrl || "";
    if (document.activeElement !== $("inp-relay-room")) $("inp-relay-room").value = config.roomId || "";
    $("inp-relay-url").disabled = running;
    $("inp-relay-room").disabled = running;
    $("btn-gen-relay-room").disabled = running;

    // Lobby slots
    $("room-raw-badge").textContent = bothOnline
      ? (matchLive ? "Матч активен" : "2 / 2 в комнате")
      : running ? "1 / 2 ожидание" : "Не запущено";
    applySlotStatus($("slot-host"), $("slot-host-status"), room.hostStatus);
    applySlotStatus($("slot-guest"), $("slot-guest-status"), room.guestStatus);
    $("avatar-guest-img").classList.toggle("avatar-dim", room.guestStatus === "offline");

    if (isHost) {
      $("slot-host-meta").textContent = running ? "Локальный хост (A)" : "Готов к запуску";
      $("slot-guest-meta").textContent = steam.peerId
        ? `${steam.peerName || "Друг"} (${steam.peerId})`
        : room.guestStatus !== "offline"
          ? "Подключён по сети"
          : "Ожидает подключения…";
    } else {
      $("slot-host-meta").textContent = steam.peerId
        ? `${steam.peerName || "Хост"} (${steam.peerId})`
        : room.hostStatus !== "offline"
          ? "Хост в сети"
          : "Ожидает хоста…";
      $("slot-guest-meta").textContent = running ? "Локальный клиент (B)" : "Готов к подключению";
    }

    // Match banner
    const matchBanner = $("match-banner");
    const matchText = $("match-state-text");
    matchBanner.className = "match-banner";
    const stateLabels = {
      idle: "ОЖИДАНИЕ",
      connecting: "ПОДКЛЮЧЕНИЕ",
      waiting: bothOnline ? "ОБА В ЛОББИ" : "ЖДЁМ ИГРОКА",
      playing: "МАТЧ ИДЁТ",
      finished: "ЗАВЕРШЁН",
    };
    matchText.textContent = stateLabels[room.matchState] || "ОЖИДАНИЕ";
    if (room.matchState === "playing") matchBanner.classList.add("playing");
    if (room.matchState === "finished") matchBanner.classList.add("finished");

    // Outcome
    const outcomeBox = $("outcome-box");
    const outcomeText = $("outcome-text");
    if (matchOutcome) {
      outcomeBox.classList.add("has-result");
      outcomeText.className = "";
      outcomeText.textContent = matchOutcome;
    } else {
      outcomeBox.classList.remove("has-result");
      outcomeText.className = "outcome-empty";
      outcomeText.textContent = "— Нет результатов —";
    }

    // Sequential CTA Bar
    const btnStart = $("btn-start");
    const btnReady = $("btn-ready-main");
    const btnLaunch = $("btn-launch-game");
    const btnInvite = $("btn-steam-invite");
    const btnStop = $("btn-stop");

    $("btn-start-label").textContent = isHost
      ? "Запустить Host (обновить мод)"
      : "Запустить Guest (обновить мод)";

    // Show Start only before running
    btnStart.classList.toggle("hidden", running);
    // Show prominent Ready toggle when running and both players are online (before MatchStarted)
    const showReady = running && bothOnline && !matchLive;
    btnReady.classList.toggle("hidden", !showReady);
    if (showReady) {
      $("btn-ready-label").textContent = myStatus === "ready" ? "Отменить готовность" : "Готов к матчу";
      btnReady.classList.toggle("btn-cta-green", myStatus !== "ready");
      btnReady.classList.toggle("btn-subtle", myStatus === "ready");
    }

    // Show Steam Invite for Host when running in Steam mode (and match not started yet)
    const showInvite = running && mode === "steam" && isHost && !matchLive;
    btnInvite.classList.toggle("hidden", !showInvite);
    btnInvite.disabled = !running;

    // Highlight Launch Game on Step 2
    btnLaunch.classList.toggle("btn-cta-pulse", running && !bothOnline && !matchLive);
    btnInvite.classList.toggle("btn-cta-pulse", showInvite && !bothOnline);

    // Show Stop when running
    btnStop.classList.toggle("hidden", !running);

    // Settings tab sync
    if (document.activeElement !== $("set-game-dir")) $("set-game-dir").value = config.gameDirectory || "";
    $("set-game-dir").disabled = running;

    const gStatus = $("set-game-status");
    gStatus.className = `pill pill-game-status${gameDirValid ? "" : " warn"}`;
    gStatus.textContent = gameDirValid ? "✓ Игра найдена" : "⚠ Папка не найдена";

    const mStatus = $("set-mod-status");
    mStatus.className = `pill pill-game-status${modInstalled ? "" : " warn"}`;
    mStatus.textContent = modInstalled ? "✓ Мод" : "⚠ Нет мода";
    $("set-mod-ver").textContent = verLabel;

    const uStatus = $("set-ue4ss-status");
    uStatus.className = `pill pill-game-status${ue4ssInstalled ? "" : " warn"}`;
    uStatus.textContent = ue4ssInstalled ? "✓ UE4SS" : "⚠ Нет UE4SS";

    $("chk-ue4ss-console").checked = !!config.showUe4ssConsole;
    $("btn-install-ue4ss").disabled = installingUe4ss || running;
    $("btn-install-ue4ss").textContent = installingUe4ss ? "⏳ Установка…" : (ue4ssInstalled ? "↻ Переустановить UE4SS" : "⬇ Установить UE4SS");

    const updBtn = $("btn-hdr-update");
    const canAutoUpd = update && update.available && update.hasDownload;
    updBtn.classList.toggle("hidden", !canAutoUpd);
    if (canAutoUpd) updBtn.textContent = `⬆ Обновить до v${update.latestVersion}`;
    $("btn-check-github").disabled = !!(update && update.checking);
    $("btn-check-github").textContent = update && update.checking ? "⏳ Проверка…" : "☁ Проверить GitHub";

    document.querySelectorAll('input[name="def-transport"]').forEach((r) => {
      r.checked = r.value === mode;
      r.disabled = running;
    });
    if (document.activeElement !== $("set-match-port")) $("set-match-port").value = config.matchPort;
    if (document.activeElement !== $("set-sync-port")) $("set-sync-port").value = config.syncPort;
    if (document.activeElement !== $("set-relay-url")) $("set-relay-url").value = config.relayUrl || "";

    // Console tab
    $("btn-send-cmd").disabled = !sidecarAlive;
    $("console-state-hint").textContent = sidecarAlive ? "Sidecar активен" : "Sidecar не запущен";
  }

  // ==================== RECEIVE FROM C# ====================
  if (host) {
    host.addEventListener("message", (event) => {
      const msg = event.data;
      if (!msg || !msg.type) return;

      if (msg.type === "state") {
        state = { ...state, ...msg };
        render();
      } else if (msg.type === "log" && msg.entry) {
        appendLogEntry(msg.entry);
      } else if (msg.type === "toast") {
        showToast(msg.text, msg.kind);
      }
    });

    post({ type: "init" });
  } else {
    render();
  }
})();
