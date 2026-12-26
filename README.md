<table>
<tr>
<td width="285" valign="top">
<img src="sidecar/src/PukeyLauncher/wwwroot/assets/bar-table.jpg" alt="Фамм за барной стойкой" width="275" />
</td>
<td valign="top">

# PUKEY ONLINE

**Русский** · [English](README.en.md)

**Зеркальный PvP 1v1 онлайн-мод для *Drunken Goddess Reflux*.**

Оба сидят в своей копии игры за себя — **Фамм напротив за стойкой в реальном времени повторяет выбор стаканов, трюки и перки твоего друга.**

<p><a href="https://github.com/iamshiro/pukey-online-mod/releases/latest"><img src="https://img.shields.io/github/v/release/iamshiro/pukey-online-mod?style=flat-square&color=ea4585&label=version" alt="Версия" /></a> <a href="https://github.com/iamshiro/pukey-online-mod/releases"><img src="https://img.shields.io/github/downloads/iamshiro/pukey-online-mod/total?style=flat-square&color=25b36d&label=downloads" alt="Загрузки" /></a> <a href="#как-сыграть-за-60-секунд"><img src="https://img.shields.io/badge/net-Steam%20P2P%20%7C%20LAN-66c0f4?style=flat-square" alt="Сеть" /></a> <a href="#gui-лаунчер"><img src="https://img.shields.io/badge/Windows-x64%20%7C%20UE4SS-2e2436?style=flat-square" alt="Платформа" /></a></p>

- **Установка в 1 клик:** сам находит игру, ставит UE4SS и отключает 5 несовместимых хуков UE 5.8.
- **Без проброса портов:** нативное Steam-лобби, инвайт через Steam Overlay и Valve SDR — плюс прямой LAN TCP.
- **Обновления и защита:** проверка релизов с GitHub по SHA-256 и переключатель интерфейса `RU / EN`.

👉 [**Скачать последний релиз**](https://github.com/iamshiro/pukey-online-mod/releases/latest) · [**Сообщить о баге**](https://github.com/iamshiro/pukey-online-mod/issues) · [**Сборка релизов**](.github/workflows/release.yml)

</td>
</tr>
</table>

## GUI-лаунчер

Всё управление в одном окне (`PUKEY Online.exe`) — без ручной возни с конфигами.

| Стол и лобби | Установка UE4SS и мода в 1 клик |
| :---: | :---: |
| ![Лаунчер PUKEY Online — вкладка «Стол»](docs/assets/gui-table-ru.png) | ![Лаунчер PUKEY Online — вкладка «Установщик»](docs/assets/gui-installer-ru.png) |

- **Стол** — стойка готовности (шоты-индикаторы), выбор Host/Guest, автоподгрузка Steam-аватаров и ников, кнопка инвайта и баннер паузы при разрыве.
- **Установщик** — проверка из 4 шагов (папка игры, UE4SS Runtime, патч UE 5.8, `PukeyBridge` + `pukey_steam.dll`), установка в 1 клик и обновления с проверкой SHA-256.
- **Настройки** — переключение `Steam / LAN TCP`, порты матча и проверки (`7777` / `7778`), генератор кода комнаты, кнопка Windows Firewall и дебаг-консоль UE4SS.
- **Консоль** — живые логи Sidecar и ручные команды (`status`, `ready`, `invite`, `leave`).

## Как сыграть за 60 секунд

<table>
<tr>
<td width="50%" valign="top">

### Через Steam *(рекомендуется)*
1. Скачай и распакуй [последний релиз](https://github.com/iamshiro/pukey-online-mod/releases/latest), запусти `PUKEY Online.exe`.
2. Открой вкладку **«Установщик»** → нажми **«Установить UE4SS и мод в 1 клик»**.
3. **Host:** нажми **«Открыть стол (Host)»** → **«Игра»** → **«Инвайт»** (или `F5` в игре).  
   **Guest:** прими приглашение в Steam → оба жмите **«Готов»**.

</td>
<td width="50%" valign="top">

### По локальной сети (LAN)
1. Переключи режим в шапке лаунчера (или в **«Настройках»**) на **LAN**.
2. **Host:** нажми **«Открыть стол»**, скопируй IP и код комнаты (нажми **Firewall**, если Windows блокирует порты `7777`/`7778`).
3. **Guest:** выбери **Guest**, введи IP хоста + код комнаты, подключись и нажми **«Готов»**.

</td>
</tr>
</table>

## Что синхронизируется

<table>
<tr>
<td valign="top">

- **Общий стол (`0 / 1 / 2`):** одинаковый порядок стаканов слева направо, состав напитков и множители (`MultiplyAlcohol` / «Благословение демона») на обоих экранах.
- **Трюки и перки:** личная **«Проверка»** (владелец видит напиток, соперник — только факт без спойлера), **«Две руки»**, **«Печень демона»**, **«Охлаждение»**, общие правила и уравнивание лимитов в **Hard Mode**.
- **Восстановление и реванш:** при разрыве стол безопасно встаёт на паузу и возвращается с последнего `seq` без дублей хода; чистый сброс между партиями.
- **Озвучка и язык:** работает с оригиналом и русским дубляжом; интерфейс лаунчера на `RU / EN`.

### Горячие клавиши в игре

| Клавиша | Действие |
| :---: | --- |
| `F5` | Создать Steam-лобби и открыть Steam Overlay **«Пригласить друзей»** |
| `F6` | Включить мост вручную *(обычно включается сам при старте матча)* |
| `F8` | Отключить мост и мгновенно вернуть штатный ИИ барменши |

</td>
<td width="225" valign="top">
<img src="sidecar/src/PukeyLauncher/wwwroot/assets/bar-install.jpg" alt="Фамм предлагает розовый шот" width="215" />
</td>
</tr>
</table>

---

<details>
<summary><b>Для разработчиков — архитектура и сборка из исходников</b></summary>

### Архитектура

`UE4SS PukeyBridge (Lua)` ↔ `Файловый JSON IPC` ↔ `PukeySidecar (.NET 8)` ↔ `pukey_steam.dll (Valve SDR) / LAN TCP`

```text
bridge/
  PukeyBridge/           # UE4SS Lua-мост: хуки игры, IPC-спул, синхронизация доски и статов
  PukeySteam/            # Нативная x64 C++ DLL (steam_api64.dll v164: Lobby, Overlay, Valve SDR)
  diagnostics/           # Скрипты трассировки и сборщик логов (collect_logs.bat)
sidecar/
  src/PukeyLauncher/     # WinForms + WebView2 GUI, автоустановщик UE4SS, GitHubUpdater
  src/PukeySidecar.Core/ # Авторитетный HostEngine, протокол v0, проекции T07, транспорты
  src/PukeySidecar.Cli/  # Консольный раннер (--host, --guest, --steam, --live-bridge)
  src/PukeyRelay/        # Опциональный слепой WebSocket-релей для CLI/тестов
  tests/                 # Автотесты xUnit (модель хода, лобби, reconnect, лаунчер, SHA-256)
```

### Сборка и тесты

```powershell
# Сборка внутриигровой Steam DLL (нужен MSVC x64)
powershell -ExecutionPolicy Bypass -File bridge/PukeySteam/build.ps1

# Запуск всех модульных и интеграционных тестов (.NET 8)
dotnet test sidecar/PukeySidecar.sln
```

Релизные архивы (`PUKEY_Online_v*_release.zip` + `SHA256SUMS.txt`) собираются автоматически через [.github/workflows/release.yml](.github/workflows/release.yml) по тегам `v*`.

</details>
