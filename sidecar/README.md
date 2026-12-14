# Модель матча (Sidecar)

Автономная консольная модель хоста и имитатор моста на C# (.NET 8) для проверки протокола v0 без запущенной игры. Проверено на SDK `.NET 8.0.301`.

## Структура

- `sidecar/PukeySidecar.sln` — решение .NET 8.
- `sidecar/src/PukeySidecar.Core/` — протокол v0 (`Protocol.cs`), локальный протокол моста (`BridgeProtocol.cs`), состояние матча и автомат запроса (`MatchState.cs`, `HostEngine.cs`), адаптеры моста (`IBridgeAdapter.cs`, `FileSpoolBridgeAdapter.cs`), общие интерфейсы пир-транспорта (`IPeerTransport.cs`), TCP и WebSocket Relay JSONL транспорты (`TcpJsonlTransport.cs`, `WebSocketJsonlTransport.cs`), сессии двух копий (`TwoCopySession.cs`), персональные проекции и снимки для A и B (`Projections.cs`).
- `sidecar/src/PukeyRelay/` — минимальный «слепой» WebSocket-посредник (.NET 8) для игры между двумя ПК через NAT/интернет (`IAM-14`).
- `sidecar/src/PukeySidecar.Cli/` — консольный запуск эталонного хода `c7` из [fixtures/turn.jsonl](../fixtures/turn.jsonl) (`IAM-3` / `T01`), интерактивный режим `--live-bridge` (`IAM-8` / `T01`–`T06`), режимы двух копий `--host` / `--guest` (LAN TCP и `--relay` / `--room`) и проверка сетевого транспорта `--probe-host` / `--probe-guest` (`IAM-14`).
- `sidecar/tests/PukeySidecar.Tests/` — модульные и интеграционные тесты xUnit для `T01`–`T08`, `IAM-10`–`IAM-14` (`NetworkTransportTests.cs`).

## Команды запуска (из корня репозитория)

### 1. Воспроизвести эталонный ход `c7` (`IAM-3` / `T01`)

```powershell
dotnet run --project sidecar/src/PukeySidecar.Cli
```

Ожидаемый результат:
- До подтверждения моста: `BridgeCalls=1`, `GlassSelectedCount=0`, `seq=11`.
- После подтверждения моста: `BridgeCalls=1`, `GlassSelectedCount=1`, `seq=12`.
- Выходной JSON совпадает со строкой 3 из `fixtures/turn.jsonl`:
  `{"v":0,"type":"GlassSelected","match":"m1","turn":7,"choice":"c7","actor":"B","slot":1,"seq":12}`
- Снимки `View A` и `View B` сохраняют слоты `0, 1, 2` слева направо и не содержат чужих секретов.

### 2. Запустить тесты `T01`–`T07` (`IAM-3`, `IAM-5`, `IAM-6`)

```powershell
dotnet test sidecar/PukeySidecar.sln
```

Покрытие:
- `T01` (`IAM-3`) — эталон `fixtures/turn.jsonl`, граница подтверждения, `seq=12`.
- `T02` (`IAM-5`) — повторы команды до/после подтверждения, другой слот с тем же ключом, повтор подтверждения.
- `T03` (`IAM-5`) — привязка отправителя к соединению (отказ для соединения A даже при подмене `actor: "B"` в JSON).
- `T04` (`IAM-5`) — устаревшие `match`/`turn`/`choice`, неверная версия/тип, смена доски и выпуск нового `choice`.
- `T05` (`IAM-5`) — неверные значения `slot` (`-1`, `3`, `1.5`, `null`, `"1"`, отсутствие поля) без изменения состояния.
- `T06` (`IAM-5`) — потеря ответа моста, отсутствие слепого повтора, ветки сверки (подтверждено, не выполнено, неизвестно → пауза).
- `T07` (`IAM-6`) — персональные проекции A и B в обе стороны с контрольными секретами в руках и закрытых стаканах, личная «Проверка» в событиях и снимках, слот `0` слева у обоих.
- `FileSpoolBridgeAdapterTests` (`IAM-8`) — атомарная доставка через `to_bridge/` и `to_sidecar/`, игнорирование `*.tmp`, защита от дублей, отказ при `ended: false`, таймаут и сверка (`executed` / `not_executed` / `unknown`), `BridgeReleaseAi`.
- `TwoCopyT08Tests` (`IAM-9`) — две стороны A и B, два изолированных спула + TCP JSONL транспорт, синхронизация доски (`BridgeBoardState` → `BridgeSyncBoard`), поочерёдный ход (`B` → `A` с новым `choice` и оставшимися слотами), совпадение открытой доски, `seq`, фазы и опьянения без двойного эффекта, сохранение изоляции `T07`, детект расхождения опьянения на госте.

### 3. Запустить локальную связку с UE4SS `PukeyBridge` (`IAM-8` / `T01`–`T06`)

```powershell
dotnet run --project sidecar/src/PukeySidecar.Cli -- --live-bridge --clear-spool --timeout-ms 4000
```

Параметры:
- `--ipc-dir <path>` — переопределить каталог спула (по умолчанию `%LOCALAPPDATA%\PUKEYOnline\ipc` или переменная окружения `PUKEY_IPC_DIR`).
- `--timeout-ms <ms>` — таймаут ожидания `BridgeConfirmed` перед переходом в `Reconciling` и отправкой `BridgeReconcile` (по умолчанию `4000`).
- `--clear-spool` — очистить `to_bridge/` и `to_sidecar/` при старте.

Интерактивные команды в `--live-bridge`: `b <slot>` (`T01`), `dup [slot]` (`T02`), `a [slot]` (`T03`), `stale [match|turn|choice|all]` (`T04`), `invalid` (`T05`), `drop-next` / `reconcile` (`T06`), `release`, `status`, `clear`, `help`, `quit`. Подробный сценарий прогона с живой игрой и проверкой разрыва канала описан в [docs/handoffs/IAM-8.md](../docs/handoffs/IAM-8.md).

### 4. Запустить две копии игры (`IAM-9` / `T08`)

Терминал 1 — **Sidecar Host (A)**:

```powershell
dotnet run --project sidecar/src/PukeySidecar.Cli -- --host --port 7777 --ipc-dir "$env:LOCALAPPDATA\PUKEYOnline\ipc_a" --clear-spool
```

Терминал 2 — **Sidecar Guest (B)** (локально `127.0.0.1:7777` или `<LAN-IP>:7777` на втором ПК):

```powershell
dotnet run --project sidecar/src/PukeySidecar.Cli -- --guest --connect 127.0.0.1:7777 --ipc-dir "$env:LOCALAPPDATA\PUKEYOnline\ipc_b" --clear-spool
```

Копии игры запускаются с изолированными переменными окружения:
- Копия A (хост): `PUKEY_IPC_DIR=%LOCALAPPDATA%\PUKEYOnline\ipc_a`, `PUKEY_ROLE=host`
- Копия B (гость): `PUKEY_IPC_DIR=%LOCALAPPDATA%\PUKEYOnline\ipc_b`, `PUKEY_ROLE=guest`

Пошаговая инструкция запуска двух копий игры и сверки журналов A и B описана в [docs/handoffs/IAM-9.md](../docs/handoffs/IAM-9.md).

### 5. Запустить WebSocket Relay и проверить транспорт между двумя ПК (`IAM-14`)

Сервер-посредник (`PukeyRelay`):

```powershell
dotnet run --project sidecar/src/PukeyRelay -- --port 8080 --bind 0.0.0.0
```

Быстрая проверка обмена `ChoiceRequested` → `ChooseGlass` → `GlassSelected` (без игры):

```powershell
# ПК 1 (Host)
dotnet run --project sidecar/src/PukeySidecar.Cli -- --probe-host --relay ws://<relay-host>:8080 --room test14

# ПК 2 (Guest)
dotnet run --project sidecar/src/PukeySidecar.Cli -- --probe-guest --relay ws://<relay-host>:8080 --room test14 --slot 1
```

Полноценный режим двух копий через посредника:

```powershell
# ПК 1 (Host)
dotnet run --project sidecar/src/PukeySidecar.Cli -- --host --relay ws://<relay-host>:8080 --room match1 --clear-spool

# ПК 2 (Guest)
dotnet run --project sidecar/src/PukeySidecar.Cli -- --guest --relay ws://<relay-host>:8080 --room match1 --clear-spool
```

Подробный отчёт и сравнение транспортов (Steam Lobby / Invite / P2P vs WebSocket Relay) описаны в [docs/handoffs/IAM-14.md](../docs/handoffs/IAM-14.md).

## Ограничения

Автоматические тесты в `sidecar/` (`dotnet test`) проверяют модель и файловый спул **без запущенной игры** (не засчитываются за проверку в игре). Прогон связки `PukeyBridge` + `--live-bridge` в живой игре (`IAM-8`) и синхронизация двух копий игры (`IAM-9`) требуют запуска игры с UE4SS 4.0.0.

## IAM-15 · Комната на двоих

Команды выполняются из корня репозитория в отдельных терминалах. Сначала запусти хоста. Без --room он напечатает сгенерированный код в строке [ROOM].

~~~powershell
dotnet run --project sidecar/src/PukeySidecar.Cli -- --host --lobby --room ABC123 --port 7777 --ipc-dir ./tmp-a
dotnet run --project sidecar/src/PukeySidecar.Cli -- --guest --lobby --room ABC123 --connect 127.0.0.1:7777 --ipc-dir ./tmp-b
~~~

Для двух ПК укажи LAN IP хоста. Для Relay запусти сервер по инструкции IAM-14 и замени --port 7777 и --connect 127.0.0.1:7777 в соответствующих командах на --relay ws://127.0.0.1:8080 с адресом сервера. Для игры используй штатный IPC каждой копии вместо тестовых каталогов. Обе стороны должны включить --lobby. Без него сохраняется запуск IAM-9/14.

Команда status показывает версию и состояние обоих участников. Введи ready на одной стороне, проверь ожидание, затем unready. После ready у обоих появится MatchStarted и первый запрос выбора. Команда leave закрывает подключение. После выхода B снова запусти гостя с тем же кодом и подтверди готовность заново на обоих ПК.

В PukeyLauncher с обновлённым CLI режим включён автоматически. Host нажимает «Новый код», «Копировать» и запускает сервер. Guest вводит код и IP хоста либо тот же Relay URL. Дождись host=online и guest=online, проверь кнопки «Готов», «Не готов» и «Выйти». Подробности в [отчёте IAM-15](../docs/handoffs/IAM-15.md).

## Steam Lobby, приглашения друзей и Valve SDR (IAM-21)

Сборка внутриигровой x64 DLL (`bridge/PukeySteam/pukey_steam.dll`, MSVC):

```powershell
powershell -ExecutionPolicy Bypass -File bridge/PukeySteam/build.ps1 -CopyToGame
```

Запуск Sidecar поверх локального шлюза `pukey_steam.dll` (`127.0.0.1:7779`):

```powershell
# Host (создать лобби и открыть Steam Overlay «Пригласить друзей»):
dotnet run --project sidecar/src/PukeySidecar.Cli -- --host --steam --steam-invite --lobby --clear-spool

# Guest (после принятия приглашения друга в Steam):
dotnet run --project sidecar/src/PukeySidecar.Cli -- --guest --steam --lobby --clear-spool
```

В игре горячая клавиша **`F5`** также создаёт Steam Lobby и открывает нативный Steam Overlay «Пригласить друзей». В `PukeyLauncher` доступен режим **«Steam (Пригласить друга)»** и кнопка **«Пригласить через Steam»** (наряду с `LAN / Porthole TCP` и `WebSocket Relay`). Подробности в [отчёте IAM-21](../docs/handoffs/IAM-21.md).

## Восстановление матча после разрыва (IAM-16 / T09)

- Автотесты `ReconnectT09Tests` (`dotnet test sidecar/PukeySidecar.sln`) проверяют разрыв до подтверждения (`Open` и `Reserved`), разрыв после подтверждения (`lastSeq < host.Seq`), расхождение (`lastSeq > host.Seq` и чужой `match` → `MatchPaused` + безопасный выход `RoomLeave`), сквозное переподключение поверх **TCP**, **WebSocket Relay** и **Steam SDR**, изоляцию `T07` и указатель `to_bridge/latest.seq`.
- CLI-команды для переподключения гостя:
  ```powershell
  # Переподключение нового экземпляра Guest с последним известным seq:
  dotnet run --project sidecar/src/PukeySidecar.Cli -- --guest --lobby --room ABC123 --connect 127.0.0.1:7777 --reconnect-match m1 --reconnect-seq 11

  # Или в интерактивной консоли запущенного Guest:
  reconnect m1 11
  leave
  ```
- В `PukeyLauncher` при разрыве/расхождении отображается баннер `ПАУЗА`, кнопка **«Переподключиться (seq=N)»** (для Guest) и кнопка **«Безопасный выход»** (для обеих сторон). Подробности в [отчёте IAM-16](../docs/handoffs/IAM-16.md).
