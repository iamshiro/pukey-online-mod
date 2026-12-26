<table>
<tr>
<td width="285" valign="top">
<img src="sidecar/src/PukeyLauncher/wwwroot/assets/bar-table.jpg" alt="Fam at the bar counter" width="275" />
</td>
<td valign="top">

# PUKEY ONLINE

**English** · [Русский](README.ru.md)

**1v1 Mirror PvP multiplayer mod for *Drunken Goddess Reflux*.**

Both players run their own copy of the game from the normal Player seat — **Fam across the counter mirrors your friend's choices, tricks, and perks in real time.**

<p><a href="https://github.com/iamshiro/pukey-online-mod/releases/latest"><img src="https://img.shields.io/github/v/release/iamshiro/pukey-online-mod?style=flat-square&color=ea4585&label=version" alt="Version" /></a> <a href="https://github.com/iamshiro/pukey-online-mod/releases"><img src="https://img.shields.io/github/downloads/iamshiro/pukey-online-mod/total?style=flat-square&color=25b36d&label=downloads" alt="Downloads" /></a> <a href="#play-in-60-seconds"><img src="https://img.shields.io/badge/net-Steam%20P2P%20%7C%20LAN-66c0f4?style=flat-square" alt="Transport" /></a> <a href="#launcher-gui"><img src="https://img.shields.io/badge/Windows-x64%20%7C%20UE4SS-2e2436?style=flat-square" alt="Platform" /></a></p>

- **1-Click Setup:** Auto-detects the game, installs UE4SS, and patches 5 incompatible UE 5.8 hooks.
- **Zero Port Forwarding:** Native Steam Lobby, Overlay Invite, and Valve SDR P2P — plus Direct LAN TCP.
- **Built-in Updater & Safety:** GitHub release checks with SHA-256 verification and `EN / RU` UI toggle.

👉 [**Download Latest Release**](https://github.com/iamshiro/pukey-online-mod/releases/latest) · [**Issues & Bug Reports**](https://github.com/iamshiro/pukey-online-mod/issues) · [**Release CI**](.github/workflows/release.yml)

</td>
</tr>
</table>

## Launcher GUI

Everything lives in a single window (`PUKEY Online.exe`) — no manual config editing.

| Table & Lobby | 1-Click UE4SS & Mod Installer |
| :---: | :---: |
| ![PUKEY Online Launcher — Table tab](docs/assets/gui-table-en.png) | ![PUKEY Online Launcher — Installer tab](docs/assets/gui-installer-en.png) |

- **Table** — Ready Counter shot gauges, Host/Guest seats, automatic Steam avatars & nicknames, invite controls, and disconnect pause banner.
- **Installer** — 4-step check (Game Folder, UE4SS Runtime, UE 5.8 Patch, `PukeyBridge` + `pukey_steam.dll`) with 1-click install and GitHub SHA-256 updates.
- **Settings** — `Steam / LAN TCP` switch, match & verify ports (`7777` / `7778`), room code generator, Windows Firewall button, and UE4SS debug console toggle.
- **Console** — Live Sidecar logs and manual commands (`status`, `ready`, `invite`, `leave`).

## Play in 60 Seconds

<table>
<tr>
<td width="50%" valign="top">

### Steam P2P *(Recommended)*
1. Download and unzip the [latest release](https://github.com/iamshiro/pukey-online-mod/releases/latest), then run `PUKEY Online.exe`.
2. Open **Installer** → click **Install UE4SS & Mod in 1 Click**.
3. **Host:** click **Open Table (Host)** → **Game** → **Invite** (or press `F5` in-game).  
   **Guest:** accept the Steam invite → both click **Ready**.

</td>
<td width="50%" valign="top">

### LAN / Direct TCP
1. Switch transport to **LAN** in the top bar (or **Settings**).
2. **Host:** click **Open Table**, copy your IP & Room Code (click **Firewall** if Windows blocks ports `7777`/`7778`).
3. **Guest:** pick **Guest**, enter Host IP + Room Code, connect, and click **Ready**.

</td>
</tr>
</table>

## What's Synced

<table>
<tr>
<td valign="top">

- **Shared Board (`0 / 1 / 2`):** Same left-to-right glass order, drink contents, and multipliers (`MultiplyAlcohol` / Demon's Blessing) on both screens.
- **Private Tricks & Perks:** Secret **Check** (owner sees the drink, opponent only sees the action — zero leaks), **Two Hands**, **Demon Liver**, **Cooling**, Global Rules, and **Hard Mode** limit parity.
- **Disconnect Recovery & Rematch:** Drops freeze the table safely and resume from the last confirmed `seq` without duplicate turns; clean reset between matches.
- **Audio & Localization:** Works with original audio and fan dubs; full `EN / RU` launcher interface.

### In-Game Hotkeys

| Key | Action |
| :---: | --- |
| `F5` | Create Steam Lobby & open Steam Overlay **Invite Friends** |
| `F6` | Manually enable bridge *(auto-enables on match start)* |
| `F8` | Disable bridge & immediately restore vanilla AI |

</td>
<td width="225" valign="top">
<img src="sidecar/src/PukeyLauncher/wwwroot/assets/bar-install.jpg" alt="Fam pouring a pink shot" width="215" />
</td>
</tr>
</table>

---

<details>
<summary><b>For Developers — Architecture & Build From Source</b></summary>

### Architecture

`UE4SS PukeyBridge (Lua)` ↔ `Atomic JSON IPC Spool` ↔ `PukeySidecar (.NET 8)` ↔ `pukey_steam.dll (Valve SDR) / LAN TCP`

```text
bridge/
  PukeyBridge/           # UE4SS Lua mod: game hooks, IPC spool, board & status sync
  PukeySteam/            # Native x64 C++ DLL (steam_api64.dll v164: Lobby, Overlay, Valve SDR)
  diagnostics/           # Trace scripts & log collector (collect_logs.bat)
sidecar/
  src/PukeyLauncher/     # WinForms + WebView2 GUI, 1-click UE4SS installer, GitHubUpdater
  src/PukeySidecar.Core/ # Authoritative HostEngine, v0 protocol, T07 projections, transports
  src/PukeySidecar.Cli/  # CLI runner (--host, --guest, --steam, --live-bridge)
  src/PukeyRelay/        # Optional blind WebSocket relay for CLI/dev testing
  tests/                 # xUnit suites (turn model, lobby, reconnect, launcher, SHA-256)
```

### Build & Test

```powershell
# Build in-process Steam gateway DLL (requires MSVC x64)
powershell -ExecutionPolicy Bypass -File bridge/PukeySteam/build.ps1

# Run all unit & integration tests (.NET 8)
dotnet test sidecar/PukeySidecar.sln
```

Release archives (`PUKEY_Online_v*_release.zip` + `SHA256SUMS.txt`) are built automatically via [.github/workflows/release.yml](.github/workflows/release.yml) on `v*` tags.

</details>
