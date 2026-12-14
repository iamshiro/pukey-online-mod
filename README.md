# PUKEY Online

Online multiplayer mod & launcher for **Drunken Goddess Reflux** (*PUKEY GODDESS SHOT TRICK*).  
Play 1v1 online with a friend via **Steam** (Valve SDR, no port forwarding or VPN needed) or **LAN**.

---

## English — Quick Start

1. Download **`PUKEY_Online_v0.1.0_release.zip`** from [Releases](https://github.com/iamshiro/pukey-online-mod/releases/latest).
2. Extract it anywhere and run **`PUKEY Online.exe`** (click **`RU`** in the top bar to switch to **`EN`**).
3. If UE4SS is not installed in your game yet, open **Settings → Install UE4SS** (it downloads UE4SS automatically and disables debug console popups).
4. Follow steps `1 → 2 → 3 → 4` on the Play tab:
   - Pick your role (**Host** or **Guest**) and click **Start Host / Guest**.
   - Click **Launch Game**.
   - Host clicks **Invite via Steam** (or presses **F5** in-game); Guest accepts the Steam invite.
   - Once both players appear in the room, click **Ready for Match**.

---

## Русский — Быстрый старт

1. Скачай **`PUKEY_Online_v0.1.0_release.zip`** из раздела [Releases](https://github.com/iamshiro/pukey-online-mod/releases/latest).
2. Распакуй архив в любую папку и запусти **`PUKEY Online.exe`**.
3. Если в игре ещё не установлен UE4SS — открой **Настройки → Установить UE4SS** (лаунчер скачает UE4SS сам и отключит всплывающие дебаг-окна).
4. На вкладке «Игра» следуй шагам `1 → 2 → 3 → 4`:
   - Выбери роль (**Host** или **Guest**) и нажми **«Запустить Host / Guest»**.
   - Нажми **«Запустить игру»**.
   - Host нажимает **«Пригласить через Steam»** (или **F5** в игре), Guest принимает приглашение.
   - Когда оба игрока появятся в комнате — нажмите **«Готов к матчу»**.

---

## Build from Source
- **Sidecar + Launcher:** .NET 8 SDK (`sidecar/PukeySidecar.sln`, `sidecar/src/PukeyLauncher/PukeyLauncher.csproj`)
- **Steam Gateway DLL:** MSVC x64 (`bridge/PukeySteam/build.ps1`)
- **UE4SS Lua Bridge:** `bridge/PukeyBridge/Scripts/main.lua`