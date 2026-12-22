(() => {
  const host = window.chrome && window.chrome.webview;

  const post = (payload) => {
    if (host) {
      host.postMessage(payload);
    }
  };

  const I18N = {
    ru: {
      tabPlay: "Игра",
      tabSettings: "Настройки",
      tabConsole: "Консоль",
      pageTitle: "ОНЛАЙН-МАТЧ",
      changeMode: "сменить режим ->",
      step1: "Роль и запуск",
      step2Host: "Игра и инвайт",
      step2Guest: "Игра и вход",
      step2Lan: "Подключение",
      step3: "Готовность",
      step4: "Матч",
      hostBadge: "Host (Игрок A)",
      hostTitle: "Создать комнату",
      guestBadge: "Guest (Игрок B)",
      guestTitle: "Присоединиться",
      playersTitle: "Игроки в комнате",
      youTag: "Вы",
      matchStatusTitle: "Статус матча",
      outcomeTitle: "Итог матча",
      launchGame: "Запустить игру",
      inviteSteam: "Пригласить через Steam",
      stopBtn: "Остановить",
      consolePeek: "Консоль",
      settingsTitle: "Настройки лаунчера",
      settingsSub: "Путь к игре, установка мода, способ подключения и сетевые порты.",
      gameDirLabel: "Папка игры:",
      gameDirDesc: "Корневая папка с игрой (Steam / локальная копия).",
      autoDetect: "Найти авто",
      browse: "Обзор...",
      modCardTitle: "Мод и UE4SS:",
      modCardDesc: "Автоустановка UE4SS, обновление мода и проверка релизов на GitHub.",
      showUe4ssConsole: "Показывать дебаг-окна UE4SS (для отладки)",
      updateGameFiles: "Обновить файлы в игре",
      netCardTitle: "Способ подключения и сеть",
      netCardDesc: "Для игры с другом через Steam менять ничего не нужно.",
      trSteamName: "Steam (Пригласить друга)",
      trSteamDesc: "Основной режим: работает без портов и IP (рекомендуется).",
      trLanDesc: "Прямое подключение по локальной сети + проверка версий (SHA-256).",
      matchPortLabel: "Порт матча (TCP)",
      syncPortLabel: "Порт LAN-проверки",
      openFirewall: "Открыть порты TCP в Windows Firewall",
      resetSettings: "Сбросить настройки",
      saveSettings: "Сохранить",
      consoleDev: "Консоль / Dev",
      clearLog: "Очистить",
      copyLog: "Копировать лог",
      autoScroll: "Автопрокрутка",
      sidecarCmd: "Команда Sidecar:",
      sendBtn: "Отправить",
      modLabel: "Мод",
      steamOk: "Steam: ОК",
      subSteam: "Режим: Steam (Пригласить друга)",
      subLan: "Режим: LAN / Direct TCP",
      subRelay: "Режим: WebSocket Relay",
      overlayOn: "Overlay: вкл",
      overlayOff: "Overlay: выкл",
      steamWait: "Steam: ожидание",
      hintStep1Host: "Шаг 1: нажми «Запустить Host» внизу.",
      hintStep1Guest: "Шаг 1: нажми «Запустить Guest» внизу.",
      hintStep2Host: "Шаг 2: запусти игру и нажми «Пригласить через Steam» (или F5 в игре).",
      hintStep2Guest: "Шаг 2: запусти игру и прими приглашение друга в Steam.",
      hintStep3Wait: "Ты готов! Ждём подтверждения от второго игрока…",
      hintStep3Ready: "Шаг 3: оба игрока в комнате! Нажми «Готов к матчу».",
      hintFinished: "Партия завершена. Можно запустить новую или выйти.",
      hintPlaying: "Матч идёт — переключайся в окно игры!",
      yourLanIp: "Твой LAN IP:",
      notDetected: "не определён",
      roomLive: "Матч активен",
      room2of2: "2 / 2 в комнате",
      room1of2: "1 / 2 ожидание",
      roomIdle: "Не запущено",
      stReady: "Готов",
      stOnline: "Подключён",
      stOffline: "Не в сети",
      metaHostLocal: "Локальный хост (A)",
      metaHostReady: "Готов к запуску",
      metaGuestLocal: "Локальный клиент (B)",
      metaGuestReady: "Готов к подключению",
      metaFriend: "Друг",
      metaHost: "Хост",
      metaNetConnected: "Подключён по сети",
      metaHostOnline: "Хост в сети",
      metaWaitPeer: "Ожидает подключения…",
      metaWaitHost: "Ожидает хоста…",
      msIdle: "ОЖИДАНИЕ",
      msConnecting: "ПОДКЛЮЧЕНИЕ",
      msWaitingBoth: "ОБА В ЛОББИ",
      msWaitingOne: "ЖДЁМ ИГРОКА",
      msPlaying: "МАТЧ ИДЁТ",
      msFinished: "ЗАВЕРШЁН",
      noOutcome: "— Нет результатов —",
      startHost: "Запустить Host (обновить мод)",
      startGuest: "Запустить Guest (обновить мод)",
      unreadyBtn: "Отменить готовность",
      readyBtn: "Готов к матчу",
      gameFound: "Игра найдена",
      gameMissing: "Папка не найдена",
      modOk: "Мод",
      modMissing: "Нет мода",
      ue4ssOk: "UE4SS",
      ue4ssMissing: "Нет UE4SS",
      ue4ssInstalling: "Установка…",
      ue4ssReinstall: "Переустановить UE4SS",
      ue4ssInstall: "Установить UE4SS",
      updTo: "Обновить до",
      checking: "Проверка…",
      checkGithub: "Проверить GitHub",
      sidecarActive: "Sidecar активен",
      sidecarOff: "Sidecar не запущен",
      logCleared: "Лог очищен.",
      ue4ssBannerTitle: "UE4SS не установлен в папке игры",
      ue4ssBannerDesc: "Без UE4SS игра не загрузит мод и Steam-шлюз. Установи в 1 клик перед запуском.",
    },
    en: {
      tabPlay: "Play",
      tabSettings: "Settings",
      tabConsole: "Console",
      pageTitle: "ONLINE MATCH",
      changeMode: "change mode ->",
      step1: "Role & Start",
      step2Host: "Game & Invite",
      step2Guest: "Game & Join",
      step2Lan: "Connect",
      step3: "Ready Up",
      step4: "Match",
      hostBadge: "Host (Player A)",
      hostTitle: "Create Room",
      guestBadge: "Guest (Player B)",
      guestTitle: "Join Friend",
      playersTitle: "Players in Room",
      youTag: "You",
      matchStatusTitle: "Match Status",
      outcomeTitle: "Match Result",
      launchGame: "Launch Game",
      inviteSteam: "Invite via Steam",
      stopBtn: "Stop",
      consolePeek: "Console",
      settingsTitle: "Launcher Settings",
      settingsSub: "Game folder, mod installation, connection mode & network ports.",
      gameDirLabel: "Game Folder:",
      gameDirDesc: "Root folder of the game (Steam / local copy).",
      autoDetect: "Auto-detect",
      browse: "Browse...",
      modCardTitle: "Mod & UE4SS:",
      modCardDesc: "Auto-install UE4SS, update mod files & check GitHub releases.",
      showUe4ssConsole: "Show UE4SS debug console windows (for debugging)",
      updateGameFiles: "Update Game Files",
      netCardTitle: "Connection & Network",
      netCardDesc: "For Steam play with a friend, you don't need to change anything.",
      trSteamName: "Steam (Invite Friend)",
      trSteamDesc: "Recommended: works out of the box without port forwarding or IPs.",
      trLanDesc: "Direct local network connection with version check (SHA-256).",
      matchPortLabel: "Match Port (TCP)",
      syncPortLabel: "LAN Verify Port",
      openFirewall: "Open TCP Ports in Windows Firewall",
      resetSettings: "Reset Defaults",
      saveSettings: "Save",
      consoleDev: "Console / Dev",
      clearLog: "Clear",
      copyLog: "Copy Log",
      autoScroll: "Auto-scroll",
      sidecarCmd: "Sidecar Command:",
      sendBtn: "Send",
      modLabel: "Mod",
      steamOk: "Steam: OK",
      subSteam: "Mode: Steam (Invite Friend)",
      subLan: "Mode: LAN / Direct TCP",
      subRelay: "Mode: WebSocket Relay",
      overlayOn: "Overlay: ON",
      overlayOff: "Overlay: OFF",
      steamWait: "Steam: waiting",
      hintStep1Host: "Step 1: click «Start Host» below.",
      hintStep1Guest: "Step 1: click «Start Guest» below.",
      hintStep2Host: "Step 2: launch the game and click «Invite via Steam» (or press F5 in-game).",
      hintStep2Guest: "Step 2: launch the game and accept your friend's Steam invite.",
      hintStep3Wait: "You're ready! Waiting for the other player…",
      hintStep3Ready: "Step 3: both players connected! Click «Ready for Match».",
      hintFinished: "Match finished. You can start a new one or stop.",
      hintPlaying: "Match is live — switch to the game window!",
      yourLanIp: "Your LAN IP:",
      notDetected: "not detected",
      roomLive: "Match active",
      room2of2: "2 / 2 in room",
      room1of2: "1 / 2 waiting",
      roomIdle: "Idle",
      stReady: "Ready",
      stOnline: "Connected",
      stOffline: "Offline",
      metaHostLocal: "Local Host (A)",
      metaHostReady: "Ready to start",
      metaGuestLocal: "Local Guest (B)",
      metaGuestReady: "Ready to join",
      metaFriend: "Friend",
      metaHost: "Host",
      metaNetConnected: "Connected over network",
      metaHostOnline: "Host online",
      metaWaitPeer: "Waiting for friend…",
      metaWaitHost: "Waiting for host…",
      msIdle: "WAITING",
      msConnecting: "CONNECTING",
      msWaitingBoth: "IN LOBBY",
      msWaitingOne: "WAITING",
      msPlaying: "MATCH LIVE",
      msFinished: "FINISHED",
      noOutcome: "— No results yet —",
      startHost: "Start Host (update mod)",
      startGuest: "Start Guest (update mod)",
      unreadyBtn: "Cancel Ready",
      readyBtn: "Ready for Match",
      gameFound: "Game Found",
      gameMissing: "Not Found",
      modOk: "Mod",
      modMissing: "No Mod",
      ue4ssOk: "UE4SS",
      ue4ssMissing: "No UE4SS",
      ue4ssInstalling: "Installing…",
      ue4ssReinstall: "Reinstall UE4SS",
      ue4ssInstall: "Install UE4SS",
      updTo: "Update to",
      checking: "Checking…",
      checkGithub: "Check GitHub",
      sidecarActive: "Sidecar active",
      sidecarOff: "Sidecar stopped",
      logCleared: "Log cleared.",
      ue4ssBannerTitle: "UE4SS is not installed in the game folder",
      ue4ssBannerDesc: "Without UE4SS the game cannot load the mod or Steam gateway. Install it in 1 click before starting.",
    },
  };

  const svgIcon = (name, cls = "ic ic-sm") =>
    `<svg class="${cls}" aria-hidden="true"><use href="#ic-${name}"/></svg>`;

  const setIconText = (el, iconName, label) => {
    el.innerHTML = `${svgIcon(iconName)}<span></span>`;
    el.lastElementChild.textContent = label;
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
      language: "ru",
    },
    running: false,
    sidecarAlive: false,
    lanIps: [],
    gameDirValid: false,
    ue4ssInstalled: false,
    installingUe4ss: false,
    modInstalled: false,
    modVersion: "0.1.3",
    update: { checking: false, available: false, latestVersion: "0.1.3", hasDownload: false },
    room: { raw: "Вне комнаты", hostStatus: "offline", guestStatus: "offline", matchState: "idle" },
    steam: { raw: "Steam: не подключён", connected: false, lobbyId: "", overlayOn: null, peerName: "", peerId: "" },
    matchOutcome: null,
    isMaximized: false,
  };

  const logLines = [];
  const $ = (id) => document.getElementById(id);

  const lang = () => (state.config.language === "en" ? "en" : "ru");
  const t = (key) => (I18N[lang()] && I18N[lang()][key]) || I18N.ru[key] || key;

  function applyStaticI18n() {
    document.querySelectorAll("[data-i18n]").forEach((el) => {
      const key = el.getAttribute("data-i18n");
      if (key) el.textContent = t(key);
    });
    $("btn-lang").textContent = lang().toUpperCase();
  }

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

  // Language toggle
  $("btn-lang").addEventListener("click", () => {
    const next = lang() === "ru" ? "en" : "ru";
    pushConfigPatch({ language: next });
  });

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
  $("btn-banner-install-ue4ss").addEventListener("click", () => post({ type: "installUe4ss" }));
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
    $("console-last-line").textContent = t("logCleared");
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
    const numEl = el.querySelector(".step-num");
    if (status === "done") {
      numEl.innerHTML = svgIcon("check", "ic ic-sm");
    } else {
      numEl.textContent = numText;
    }
  }

  function applySlotStatus(slotEl, statusEl, status) {
    slotEl.classList.toggle("is-ready", status === "ready");
    slotEl.classList.toggle("is-online", status === "online");
    statusEl.className = "slot-status";

    if (status === "ready") {
      statusEl.classList.add("ready");
      statusEl.innerHTML = `<span class="dot dot-green"></span><span>${t("stReady")}</span>`;
    } else if (status === "online") {
      statusEl.classList.add("online");
      statusEl.innerHTML = `<span class="dot dot-cyan"></span><span>${t("stOnline")}</span>`;
    } else {
      statusEl.innerHTML = `<span class="dot dot-muted"></span><span>${t("stOffline")}</span>`;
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
    applyStaticI18n();

    const { config, running, sidecarAlive, lanIps, gameDirValid, ue4ssInstalled, installingUe4ss, modInstalled, modVersion, update, room, steam, matchOutcome, isMaximized } = state;
    const isHost = config.role !== "guest";
    const mode = config.transportMode || "steam";
    const bothOnline = room.hostStatus !== "offline" && room.guestStatus !== "offline";
    const matchLive = room.matchState === "playing" || room.matchState === "finished";
    const myStatus = isHost ? room.hostStatus : room.guestStatus;

    // Header
    const verLabel = `v${modVersion}`;
    $("hdr-version").textContent = verLabel;
    $("hdr-mod-text").textContent = `${t("modLabel")}: ${verLabel}`;
    $("hdr-mod-dot").className = `dot ${(modInstalled && ue4ssInstalled) ? "dot-green" : "dot-amber"}`;
    $("btn-max").innerHTML = svgIcon(isMaximized ? "restore" : "max");

    const ue4ssBanner = $("ue4ss-missing-banner");
    const showUe4ssBanner = gameDirValid && !ue4ssInstalled;
    ue4ssBanner.classList.toggle("hidden", !showUe4ssBanner);
    const btnBannerUe4ss = $("btn-banner-install-ue4ss");
    btnBannerUe4ss.disabled = installingUe4ss || running;
    setIconText(btnBannerUe4ss, installingUe4ss ? "clock" : "download", installingUe4ss ? t("ue4ssInstalling") : t("ue4ssInstall"));

    const netDot = $("hdr-net-dot");
    const netText = $("hdr-net-text");
    if (mode === "steam") {
      netDot.className = `dot ${steam.connected ? "dot-green" : running ? "dot-amber" : "dot-muted"}`;
      netText.textContent = steam.connected ? t("steamOk") : "Steam";
    } else if (mode === "lan") {
      netDot.className = `dot ${running ? "dot-green" : "dot-muted"}`;
      netText.textContent = `LAN:${config.matchPort}`;
    } else {
      netDot.className = `dot ${running ? "dot-green" : "dot-muted"}`;
      netText.textContent = "Relay";
    }

    // Subtitle
    const subMap = {
      steam: t("subSteam"),
      lan: t("subLan"),
      relay: t("subRelay"),
    };
    $("lobby-subtitle").textContent = subMap[mode] || subMap.steam;
    $("step-2-label").textContent = mode === "steam"
      ? (isHost ? t("step2Host") : t("step2Guest"))
      : t("step2Lan");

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
      overlayText.textContent = t("overlayOn");
    } else if (steam.overlayOn === false) {
      overlayPill.classList.add("off");
      overlayDot.className = "dot dot-amber";
      overlayText.textContent = t("overlayOff");
    } else {
      overlayDot.className = "dot dot-muted";
      overlayText.textContent = t("steamWait");
    }

    $("steam-lobby-wrap").classList.toggle("hidden", !steam.lobbyId);
    $("steam-lobby-id").textContent = steam.lobbyId || "—";

    const hintEl = $("next-action-hint");
    if (!running) {
      hintEl.textContent = isHost ? t("hintStep1Host") : t("hintStep1Guest");
    } else if (!bothOnline && !matchLive) {
      hintEl.textContent = isHost ? t("hintStep2Host") : t("hintStep2Guest");
    } else if (!matchLive) {
      hintEl.textContent = myStatus === "ready" ? t("hintStep3Wait") : t("hintStep3Ready");
    } else {
      hintEl.textContent = room.matchState === "finished" ? t("hintFinished") : t("hintPlaying");
    }

    // LAN context
    const lanIpInput = $("inp-host-ip");
    if (isHost) {
      $("lan-ip-label").textContent = t("yourLanIp");
      lanIpInput.value = lanIps.length > 0 ? lanIps[0] : t("notDetected");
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
      ? (matchLive ? t("roomLive") : t("room2of2"))
      : running ? t("room1of2") : t("roomIdle");
    applySlotStatus($("slot-host"), $("slot-host-status"), room.hostStatus);
    applySlotStatus($("slot-guest"), $("slot-guest-status"), room.guestStatus);
    $("avatar-guest-img").classList.toggle("avatar-dim", room.guestStatus === "offline");

    if (isHost) {
      $("slot-host-meta").textContent = running ? t("metaHostLocal") : t("metaHostReady");
      $("slot-guest-meta").textContent = steam.peerId
        ? `${steam.peerName || t("metaFriend")} (${steam.peerId})`
        : room.guestStatus !== "offline"
          ? t("metaNetConnected")
          : t("metaWaitPeer");
    } else {
      $("slot-host-meta").textContent = steam.peerId
        ? `${steam.peerName || t("metaHost")} (${steam.peerId})`
        : room.hostStatus !== "offline"
          ? t("metaHostOnline")
          : t("metaWaitHost");
      $("slot-guest-meta").textContent = running ? t("metaGuestLocal") : t("metaGuestReady");
    }

    // Match banner
    const matchBanner = $("match-banner");
    const matchText = $("match-state-text");
    matchBanner.className = "match-banner";
    const stateLabels = {
      idle: t("msIdle"),
      connecting: t("msConnecting"),
      waiting: bothOnline ? t("msWaitingBoth") : t("msWaitingOne"),
      playing: t("msPlaying"),
      finished: t("msFinished"),
    };
    matchText.textContent = stateLabels[room.matchState] || t("msIdle");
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
      outcomeText.textContent = t("noOutcome");
    }

    // Sequential CTA Bar
    const btnStart = $("btn-start");
    const btnReady = $("btn-ready-main");
    const btnLaunch = $("btn-launch-game");
    const btnInvite = $("btn-steam-invite");
    const btnStop = $("btn-stop");

    $("btn-start-label").textContent = isHost ? t("startHost") : t("startGuest");

    btnStart.classList.toggle("hidden", running);
    const showReady = running && bothOnline && !matchLive;
    btnReady.classList.toggle("hidden", !showReady);
    if (showReady) {
      $("btn-ready-label").textContent = myStatus === "ready" ? t("unreadyBtn") : t("readyBtn");
      btnReady.classList.toggle("btn-cta-green", myStatus !== "ready");
      btnReady.classList.toggle("btn-subtle", myStatus === "ready");
    }

    const showInvite = running && mode === "steam" && isHost && !matchLive;
    btnInvite.classList.toggle("hidden", !showInvite);
    btnInvite.disabled = !running;

    btnLaunch.classList.toggle("btn-cta-pulse", running && !bothOnline && !matchLive);
    btnInvite.classList.toggle("btn-cta-pulse", showInvite && !bothOnline);
    btnStop.classList.toggle("hidden", !running);

    // Settings tab sync
    if (document.activeElement !== $("set-game-dir")) $("set-game-dir").value = config.gameDirectory || "";
    $("set-game-dir").disabled = running;

    const gStatus = $("set-game-status");
    gStatus.className = `pill pill-game-status${gameDirValid ? "" : " warn"}`;
    setIconText(gStatus, gameDirValid ? "check" : "alert", gameDirValid ? t("gameFound") : t("gameMissing"));

    const mStatus = $("set-mod-status");
    mStatus.className = `pill pill-game-status${modInstalled ? "" : " warn"}`;
    setIconText(mStatus, modInstalled ? "check" : "alert", modInstalled ? t("modOk") : t("modMissing"));
    $("set-mod-ver").textContent = verLabel;

    const uStatus = $("set-ue4ss-status");
    uStatus.className = `pill pill-game-status${ue4ssInstalled ? "" : " warn"}`;
    setIconText(uStatus, ue4ssInstalled ? "check" : "alert", ue4ssInstalled ? t("ue4ssOk") : t("ue4ssMissing"));

    $("chk-ue4ss-console").checked = !!config.showUe4ssConsole;
    $("btn-install-ue4ss").disabled = installingUe4ss || running;
    setIconText(
      $("btn-install-ue4ss"),
      installingUe4ss ? "clock" : (ue4ssInstalled ? "refresh" : "download"),
      installingUe4ss ? t("ue4ssInstalling") : (ue4ssInstalled ? t("ue4ssReinstall") : t("ue4ssInstall")));

    const updBtn = $("btn-hdr-update");
    const canAutoUpd = update && update.available && update.hasDownload;
    updBtn.classList.toggle("hidden", !canAutoUpd);
    if (canAutoUpd) setIconText(updBtn, "upload", `${t("updTo")} v${update.latestVersion}`);
    $("btn-check-github").disabled = !!(update && update.checking);
    setIconText($("btn-check-github"), update && update.checking ? "clock" : "cloud", update && update.checking ? t("checking") : t("checkGithub"));

    document.querySelectorAll('input[name="def-transport"]').forEach((r) => {
      r.checked = r.value === mode;
      r.disabled = running;
    });
    if (document.activeElement !== $("set-match-port")) $("set-match-port").value = config.matchPort;
    if (document.activeElement !== $("set-sync-port")) $("set-sync-port").value = config.syncPort;
    if (document.activeElement !== $("set-relay-url")) $("set-relay-url").value = config.relayUrl || "";

    // Console tab
    $("btn-send-cmd").disabled = !sidecarAlive;
    $("console-state-hint").textContent = sidecarAlive ? t("sidecarActive") : t("sidecarOff");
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
