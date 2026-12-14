# PUKEY Online

Онлайн-мультиплеер мод и лаунчер для **Drunken Goddess Reflux** (*PUKEY GODDESS SHOT TRICK*).  
Два игрока играют по сети через **Steam** (Valve SDR, без проброса портов и VPN), LAN или WebSocket Relay.

## Скачать и запустить

1. Скачай последний архив **`PUKEY_Online_vX.Y.Z_release.zip`** из раздела [Releases](https://github.com/iamshiro/pukey-online-mod/releases/latest).
2. Распакуй архив в любую папку и запусти **`PUKEY Online.exe`**.
3. Если в игре ещё не установлен UE4SS — открой **Настройки → Установить UE4SS** (лаунчер скачает UE4SS сам и отключит всплывающие дебаг-окна).
4. На главном экране следуй шагам `1 → 2 → 3 → 4`:
   - Выбери роль (**Host** или **Guest**) и нажми **«Запустить Host / Guest»**.
   - Нажми **«Запустить игру»**.
   - Host нажимает **«Пригласить через Steam»** (или **F5** в игре), Guest принимает приглашение.
   - Когда оба игрока появятся в комнате — нажмите **«Готов к матчу»**.

## Автообновление
Лаунчер автоматически проверяет новые релизы в этом репозитории и предлагает обновиться в 1 клик.

## Сборка из исходников
- **Sidecar + Launcher:** .NET 8 SDK (`sidecar/PukeySidecar.sln`, `sidecar/src/PukeyLauncher/PukeyLauncher.csproj`)
- **Steam Gateway DLL:** MSVC x64 (`bridge/PukeySteam/build.ps1`)
- **UE4SS Lua Bridge:** `bridge/PukeyBridge/Scripts/main.lua`