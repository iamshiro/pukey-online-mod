(() => {
  const post = (msg) => {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(msg);
    }
  };

  const $ = (id) => document.getElementById(id);

  // ==================== I18N ====================
  const I18N = {
    ru: {
      tabTable: "Стол",
      tabInstaller: "Установщик",
      tabSettings: "Настройки",
      tabConsole: "Консоль",
      readyBar: "СТОЙКА ГОТОВНОСТИ",
      codeShort: "Код",
      copy: "Копировать",
      btnGame: "Игра",
      btnInvite: "Инвайт",
      modAndUe4ss: "Мод и UE4SS",
      toInstaller: "Установщик →",
      refreshMod: "Обновить",
      instKicker: "// ЧЕК УСТАНОВКИ",
      instTitle: "Установка мода в игру",
      autoBtn: "Авто",
      browseBtn: "Обзор",
      showUe4ssDebug: "Показывать дебаг-окно UE4SS",
      pourBadge: "+ РАЗЛИВ",
      setTitle: "Настройки подключения",
      setTransport: "Транспорт",
      setTransportHint: "Steam сам подтянет аватары и никнеймы; LAN — прямой TCP",
      setMatchPort: "Порт матча (TCP)",
      setSyncPort: "Порт проверки LAN",
      setHostIp: "Host IP (для LAN Guest)",
      setRoomCode: "Код комнаты (LAN)",
      setVerifySha: "Сверять файлы по SHA-256 в LAN",
      setFirewall: "Открыть порты Firewall",
      resetBtn: "Сбросить",
      saveBtn: "Сохранить",
      setProfileNote: "В Steam-лобби аватарки и ники подгружаются автоматически. При переключении в LAN или при скрытом профиле срабатывают локальные барные плейсхолдеры.",
      consoleTitle: "Консоль Sidecar",
      autoScroll: "Автопрокрутка",
      clearBtn: "Очистить",
      sendBtn: "Отправить",
      youBadge: "+ ВЫ",
      shotMod: "Мод",
      shotTable: "Стол",
      shotLink: "Связь",
      shotMatch: "Матч",
      shotReady: "Готов",
      noUe4ss: "Нет UE4SS",
      needUpdate: "Обновить",
      breakSub: "Разрыв",
      pauseSub: "Пауза",
      waitSub: "Ждёт",
      finalSub: "Финал",
      stOffline: "Не в сети",
      stWaitJoin: "Ждём входа",
      stAtTable: "За столом",
      stConnecting: "Подключение…",
      stReady: "Готов",
      stInGame: "В игре",
      stPaused: "Пауза",
      stDisconnected: "Отключился",
      hostFallback: "Host (Игрок A)",
      guestFallback: "Guest (Игрок B)",
      hostSubDefault: "Создаёт стол и раздаёт ходы",
      hostSubSteam: "Host A · Steam-профиль",
      hostSubLan: "Host A · LAN TCP",
      guestSubDefault: "Ожидает подключения",
      guestSubSteam: "Guest B · Steam-профиль",
      guestSubLan: "Подключён по LAN TCP",
      ctaSelectDir: "Указать папку игры",
      ctaInstall: "Установить UE4SS и мод",
      ctaOpenHost: "Открыть стол (Host)",
      ctaJoinGuest: "Войти к другу (Guest)",
      ctaInviteSteam: "Пригласить в Steam",
      ctaReady: "Готов к матчу",
      ctaUnready: "Снять готовность",
      ctaGoGame: "Перейти в игру",
      ctaSafeExit: "Безопасный выход",
      ctaReconnect: (seq) => `Вернуться (seq ${seq})`,
      ctaInstalling: (pct) => `Установка ${pct}%…`,
      qNoGameDir: "«Не вижу папку игры. Укажи её во вкладке «Установщик»!»",
      qNoUe4ss: "«Без UE4SS игра меня не услышит. Ставим в 1 клик?»",
      qInstalling: (pct) => `«Разливаю файлы мода… ${pct}% — ещё пару секунд.»`,
      qIdleHost: "«Садись за Host — открою стол и позовём друга.»",
      qIdleGuest: "«Выбрал Guest? Принимай инвайт и заходи.»",
      qWaitHostSteam: "«Стол накрыт на двоих. Кидай инвайт другу в Steam!»",
      qWaitGuestSteam: "«Жду подключения к столу друга в Steam…»",
      qWaitLan: "«Стол открыт по LAN. Сообщи другу IP и код комнаты!»",
      qLobbyReady: "«Ты готов. Ждём, пока второй наберётся смелости…»",
      qLobbyNotReady: "«Оба на месте! Жми «Готов» — и разливаем шоты.»",
      qPlaying: (seq) => seq > 0 ? `«Партия идёт (seq ${seq}). Выбирай стакан в окне игры!»` : "«Партия идёт. Выбирай стакан в окне игры!»",
      qPaused: (seq) => `«Связь оборвалась на seq ${seq}. Стол заморожен без дублей.»`,
      qFinished: "«Партия завершена! Готовы к следующему раунду?»",
      c1Name: "Папка игры",
      c2Name: "UE4SS Runtime",
      c3Name: "Патч UE 5.8",
      c4Name: "PukeyBridge + Steam DLL",
      c1Missing: "Папка игры не выбрана",
      c2Missing: "Не найден в Binaries\\Win64",
      c2Ok: "UE4SS · Binaries\\Win64",
      c3Wait: "Ждёт установку UE4SS",
      c3Need: "Нужно отключить 5 хуков UE 5.8",
      c3Ok: "5 хуков отключены · UE4SS-settings.ini",
      c3Patching: "Отключаем крашащие хуки…",
      c4Missing: "Готово к установке",
      c4Outdated: "Есть свежая версия main.lua / DLL",
      c4Copying: "Сверка SHA-256 и копирование…",
      bOk: "OK",
      bNo: "НЕТ",
      bWait: "ЖДЁТ",
      bPatch: "ПАТЧ",
      bCopy: "КОПИЯ",
      bUpd: "ОБН",
      instCtaFull: "Установить UE4SS и мод в 1 клик",
      instCtaSync: "Применить патч и обновить мод",
      instCtaDone: "Всё установлено · Обновить файлы мода",
      instArtReady: "4 / 4 ГОТОВО",
      instArtWait: "ЖДЁТ СТАРТА",
      pourDone: "Все 4 шота полны — можно переходить к столу.",
      pourWait: "Нажми «Установить» — все 4 шота заполнятся сами.",
      pourBusy: (d) => d || "Разливаю компоненты мода…",
      compactBtnInstall: "Установить UE4SS и мод",
      compactBtnUpdate: "Обновить файлы мода",
      sidecarLive: "Sidecar активен",
      sidecarOff: "Остановлен",
      dirNotSet: "Папка игры не выбрана",
      checking: "Проверка…",
      updateTo: (v) => `Обновить v${v}`,
      noIp: "не определён",
    },
    en: {
      tabTable: "Table",
      tabInstaller: "Installer",
      tabSettings: "Settings",
      tabConsole: "Console",
      readyBar: "READY COUNTER",
      codeShort: "Code",
      copy: "Copy",
      btnGame: "Game",
      btnInvite: "Invite",
      modAndUe4ss: "Mod & UE4SS",
      toInstaller: "Installer →",
      refreshMod: "Update",
      instKicker: "// INSTALL CHECK",
      instTitle: "Install Mod Into Game",
      autoBtn: "Auto",
      browseBtn: "Browse",
      showUe4ssDebug: "Show UE4SS debug console",
      pourBadge: "+ POURING",
      setTitle: "Connection Settings",
      setTransport: "Transport",
      setTransportHint: "Steam pulls avatars & names automatically; LAN uses direct TCP",
      setMatchPort: "Match Port (TCP)",
      setSyncPort: "LAN Verify Port",
      setHostIp: "Host IP (for LAN Guest)",
      setRoomCode: "Room Code (LAN)",
      setVerifySha: "Verify files via SHA-256 in LAN",
      setFirewall: "Open Firewall Ports",
      resetBtn: "Reset",
      saveBtn: "Save",
      setProfileNote: "In Steam lobbies, avatars and nicknames load automatically. In LAN mode or private profiles, local bar avatars are shown.",
      consoleTitle: "Sidecar Console",
      autoScroll: "Autoscroll",
      clearBtn: "Clear",
      sendBtn: "Send",
      youBadge: "+ YOU",
      shotMod: "Mod",
      shotTable: "Table",
      shotLink: "Link",
      shotMatch: "Match",
      shotReady: "Ready",
      noUe4ss: "No UE4SS",
      needUpdate: "Update",
      breakSub: "Dropped",
      pauseSub: "Paused",
      waitSub: "Waiting",
      finalSub: "Done",
      stOffline: "Offline",
      stWaitJoin: "Waiting",
      stAtTable: "At table",
      stConnecting: "Connecting…",
      stReady: "Ready",
      stInGame: "In game",
      stPaused: "Paused",
      stDisconnected: "Disconnected",
      hostFallback: "Host (Player A)",
      guestFallback: "Guest (Player B)",
      hostSubDefault: "Creates the table & syncs turns",
      hostSubSteam: "Host A · Steam profile",
      hostSubLan: "Host A · LAN TCP",
      guestSubDefault: "Waiting for connection",
      guestSubSteam: "Guest B · Steam profile",
      guestSubLan: "Connected over LAN TCP",
      ctaSelectDir: "Select Game Folder",
      ctaInstall: "Install UE4SS & Mod",
      ctaOpenHost: "Open Table (Host)",
      ctaJoinGuest: "Join Friend (Guest)",
      ctaInviteSteam: "Invite via Steam",
      ctaReady: "Ready for Match",
      ctaUnready: "Cancel Ready",
      ctaGoGame: "Switch to Game",
      ctaSafeExit: "Safe Exit",
      ctaReconnect: (seq) => `Reconnect (seq ${seq})`,
      ctaInstalling: (pct) => `Installing ${pct}%…`,
      qNoGameDir: "«Can't find the game folder. Pick it in the Installer tab!»",
      qNoUe4ss: "«Without UE4SS the game can't hear me. 1-click install?»",
      qInstalling: (pct) => `«Pouring mod files… ${pct}% — almost ready.»`,
      qIdleHost: "«Take the Host seat — I'll set the table for two.»",
      qIdleGuest: "«Picked Guest? Accept the invite and step in.»",
      qWaitHostSteam: "«Table is set for two. Send a Steam invite!»",
      qWaitGuestSteam: "«Waiting to connect to your friend's Steam lobby…»",
      qWaitLan: "«LAN table is open. Share your IP and room code!»",
      qLobbyReady: "«You're ready. Waiting for the other seat…»",
      qLobbyNotReady: "«Both seated! Hit Ready and let's pour the shots.»",
      qPlaying: (seq) => seq > 0 ? `«Match live (seq ${seq}). Pick a glass in the game!»` : "«Match live. Pick a glass in the game!»",
      qPaused: (seq) => `«Connection dropped at seq ${seq}. Table frozen safely.»`,
      qFinished: "«Match finished! Ready for another round?»",
      c1Name: "Game Folder",
      c2Name: "UE4SS Runtime",
      c3Name: "UE 5.8 Patch",
      c4Name: "PukeyBridge + Steam DLL",
      c1Missing: "Game folder not selected",
      c2Missing: "Missing in Binaries\\Win64",
      c2Ok: "UE4SS · Binaries\\Win64",
      c3Wait: "Waiting for UE4SS install",
      c3Need: "Needs 5 incompatible UE 5.8 hooks disabled",
      c3Ok: "5 hooks disabled · UE4SS-settings.ini",
      c3Patching: "Disabling crashing hooks…",
      c4Missing: "Ready to install",
      c4Outdated: "Newer main.lua / DLL available",
      c4Copying: "Verifying SHA-256 & copying…",
      bOk: "OK",
      bNo: "MISS",
      bWait: "WAIT",
      bPatch: "PATCH",
      bCopy: "COPY",
      bUpd: "UPD",
      instCtaFull: "Install UE4SS & Mod in 1 Click",
      instCtaSync: "Apply Patch & Update Mod",
      instCtaDone: "All Installed · Refresh Mod Files",
      instArtReady: "4 / 4 READY",
      instArtWait: "READY TO POUR",
      pourDone: "All 4 shots are full — ready to head to the table.",
      pourWait: "Hit Install — all 4 shots will fill automatically.",
      pourBusy: (d) => d || "Pouring mod components…",
      compactBtnInstall: "Install UE4SS & Mod",
      compactBtnUpdate: "Update Mod Files",
      sidecarLive: "Sidecar active",
      sidecarOff: "Stopped",
      dirNotSet: "Game folder not selected",
      checking: "Checking…",
      updateTo: (v) => `Update v${v}`,
      noIp: "not detected",
    },
  };

  // ==================== STATE ====================
  let activeTab = "table";
  const logLines = [];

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
      verifyLanFiles: true,
      language: "ru",
    },
    running: false,
    sidecarAlive: false,
    lanIps: [],
    gameDirValid: false,
    ue4ssInstalled: false,
    ue58PatchApplied: false,
    steamDllInstalled: false,
    installingUe4ss: false,
    installProgress: { active: false, step: 0, pct: 0, detail: "" },
    modInstalled: false,
    modUpToDate: false,
    modShaShort: null,
    modVersion: "0.1.3",
    update: { checking: false, available: false, latestVersion: "0.1.3", hasDownload: false },
    room: {
      raw: "Вне комнаты",
      hostStatus: "offline",
      guestStatus: "offline",
      matchState: "idle",
      paused: false,
      pauseReason: "",
      pauseBannerText: "",
      lastMatchId: "m1",
      lastSeq: 0,
    },
    steam: {
      raw: "Steam: не подключён",
      connected: false,
      lobbyId: "",
      overlayOn: null,
      peerName: "",
      peerId: "",
      localId: "",
      localName: "",
      localAvatar: null,
      peerAvatar: null,
    },
    matchOutcome: null,
    isMaximized: false,
  };

  const lang = () => (state.config.language === "en" ? "en" : "ru");
  const t = (key) => (I18N[lang()] && I18N[lang()][key]) || I18N.ru[key] || key;

  // ==================== SVG SHOT GAUGE (IN-PLACE ANIMATED) ====================
  let shotUid = 0;
  function renderShot(holderEl, pctRaw, tone = "berry", w = 28, h = 34) {
    if (!holderEl) return;
    const pct = Math.max(0, Math.min(100, pctRaw));
    const liqH = (pct / 100) * 22;
    const liqY = 30.5 - liqH;

    let liq = "#ee4889", top = "#ffa8cb", stroke = pct > 0 ? "#f4c7d9" : "#4a3d56";
    if (tone === "ok") { liq = "#35cc82"; top = "#bbf7d0"; stroke = "#a7f3d0"; }
    else if (tone === "warn") { liq = "#eb9f2e"; top = "#fde68a"; stroke = "#fcd34d"; }
    else if (tone === "err") { liq = "#e84359"; top = "#fda4af"; stroke = "#fda4af"; }
    else if (tone === "empty") { liq = "transparent"; stroke = "#453852"; }

    let svg = holderEl.firstElementChild;
    if (!svg) {
      const id = `dg_sh_${++shotUid}`;
      holderEl.innerHTML = `
        <svg width="${w}" height="${h}" viewBox="0 0 30 36" fill="none" aria-hidden="true">
          <defs>
            <clipPath id="${id}">
              <path d="M5.2 5.2h19.6l-2.3 24.2a2.2 2.2 0 0 1-2.2 2H9.7a2.2 2.2 0 0 1-2.2-2L5.2 5.2z"/>
            </clipPath>
          </defs>
          <path d="M4.2 4h21.6l-2.5 26.2a2.8 2.8 0 0 1-2.8 2.6H9.5a2.8 2.8 0 0 1-2.8-2.6L4.2 4z" fill="rgba(244, 237, 232, 0.04)"/>
          <g clip-path="url(#${id})">
            <rect class="shot-liq js-liq" x="3" y="30.5" width="24" height="0" fill="${liq}" fill-opacity="0.9"/>
            <ellipse class="js-top" cx="15" cy="30.5" rx="9.5" ry="1.6" fill="${top}" fill-opacity="0"/>
            <circle class="js-b1" cx="12" cy="24" r="1" fill="#fff" fill-opacity="0"/>
            <circle class="js-b2" cx="18" cy="27" r="0.85" fill="#fff" fill-opacity="0"/>
          </g>
          <path class="js-outline" d="M4.2 4h21.6l-2.5 26.2a2.8 2.8 0 0 1-2.8 2.6H9.5a2.8 2.8 0 0 1-2.8-2.6L4.2 4z" stroke="${stroke}" stroke-width="1.65" stroke-linejoin="round"/>
          <path class="js-base" d="M8.5 29.4h13" stroke="${stroke}" stroke-width="1.15" stroke-opacity="0.45"/>
          <path d="M8.2 8.5l1.3 16.5" stroke="rgba(255,255,255,0.28)" stroke-width="1.3" stroke-linecap="round"/>
        </svg>`;
      svg = holderEl.firstElementChild;
    }

    const liqEl = svg.querySelector(".js-liq");
    const topEl = svg.querySelector(".js-top");
    const b1 = svg.querySelector(".js-b1");
    const b2 = svg.querySelector(".js-b2");
    const outline = svg.querySelector(".js-outline");
    const base = svg.querySelector(".js-base");

    liqEl.setAttribute("y", liqY.toFixed(1));
    liqEl.setAttribute("height", pct > 0 ? (liqH + 3).toFixed(1) : "0");
    liqEl.setAttribute("fill", liq);

    topEl.setAttribute("cy", liqY.toFixed(1));
    topEl.setAttribute("fill", top);
    topEl.setAttribute("fill-opacity", pct > 0 ? "0.85" : "0");

    b1.setAttribute("cy", (liqY + 6).toFixed(1));
    b1.setAttribute("fill-opacity", pct >= 80 ? "0.55" : "0");
    b2.setAttribute("cy", (liqY + 10).toFixed(1));
    b2.setAttribute("fill-opacity", pct >= 80 ? "0.45" : "0");

    outline.setAttribute("stroke", stroke);
    base.setAttribute("stroke", stroke);
  }

  // ==================== AVATARS ====================
  function localBarAvatarSvg(kind) {
    if (kind === "host") {
      return `
        <svg viewBox="0 0 48 48" fill="none" aria-hidden="true">
          <rect width="48" height="48" fill="#1b1224"/>
          <path d="M12 18L8 10l9 4M36 18l4-8-9 4" stroke="#ea4585" stroke-width="2" stroke-linejoin="round"/>
          <circle cx="24" cy="25" r="11.5" fill="#0d0911" stroke="#f0e7e0" stroke-width="1.8"/>
          <path d="M19 22v6M16 25h6" stroke="#f4ede8" stroke-width="2" stroke-linecap="square"/>
          <circle cx="29.5" cy="25" r="2.9" fill="#ea4585"/>
          <circle cx="30.5" cy="24" r="1" fill="#fff"/>
          <path d="M19 31.8c2.5 2.2 7.5 2.2 10 0" stroke="#f4b6cf" stroke-width="1.6" stroke-linecap="round"/>
        </svg>`;
    }
    return `
      <svg viewBox="0 0 48 48" fill="none" aria-hidden="true">
        <rect width="48" height="48" fill="#171222"/>
        <path d="M14 11h20l-2.3 25a2.8 2.8 0 0 1-2.8 2.5h-9.8a2.8 2.8 0 0 1-2.8-2.5L14 11z" fill="#23192f" stroke="#c8b8d6" stroke-width="1.8"/>
        <path d="M16.2 22h15.6l-1.3 13a1.5 1.5 0 0 1-1.5 1.3h-10a1.5 1.5 0 0 1-1.5-1.3L16.2 22z" fill="#ea4585" fill-opacity="0.84"/>
        <ellipse cx="24" cy="22" rx="7.6" ry="1.5" fill="#ffa8cb"/>
      </svg>`;
  }

  function renderAvatar(boxEl, kind, isYou, steamAvatarUrl, showSteamBadge) {
    if (!boxEl) return;
    const avKey = steamAvatarUrl ? `${steamAvatarUrl.length}:${steamAvatarUrl.slice(-24)}` : "";
    const sig = `${kind}|${isYou ? 1 : 0}|${showSteamBadge ? 1 : 0}|${avKey}`;
    if (boxEl.dataset.sig === sig) return;
    boxEl.dataset.sig = sig;

    boxEl.classList.toggle("is-you", !!isYou);

    const inner = document.createElement("div");
    inner.className = "avatar-inner";
    if (steamAvatarUrl) {
      const img = document.createElement("img");
      img.src = steamAvatarUrl;
      img.alt = "Steam Avatar";
      img.draggable = false;
      inner.appendChild(img);
    } else {
      inner.innerHTML = localBarAvatarSvg(kind);
    }

    boxEl.innerHTML = "";
    boxEl.appendChild(inner);

    if (showSteamBadge) {
      const badge = document.createElement("span");
      badge.className = "steam-av-badge";
      badge.title = "Steam";
      badge.innerHTML = `<svg class="ic" width="10" height="10" aria-hidden="true"><use href="#i-steam"/></svg>`;
      boxEl.appendChild(badge);
    }
  }

  // ==================== HELPERS ====================
  function showToast(text, kind = "info") {
    const hostEl = $("toast-host");
    const el = document.createElement("div");
    el.className = `toast ${kind}`;
    el.textContent = text;
    hostEl.appendChild(el);
    setTimeout(() => {
      el.style.opacity = "0";
      setTimeout(() => el.remove(), 260);
    }, 2400);
  }

  function applyStaticI18n() {
    document.querySelectorAll("[data-i18n]").forEach((el) => {
      const key = el.getAttribute("data-i18n");
      if (key) el.textContent = t(key);
    });
    $("btn-lang").textContent = lang().toUpperCase();
  }

  function switchTab(tabName) {
    activeTab = tabName;
    document.querySelectorAll(".tab-btn").forEach((btn) => {
      const on = btn.dataset.tab === tabName;
      btn.classList.toggle("active", on);
      btn.setAttribute("aria-selected", on ? "true" : "false");
    });
    document.querySelectorAll(".tab-panel").forEach((p) => {
      p.classList.toggle("active", p.id === `panel-${tabName}`);
    });
    if (tabName === "console" && $("chk-autoscroll").checked) {
      const box = $("log-box");
      box.scrollTop = box.scrollHeight;
    }
  }

  function pushConfigPatch(patch, notify = false) {
    state.config = { ...state.config, ...patch };
    render();
    post({ type: "saveConfig", ...state.config, notify });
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
  }

  function shortenPath(p) {
    if (!p) return t("dirNotSet");
    if (p.length <= 44) return p;
    const parts = p.split(/[\\/]/).filter(Boolean);
    if (parts.length <= 3) return p;
    return `${parts[0]}\\${parts[1]}\\…\\${parts[parts.length - 1]}`;
  }

  function toneClass(tone) {
    if (tone === "ok") return "tone-ok";
    if (tone === "warn") return "tone-warn";
    if (tone === "err") return "tone-err";
    if (tone === "berry") return "tone-berry";
    return "tone-empty";
  }

  // ==================== MODEL DERIVATION ====================
  function computeModel() {
    const {
      config, running, lanIps, gameDirValid, ue4ssInstalled, ue58PatchApplied,
      steamDllInstalled, installingUe4ss, installProgress, modInstalled, modUpToDate,
      modShaShort, modVersion, room, steam, matchOutcome
    } = state;

    const isHost = config.role !== "guest";
    const isSteam = (config.transportMode || "steam") === "steam";
    const bothOnline = room.hostStatus !== "offline" && room.guestStatus !== "offline";
    const isPaused = !!room.paused || room.matchState === "paused";
    const isPlaying = room.matchState === "playing" && !isPaused;
    const isFinished = room.matchState === "finished" && !isPaused;
    const matchLive = isPlaying || isFinished;
    const myStatus = isHost ? room.hostStatus : room.guestStatus;
    const myReady = myStatus === "ready";
    const readyCount = (room.hostStatus === "ready" ? 1 : 0) + (room.guestStatus === "ready" ? 1 : 0);

    const iprog = installProgress || { active: false, step: 0, pct: 0, detail: "" };
    const installing = !!installingUe4ss || !!iprog.active;

    // 4 installer components
    let comps;
    if (installing) {
      const step = iprog.step || 1;
      const pct = iprog.pct || 15;
      comps = [
        { num: "01", name: t("c1Name"), sub: shortenPath(config.gameDirectory), pct: 100, tone: "ok", badge: t("bOk") },
        {
          num: "02",
          name: t("c2Name"),
          sub: step < 2 ? (iprog.detail || `${pct}%`) : t("c2Ok"),
          pct: step < 2 ? Math.max(12, Math.min(95, pct)) : 100,
          tone: step < 2 ? "berry" : "ok",
          badge: step < 2 ? `${pct}%` : t("bOk"),
        },
        {
          num: "03",
          name: t("c3Name"),
          sub: step === 2 ? t("c3Patching") : step > 2 ? t("c3Ok") : t("c3Wait"),
          pct: step === 2 ? 65 : step > 2 ? 100 : 0,
          tone: step === 2 ? "berry" : step > 2 ? "ok" : "empty",
          badge: step > 2 ? t("bOk") : step === 2 ? t("bPatch") : t("bWait"),
        },
        {
          num: "04",
          name: t("c4Name"),
          sub: step === 3 ? t("c4Copying") : step > 3 ? `v${modVersion} · SHA OK` : t("c3Wait"),
          pct: step === 3 ? 75 : step > 3 ? 100 : 0,
          tone: step === 3 ? "berry" : step > 3 ? "ok" : "empty",
          badge: step > 3 ? t("bOk") : step === 3 ? t("bCopy") : t("bWait"),
        },
      ];
    } else {
      const c1Ok = gameDirValid;
      const c2Ok = c1Ok && ue4ssInstalled;
      const c3Ok = c2Ok && ue58PatchApplied;
      const c4Installed = c1Ok && modInstalled && steamDllInstalled;
      const c4Ok = c4Installed && modUpToDate;
      const shaText = modShaShort ? `v${modVersion} · ${modShaShort}` : `v${modVersion} · SHA-256 OK`;

      comps = [
        {
          num: "01",
          name: t("c1Name"),
          sub: c1Ok ? shortenPath(config.gameDirectory) : t("c1Missing"),
          pct: c1Ok ? 100 : 15,
          tone: c1Ok ? "ok" : "warn",
          badge: c1Ok ? t("bOk") : t("bNo"),
        },
        {
          num: "02",
          name: t("c2Name"),
          sub: c2Ok ? t("c2Ok") : t("c2Missing"),
          pct: c2Ok ? 100 : (c1Ok ? 18 : 0),
          tone: c2Ok ? "ok" : (c1Ok ? "warn" : "empty"),
          badge: c2Ok ? t("bOk") : t("bNo"),
        },
        {
          num: "03",
          name: t("c3Name"),
          sub: c3Ok ? t("c3Ok") : (c2Ok ? t("c3Need") : t("c3Wait")),
          pct: c3Ok ? 100 : (c2Ok ? 25 : 0),
          tone: c3Ok ? "ok" : (c2Ok ? "warn" : "empty"),
          badge: c3Ok ? t("bOk") : (c2Ok ? t("bPatch") : t("bWait")),
        },
        {
          num: "04",
          name: t("c4Name"),
          sub: c4Ok ? shaText : (c4Installed ? t("c4Outdated") : t("c4Missing")),
          pct: c4Ok ? 100 : (c4Installed ? 65 : 0),
          tone: c4Ok ? "ok" : (c4Installed ? "warn" : "empty"),
          badge: c4Ok ? t("bOk") : (c4Installed ? t("bUpd") : t("bNo")),
        },
      ];
    }

    const missing = comps.filter((c) => c.pct < 100).length;
    const modReady = gameDirValid && ue4ssInstalled && !installing;

    // 3 Top Readiness Shots
    const shot1 = installing
      ? { title: t("shotMod"), sub: `${iprog.pct || 0}%`, pct: iprog.pct || 15, tone: "berry" }
      : !ue4ssInstalled
        ? { title: t("shotMod"), sub: t("noUe4ss"), pct: gameDirValid ? 20 : 5, tone: "warn" }
        : missing > 0
          ? { title: t("shotMod"), sub: t("needUpdate"), pct: 68, tone: "warn" }
          : { title: t("shotMod"), sub: `v${modVersion}`, pct: 100, tone: "berry" };

    const shot2 = isPaused
      ? { title: t("shotLink"), sub: t("breakSub"), pct: 35, tone: "err" }
      : (bothOnline || matchLive)
        ? { title: t("shotTable"), sub: "2 / 2", pct: 100, tone: "berry" }
        : running
          ? { title: t("shotTable"), sub: "1 / 2", pct: 52, tone: "berry" }
          : { title: t("shotTable"), sub: "0 / 2", pct: 0, tone: "empty" };

    const shot3 = isPlaying
      ? { title: t("shotMatch"), sub: room.lastSeq > 0 ? `SEQ ${room.lastSeq}` : "LIVE", pct: 100, tone: "ok" }
      : isFinished
        ? { title: t("shotMatch"), sub: t("finalSub"), pct: 100, tone: "ok" }
        : isPaused
          ? { title: t("shotMatch"), sub: t("pauseSub"), pct: 50, tone: "err" }
          : (running && bothOnline)
            ? { title: t("shotReady"), sub: `${readyCount} / 2`, pct: readyCount === 2 ? 100 : readyCount === 1 ? 55 : 22, tone: readyCount === 2 ? "ok" : "berry" }
            : { title: t("shotMatch"), sub: t("waitSub"), pct: 0, tone: "empty" };

    // Seat statuses
    const calcSeat = (seatIsHost) => {
      const rawSt = seatIsHost ? room.hostStatus : room.guestStatus;
      const isYou = seatIsHost ? isHost : !isHost;
      if (isPaused) {
        if (seatIsHost) return { pct: 55, tone: "warn", label: t("stPaused"), present: true };
        return { pct: 18, tone: "err", label: t("stDisconnected"), present: false };
      }
      if (isPlaying || isFinished) {
        return { pct: 100, tone: "ok", label: t("stInGame"), present: true };
      }
      if (rawSt === "ready") {
        return { pct: 100, tone: "ok", label: t("stReady"), present: true };
      }
      if (rawSt === "online") {
        return { pct: 58, tone: "berry", label: t("stAtTable"), present: true };
      }
      if (running && isYou) {
        return { pct: 50, tone: "berry", label: seatIsHost ? t("stAtTable") : t("stConnecting"), present: true };
      }
      return { pct: 0, tone: "empty", label: seatIsHost ? t("stOffline") : t("stWaitJoin"), present: false };
    };

    const hostSeat = calcSeat(true);
    const guestSeat = calcSeat(false);

    // Names & subtitles
    const hostName = isSteam
      ? (isHost ? (steam.localName || t("hostFallback")) : (hostSeat.present && steam.peerName ? steam.peerName : t("hostFallback")))
      : t("hostFallback");
    const guestName = isSteam
      ? (!isHost ? (steam.localName || t("guestFallback")) : (guestSeat.present && steam.peerName ? steam.peerName : t("guestFallback")))
      : t("guestFallback");

    const hostSub = isSteam && (isHost ? !!steam.localId : (hostSeat.present && !!steam.peerId))
      ? t("hostSubSteam")
      : (!isSteam && hostSeat.present ? t("hostSubLan") : t("hostSubDefault"));
    const guestSub = isSteam && (!isHost ? !!steam.localId : (guestSeat.present && !!steam.peerId))
      ? t("guestSubSteam")
      : (!isSteam && guestSeat.present ? t("guestSubLan") : t("guestSubDefault"));

    // Avatars: real Steam avatar in Steam mode (for you or connected peer), local bar SVG in LAN or fallback
    const hostAvatarUrl = isSteam ? (isHost ? steam.localAvatar : (hostSeat.present ? steam.peerAvatar : null)) : null;
    const guestAvatarUrl = isSteam ? (!isHost ? steam.localAvatar : (guestSeat.present ? steam.peerAvatar : null)) : null;
    const hostSteamBadge = isSteam && !!hostAvatarUrl;
    const guestSteamBadge = isSteam && !!guestAvatarUrl;

    // Bartender quote & Primary CTA
    let quote = isHost ? t("qIdleHost") : t("qIdleGuest");
    let ctaLabel = isHost ? t("ctaOpenHost") : t("ctaJoinGuest");
    let ctaTone = "pink"; // pink | green | amber | crimson
    let ctaAction = "start";
    let ctaDisabled = false;

    if (installing) {
      quote = t("qInstalling")(iprog.pct || 0);
      ctaLabel = t("ctaInstalling")(iprog.pct || 0);
      ctaTone = "pink";
      ctaAction = "none";
      ctaDisabled = true;
    } else if (!gameDirValid) {
      quote = t("qNoGameDir");
      ctaLabel = t("ctaSelectDir");
      ctaTone = "amber";
      ctaAction = "gotoInstaller";
    } else if (!ue4ssInstalled) {
      quote = t("qNoUe4ss");
      ctaLabel = t("ctaInstall");
      ctaTone = "amber";
      ctaAction = "installUe4ss";
    } else if (isPaused) {
      quote = t("qPaused")(room.lastSeq || 0);
      ctaLabel = isHost ? t("ctaSafeExit") : t("ctaReconnect")(room.lastSeq || 0);
      ctaTone = "crimson";
      ctaAction = isHost ? "safeExitPause" : "reconnectGuest";
    } else if (isPlaying) {
      quote = t("qPlaying")(room.lastSeq || 0);
      ctaLabel = t("ctaGoGame");
      ctaTone = "green";
      ctaAction = "launchGame";
    } else if (isFinished) {
      quote = matchOutcome ? `«${matchOutcome}»` : t("qFinished");
      ctaLabel = t("ctaGoGame");
      ctaTone = "green";
      ctaAction = "launchGame";
    } else if (running && bothOnline) {
      quote = myReady ? t("qLobbyReady") : t("qLobbyNotReady");
      ctaLabel = myReady ? t("ctaUnready") : t("ctaReady");
      ctaTone = myReady ? "pink" : "green";
      ctaAction = myReady ? "unready" : "ready";
    } else if (running) {
      if (isSteam && isHost) {
        quote = t("qWaitHostSteam");
        ctaLabel = t("ctaInviteSteam");
        ctaTone = "pink";
        ctaAction = "steamInvite";
      } else if (isSteam) {
        quote = t("qWaitGuestSteam");
        ctaLabel = t("ctaGoGame");
        ctaTone = "pink";
        ctaAction = "launchGame";
      } else {
        quote = t("qWaitLan");
        ctaLabel = t("ctaGoGame");
        ctaTone = "pink";
        ctaAction = "launchGame";
      }
    }

    const displayLanIp = isHost
      ? (lanIps && lanIps.length > 0 ? lanIps[0] : t("noIp"))
      : (config.hostIp || "192.168.1.209");

    return {
      isHost, isSteam, bothOnline, isPaused, isPlaying, isFinished, matchLive,
      installing, iprog, comps, missing, modReady,
      shot1, shot2, shot3,
      hostSeat, guestSeat, hostName, guestName, hostSub, guestSub,
      hostAvatarUrl, guestAvatarUrl, hostSteamBadge, guestSteamBadge,
      quote, ctaLabel, ctaTone, ctaAction, ctaDisabled, displayLanIp,
    };
  }

  let currentPrimaryAction = "start";

  // ==================== RENDER ====================
  function render() {
    applyStaticI18n();
    const m = computeModel();
    const { config, running, sidecarAlive, gameDirValid, ue4ssInstalled, modVersion, update, room, steam, matchOutcome } = state;

    // Topbar
    const verLabel = `v${modVersion}`;
    $("hdr-ver").textContent = verLabel;
    $("tab-installer-dot").classList.toggle("hidden", m.missing === 0);
    $("tab-console-dot").classList.toggle("hidden", !sidecarAlive);

    const canUpd = !!(update && update.available && update.hasDownload);
    $("btn-hdr-update").classList.toggle("hidden", !canUpd);
    if (canUpd) $("hdr-upd-label").textContent = `v${update.latestVersion}`;

    $("btn-net-toggle").disabled = running;
    $("net-pill-steam-ic").classList.toggle("hidden", !m.isSteam);
    $("net-pill-label").textContent = m.isSteam ? "Steam" : "LAN";

    // Table -> Ready bar header
    const copyBtn = $("btn-check-copy");
    if (m.isSteam) {
      if (steam.lobbyId) {
        $("check-copy-text").textContent = `LOBBY #${steam.lobbyId.slice(-6)}`;
        $("check-copy-ic").classList.remove("hidden");
        copyBtn.dataset.copyVal = steam.lobbyId;
      } else {
        $("check-copy-text").textContent = steam.connected ? "STEAM OK" : "STEAM P2P";
        $("check-copy-ic").classList.add("hidden");
        copyBtn.dataset.copyVal = "";
      }
    } else {
      const code = (config.roomId || "A7F3C2").toUpperCase();
      $("check-copy-text").textContent = `ЧЕК #${code}`;
      $("check-copy-ic").classList.remove("hidden");
      copyBtn.dataset.copyVal = code;
    }

    // 3 Top Shots
    renderShot($("shot-mod"), m.shot1.pct, m.shot1.tone, 28, 34);
    $("shot-mod-title").textContent = m.shot1.title;
    $("shot-mod-sub").textContent = m.shot1.sub;
    $("shot-mod-sub").className = `shot-sub mono ${toneClass(m.shot1.tone)}`;

    renderShot($("shot-table"), m.shot2.pct, m.shot2.tone, 28, 34);
    $("shot-table-title").textContent = m.shot2.title;
    $("shot-table-sub").textContent = m.shot2.sub;
    $("shot-table-sub").className = `shot-sub mono ${toneClass(m.shot2.tone)}`;

    renderShot($("shot-match"), m.shot3.pct, m.shot3.tone, 28, 34);
    $("shot-match-title").textContent = m.shot3.title;
    $("shot-match-sub").textContent = m.shot3.sub;
    $("shot-match-sub").className = `shot-sub mono ${toneClass(m.shot3.tone)}`;

    // Seats
    $("seat-host").classList.toggle("active", m.isHost);
    $("seat-guest").classList.toggle("active", !m.isHost);
    $("seat-host").disabled = running;
    $("seat-guest").disabled = running;
    $("host-you-badge").textContent = t("youBadge");
    $("guest-you-badge").textContent = t("youBadge");
    $("host-you-badge").classList.toggle("hidden", !m.isHost);
    $("guest-you-badge").classList.toggle("hidden", m.isHost);

    renderAvatar($("av-host"), "host", m.isHost, m.hostAvatarUrl, m.hostSteamBadge);
    renderAvatar($("av-guest"), "guest", !m.isHost, m.guestAvatarUrl, m.guestSteamBadge);

    $("host-name").textContent = m.hostName;
    $("host-sub").textContent = m.hostSub;
    $("host-status").textContent = m.hostSeat.label;
    $("host-status").className = `seat-status mono ${toneClass(m.hostSeat.tone)}`;
    renderShot($("shot-host"), m.hostSeat.pct, m.hostSeat.tone, 22, 26);

    $("guest-name").textContent = m.guestName;
    $("guest-sub").textContent = m.guestSub;
    $("guest-status").textContent = m.guestSeat.label;
    $("guest-status").className = `seat-status mono ${toneClass(m.guestSeat.tone)}`;
    renderShot($("shot-guest"), m.guestSeat.pct, m.guestSeat.tone, 22, 26);

    // Context strips: Pause / Outcome / LAN bar
    $("pause-bar").classList.toggle("hidden", !m.isPaused);
    if (m.isPaused) {
      $("pause-bar-text").textContent = room.pauseBannerText || `seq=${room.lastSeq} (${room.pauseReason || "disconnect"})`;
    }

    const showOutcome = !m.isPaused && !!matchOutcome;
    $("outcome-bar").classList.toggle("hidden", !showOutcome);
    if (showOutcome) $("outcome-bar-text").textContent = matchOutcome;

    const showLanBar = !m.isSteam && !m.isPaused && !showOutcome;
    $("lan-bar").classList.toggle("hidden", !showLanBar);
    if (showLanBar) {
      $("lan-bar-host-view").classList.toggle("hidden", !m.isHost);
      $("lan-bar-guest-view").classList.toggle("hidden", m.isHost);
      $("btn-lan-copy").classList.toggle("hidden", !m.isHost);
      $("btn-lan-fw").classList.toggle("hidden", !m.isHost);

      if (m.isHost) {
        $("lan-host-addr").textContent = `${m.displayLanIp}:${config.matchPort}`;
      } else {
        const ipEl = $("lan-guest-ip");
        const rmEl = $("lan-guest-room");
        if (document.activeElement !== ipEl) ipEl.value = config.hostIp || "";
        if (document.activeElement !== rmEl) rmEl.value = config.roomId || "";
        ipEl.disabled = running;
        rmEl.disabled = running;
      }
    }

    // Bottom Actions
    currentPrimaryAction = m.ctaAction;
    const btnPri = $("btn-primary");
    btnPri.className = "btn-primary";
    if (m.ctaTone === "green") btnPri.classList.add("tone-green");
    else if (m.ctaTone === "amber") btnPri.classList.add("tone-amber");
    else if (m.ctaTone === "crimson") btnPri.classList.add("tone-crimson");
    btnPri.disabled = m.ctaDisabled;
    $("btn-primary-label").textContent = m.ctaLabel;

    $("btn-invite").classList.toggle("hidden", !m.isSteam);
    $("btn-invite").disabled = !running;
    $("btn-stop").classList.toggle("hidden", !running);

    // Right Art Card & Compact 4-Shot Mod Card
    $("art-net-badge").textContent = m.isSteam ? "STEAM" : "LAN";
    $("bartender-quote").textContent = m.quote;

    m.comps.forEach((c, i) => {
      const cell = $(`cs-${i}`);
      cell.title = `${c.name}: ${c.sub}`;
      renderShot($(`cs-svg-${i}`), c.pct, c.tone, 18, 22);
      const lbl = $(`cs-lbl-${i}`);
      lbl.textContent = c.num;
      lbl.className = `mono ${toneClass(c.tone)}`;
    });

    const showCompactBtn = m.missing > 0 && !m.installing;
    $("btn-compact-install").classList.toggle("hidden", !showCompactBtn);
    $("compact-ok-row").classList.toggle("hidden", showCompactBtn);
    if (showCompactBtn) {
      $("btn-compact-install").textContent = !ue4ssInstalled ? t("compactBtnInstall") : t("compactBtnUpdate");
      $("btn-compact-install").disabled = running || m.installing;
    } else {
      $("compact-sha-label").textContent = m.installing
        ? `${m.iprog.pct || 0}% · ${m.iprog.detail || "..."}`
        : `${verLabel} · SHA-256 OK`;
      $("btn-compact-update").disabled = running || m.installing;
    }

    // ==================== INSTALLER TAB ====================
    m.comps.forEach((c, i) => {
      renderShot($(`comp-svg-${i}`), c.pct, c.tone, 20, 24);
      $(`comp-name-${i}`).textContent = `${c.num} · ${c.name}`;
      $(`comp-sub-${i}`).textContent = c.sub;
      const b = $(`comp-badge-${i}`);
      b.textContent = c.badge;
      b.className = `comp-badge mono ${toneClass(c.tone)}`;

      renderShot($(`pour-svg-${i}`), c.pct, c.tone, 26, 32);
    });

    const ghBtn = $("btn-check-github");
    ghBtn.disabled = !!(update && update.checking);
    $("btn-github-label").textContent = update && update.checking
      ? t("checking")
      : canUpd ? t("updateTo")(update.latestVersion) : "GitHub";

    const pathEl = $("inst-game-path");
    pathEl.textContent = shortenPath(config.gameDirectory);
    pathEl.title = config.gameDirectory || "";
    $("btn-detect-game").disabled = running || m.installing;
    $("btn-browse-game").disabled = running || m.installing;

    $("sw-inst-debug").classList.toggle("on", !!config.showUe4ssConsole);
    $("sw-set-debug").classList.toggle("on", !!config.showUe4ssConsole);
    $("sw-verify-sha").classList.toggle("on", config.verifyLanFiles !== false);

    const instBtn = $("btn-inst-main");
    instBtn.className = "btn-primary";
    instBtn.disabled = running || m.installing || !gameDirValid;
    if (m.installing) {
      $("btn-inst-main-label").textContent = t("ctaInstalling")(m.iprog.pct || 0);
    } else if (!ue4ssInstalled) {
      $("btn-inst-main-label").textContent = t("instCtaFull");
    } else if (m.missing > 0) {
      $("btn-inst-main-label").textContent = t("instCtaSync");
    } else {
      instBtn.classList.add("tone-green");
      $("btn-inst-main-label").textContent = t("instCtaDone");
    }

    $("btn-reinstall-ue4ss").classList.toggle("hidden", !ue4ssInstalled);
    $("btn-reinstall-ue4ss").disabled = running || m.installing || !gameDirValid;

    const artBadge = $("inst-art-badge");
    artBadge.textContent = m.missing === 0 ? t("instArtReady") : m.installing ? `${m.iprog.pct || 0}%` : t("instArtWait");
    artBadge.className = `art-status-badge ${m.missing === 0 ? "tone-ok" : "tone-berry"}`;
    $("inst-pour-summary").textContent = m.installing
      ? t("pourBusy")(m.iprog.detail)
      : m.missing === 0 ? t("pourDone") : t("pourWait");

    // ==================== SETTINGS TAB ====================
    $("seg-steam").classList.toggle("active", m.isSteam);
    $("seg-lan").classList.toggle("active", !m.isSteam);
    $("seg-steam").disabled = running;
    $("seg-lan").disabled = running;

    if (document.activeElement !== $("set-match-port")) $("set-match-port").value = config.matchPort || 7777;
    if (document.activeElement !== $("set-sync-port")) $("set-sync-port").value = config.syncPort || 7778;
    if (document.activeElement !== $("set-host-ip")) $("set-host-ip").value = config.hostIp || "";
    if (document.activeElement !== $("set-room-code")) $("set-room-code").value = config.roomId || "";
    $("set-match-port").disabled = running;
    $("set-sync-port").disabled = running;
    $("set-host-ip").disabled = running;
    $("set-room-code").disabled = running;
    $("btn-gen-room").disabled = running;

    $("set-profile-tag").textContent = `+ ПРОФИЛЬ · ${verLabel}`;
    const hasLocalSteam = !!steam.localId;
    $("set-local-steam-row").classList.toggle("hidden", !hasLocalSteam);
    if (hasLocalSteam) {
      renderAvatar($("set-local-avatar"), "host", true, steam.localAvatar, !!steam.localAvatar);
      $("set-local-name").textContent = steam.localName || "Steam";
      $("set-local-id").textContent = `${steam.localId.slice(0, 6)}…${steam.localId.slice(-4)}`;
    }

    // ==================== CONSOLE TAB ====================
    const cpill = $("console-status-pill");
    cpill.textContent = sidecarAlive ? t("sidecarLive") : t("sidecarOff");
    cpill.classList.toggle("live", sidecarAlive);
    $("inp-cmd").disabled = !sidecarAlive;
    $("btn-send-cmd").disabled = !sidecarAlive;
  }

  // ==================== EVENT LISTENERS ====================
  // Topbar drag & controls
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
  $("btn-close").addEventListener("click", () => post({ type: "windowClose" }));

  // Tabs
  document.querySelectorAll(".tab-btn").forEach((btn) => {
    btn.addEventListener("click", () => switchTab(btn.dataset.tab));
  });
  $("btn-go-installer").addEventListener("click", () => switchTab("installer"));

  // Language & Transport quick toggle
  $("btn-lang").addEventListener("click", () => {
    pushConfigPatch({ language: lang() === "ru" ? "en" : "ru" });
  });
  $("btn-net-toggle").addEventListener("click", () => {
    if (state.running) return;
    const next = (state.config.transportMode || "steam") === "steam" ? "lan" : "steam";
    pushConfigPatch({ transportMode: next });
    showToast(
      next === "steam"
        ? (lang() === "ru" ? "Режим Steam: авто-аватарки и инвайт" : "Steam mode: auto avatars & invites")
        : (lang() === "ru" ? "Режим LAN TCP: локальные аватары" : "LAN TCP mode: local bar avatars"),
      "info"
    );
  });

  $("btn-hdr-update").addEventListener("click", () => post({ type: "applyGitHubUpdate" }));

  // Table -> Ready copy button
  $("btn-check-copy").addEventListener("click", () => {
    const val = $("btn-check-copy").dataset.copyVal;
    if (val) post({ type: "copyText", text: val });
  });

  // Seats (role switcher)
  $("seat-host").addEventListener("click", () => {
    if (!state.running) pushConfigPatch({ role: "host" });
  });
  $("seat-guest").addEventListener("click", () => {
    if (!state.running) pushConfigPatch({ role: "guest" });
  });

  // LAN inline bar
  $("lan-guest-ip").addEventListener("change", (e) => {
    pushConfigPatch({ hostIp: e.target.value.trim() });
  });
  $("lan-guest-room").addEventListener("change", (e) => {
    pushConfigPatch({ roomId: e.target.value.trim() });
  });
  $("btn-lan-copy").addEventListener("click", () => {
    const addr = $("lan-host-addr").textContent.trim();
    if (addr) post({ type: "copyText", text: addr });
  });
  $("btn-lan-fw").addEventListener("click", () => post({ type: "openFirewall" }));

  // Table actions
  $("btn-primary").addEventListener("click", () => {
    switch (currentPrimaryAction) {
      case "gotoInstaller":
        switchTab("installer");
        break;
      case "installUe4ss":
        post({ type: "installUe4ss" });
        break;
      case "start": {
        const cfg = { ...state.config };
        if (cfg.transportMode === "lan" && cfg.role === "guest") {
          cfg.hostIp = $("lan-guest-ip").value.trim() || cfg.hostIp;
          cfg.roomId = $("lan-guest-room").value.trim() || cfg.roomId;
        }
        post({ type: "start", config: cfg });
        break;
      }
      case "steamInvite":
        post({ type: "steamInvite" });
        break;
      case "ready":
      case "unready":
        post({ type: "lobbyCommand", command: currentPrimaryAction });
        break;
      case "launchGame":
        post({ type: "launchGame", gameDirectory: state.config.gameDirectory });
        break;
      case "reconnectGuest":
        post({ type: "reconnectGuest" });
        break;
      case "safeExitPause":
        post({ type: "safeExitPause" });
        break;
    }
  });

  $("btn-game").addEventListener("click", () => {
    post({ type: "launchGame", gameDirectory: state.config.gameDirectory });
  });
  $("btn-invite").addEventListener("click", () => post({ type: "steamInvite" }));
  $("btn-stop").addEventListener("click", () => {
    if (state.room && state.room.paused) post({ type: "safeExitPause" });
    else post({ type: "stop" });
  });

  // Compact mod card actions
  $("btn-compact-install").addEventListener("click", () => {
    if (!state.gameDirValid) { switchTab("installer"); return; }
    if (!state.ue4ssInstalled) post({ type: "installUe4ss" });
    else post({ type: "checkUpdateMod" });
  });
  $("btn-compact-update").addEventListener("click", () => post({ type: "checkUpdateMod" }));

  // Installer tab actions
  $("btn-check-github").addEventListener("click", () => {
    if (state.update && state.update.available && state.update.hasDownload) {
      post({ type: "applyGitHubUpdate" });
    } else {
      post({ type: "checkGitHubUpdate" });
    }
  });
  $("btn-detect-game").addEventListener("click", () => post({ type: "detectGameDir" }));
  $("btn-browse-game").addEventListener("click", () => post({ type: "browseGameDir" }));
  $("sw-inst-debug").addEventListener("click", () => {
    pushConfigPatch({ showUe4ssConsole: !state.config.showUe4ssConsole }, true);
  });
  $("btn-inst-main").addEventListener("click", () => {
    if (!state.ue4ssInstalled) post({ type: "installUe4ss" });
    else post({ type: "checkUpdateMod" });
  });
  $("btn-reinstall-ue4ss").addEventListener("click", () => post({ type: "installUe4ss" }));

  // Settings tab actions
  $("seg-steam").addEventListener("click", () => {
    if (!state.running) pushConfigPatch({ transportMode: "steam" });
  });
  $("seg-lan").addEventListener("click", () => {
    if (!state.running) pushConfigPatch({ transportMode: "lan" });
  });
  $("btn-gen-room").addEventListener("click", () => post({ type: "generateRoomCode" }));
  $("sw-verify-sha").addEventListener("click", () => {
    pushConfigPatch({ verifyLanFiles: !(state.config.verifyLanFiles !== false) });
  });
  $("sw-set-debug").addEventListener("click", () => {
    pushConfigPatch({ showUe4ssConsole: !state.config.showUe4ssConsole }, true);
  });
  $("btn-set-firewall").addEventListener("click", () => post({ type: "openFirewall" }));
  $("btn-reset-cfg").addEventListener("click", () => post({ type: "resetConfig" }));
  $("btn-save-cfg").addEventListener("click", () => {
    pushConfigPatch({
      matchPort: parseInt($("set-match-port").value, 10) || 7777,
      syncPort: parseInt($("set-sync-port").value, 10) || 7778,
      hostIp: $("set-host-ip").value.trim(),
      roomId: $("set-room-code").value.trim(),
    }, true);
  });
  ["set-match-port", "set-sync-port", "set-host-ip", "set-room-code"].forEach((id) => {
    $(id).addEventListener("change", () => {
      pushConfigPatch({
        matchPort: parseInt($("set-match-port").value, 10) || 7777,
        syncPort: parseInt($("set-sync-port").value, 10) || 7778,
        hostIp: $("set-host-ip").value.trim(),
        roomId: $("set-room-code").value.trim(),
      }, false);
    });
  });

  // Console actions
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
    post({ type: "clearLogs" });
  });
  $("btn-copy-log").addEventListener("click", () => {
    const text = logLines.map((l) => `[${l.time}] ${l.text}`).join("\n");
    if (text) post({ type: "copyText", text });
  });

  // ==================== HOST BRIDGE ====================
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", (e) => {
      const msg = e.data;
      if (!msg || !msg.type) return;
      if (msg.type === "state") {
        state = { ...state, ...msg };
        render();
      } else if (msg.type === "log" && msg.entry) {
        appendLogEntry(msg.entry);
      } else if (msg.type === "toast") {
        showToast(msg.text || "", msg.kind || "info");
      }
    });
  }

  render();
  post({ type: "init" });
})();
