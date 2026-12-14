<div align="center">

<img src="docs/images/banner.png" alt="PUKEY Online — Multiplayer Mod for Drunken Goddess Reflux" width="100%" />

<br />

# 🍸 PUKEY Online

<p>
  🌐 <a href="README.md">Русский</a> &nbsp;|&nbsp; <b>English</b>
</p>

**Online multiplayer mod & launcher for _Drunken Goddess Reflux_ (_PUKEY GODDESS SHOT TRICK_)**

Play 1v1 online with a friend directly inside the original game — over **Steam** (no port forwarding or VPN required) or **LAN**.

<p>
  <a href="https://github.com/iamshiro/pukey-online-mod/releases/latest">
    <img src="https://img.shields.io/github/v/release/iamshiro/pukey-online-mod?style=for-the-badge&color=FF2E88&label=Release" alt="Latest Release" />
  </a>
  <a href="https://github.com/iamshiro/pukey-online-mod/releases">
    <img src="https://img.shields.io/github/downloads/iamshiro/pukey-online-mod/total?style=for-the-badge&color=38BDF8&label=Downloads" alt="Downloads" />
  </a>
  <img src="https://img.shields.io/badge/Platform-Windows%20x64-1E1B2E?style=for-the-badge&logo=windows&logoColor=FF77B4" alt="Windows x64" />
  <img src="https://img.shields.io/badge/Status-Early%20Access%20%2F%20Beta-F59E0B?style=for-the-badge" alt="Early Access" />
</p>

<p>
  <a href="#-quick-installation">Installation</a> •
  <a href="#-how-it-works-mirror-pvp">How It Works</a> •
  <a href="#-how-to-play-with-a-friend">How to Play</a> •
  <a href="#-in-game-hotkeys">Hotkeys</a> •
  <a href="#-development-status--roadmap">Roadmap</a> •
  <a href="#-troubleshooting-faq">FAQ</a> •
  <a href="#-building-from-source">Build from Source</a>
</p>

</div>

---

> [!WARNING]
> **Early Access / Beta — This mod is under active development!**
>
> **PUKEY Online** is continuously being improved and updated. Right now, many mechanics, edge-case trick/perk combinations, rematches, and network scenarios **are not yet fully tested in real matches**.
>
> Desyncs, bugs, or unexpected card interactions may occur. If you run into an issue, please open a [GitHub Issue](https://github.com/iamshiro/pukey-online-mod/issues) and attach the log from the launcher's **Console** tab (click **Copy Log**). Your reports directly help make the mod more stable!

---

## 🪞 How It Works: "Mirror PvP"

In vanilla **Drunken Goddess Reflux**, you sit at the bar across from an AI bartender. **PUKEY Online** turns that single-player match into a fair 1v1 online duel:

- Both players run their own copy of the game and **play as themselves** with the standard camera.
- **The bartender across the table mirrors your friend's real-time decisions.**
- The 3-glass table (`0`, `1`, `2` from left to right) is synced from the Host, so both players share the exact same drink layout.
- **Secrets stay private:** each player has an isolated hand, and using a private **Check** on an unopened glass reveals the drink only to the player who used it.

<div align="center">
  <img src="docs/images/mirror-pvp.png" alt="How Mirror PvP works in PUKEY Online" width="100%" />
</div>

### Supported PvP Mechanics

| Mechanic | How it works in PvP | Status |
|---|---|---|
| **Glass Selection (`0 / 1 / 2`)** | Turn-based selection with duplicate-action protection and identical table layout on both PCs | ✅ Working |
| **Private "Check"** | Owner sees the unopened glass content; opponent only sees that a Check was used. Knowledge clears on Shuffle | 🧪 Testing |
| **"Two Hands"** | Grants the owner a second glass pick in the same turn (as long as a valid slot remains) | 🧪 Testing |
| **"Demon Liver" Perk** | Increases `AlcoholMax` only for the perk owner on both screens | 🧪 Testing |
| **"Trick Tax" Global Rule** | Activated once per match by the Host and triggered cleanly without double-charging the Guest | 🧪 Testing |
| **Match End & Simultaneous Bust** | Host evaluates both players' bust state simultaneously — supports Player A win, Player B win, and **Draw** | 🧪 Testing |
| **Disconnect Recovery** | Automatically pauses the match on disconnect with `seq`-based reconnect or safe leave | 🧪 Testing |

> [!NOTE]
> Being **Host (Player A)** is strictly a technical authority role and **gives zero gameplay advantage** — starting alcohol limits are automatically equalized so story progression on different PCs doesn't affect balance.

---

## 🖥️ Launcher Preview

Everything — UE4SS installation, mod updates, role selection, and connecting to your friend — is handled by the included **`PUKEY Online.exe`** launcher.

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/images/launcher-lobby.png" alt="PUKEY Online Launcher — Lobby" />
      <br />
      <sub><b>Main Lobby</b> — Role picker, step-by-step flow, player statuses &amp; match outcome</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/images/launcher-settings.png" alt="PUKEY Online Launcher — Settings" />
      <br />
      <sub><b>Settings</b> — Auto-detect game folder, 1-click UE4SS install, network mode &amp; GitHub updates</sub>
    </td>
  </tr>
</table>

---

## 📋 Requirements

- **OS:** Windows 10 / Windows 11 (64-bit)
- **Game:** Installed copy of *Drunken Goddess Reflux* (*PUKEY GODDESS SHOT TRICK*) — **Steam mode** requires a Steam copy on both PCs
- **Runtime:** Microsoft Edge WebView2 Runtime (pre-installed on Windows 10/11)
- **UE4SS:** Downloaded and configured **automatically** from inside the launcher

---

## ⚡ Quick Installation

Setup takes about two minutes and requires no manual file editing:

### Step 1. Download the Launcher
1. Go to the **[Latest Release](https://github.com/iamshiro/pukey-online-mod/releases/latest)** page.
2. Download **`PUKEY_Online_vX.Y.Z_release.zip`**.
3. Extract the archive into **its own standalone folder** (for example, `C:\Games\PUKEY Online\`).
   > Do not extract the launcher directly into the game directory — the launcher automatically installs and updates the mod files inside your game folder.

### Step 2. Detect Game & Install UE4SS
1. Run **`PUKEY Online.exe`** (click **`RU`** in the top bar to switch the launcher UI to **`EN`**).
2. Open the **⚙ Settings** tab.
3. Verify that the **Game Folder** shows a green status.
   - If your game is in a custom location, click **Auto-Detect** (`Найти авто`) or pick the root `PUKEY_GODDESS_SHOT_TRICK` folder manually via **Browse** (`Обзор...`).
4. If UE4SS is not installed yet, click **⬇ Install UE4SS** (`Установить UE4SS`).
   - The launcher automatically downloads a compatible UE4SS build, extracts it into `PUKEY_GODDESS_SHOT_TRICK\Binaries\Win64\`, and **disables UE4SS debug console popups** (`UE4SS-settings.ini`).
5. Click **✓ Save** (`Сохранить`).

### Automatic Updates 🔄
Every time you launch `PUKEY Online.exe`, it checks this repository for new releases. When an update is available, an **⬆ Update** button appears in the top bar — clicking it downloads the latest build and restarts the launcher automatically.

---

## 🎮 How to Play with a Friend

Make sure **both players are running the same version** of PUKEY Online.

### Option 1 · Steam Invite (Recommended) 🌟
Powered by **Valve SDR (Steam Datagram Relay)** — **no port forwarding, no IP sharing, and no VPN / Hamachi / Radmin needed.**

1. **Both players** open `PUKEY Online.exe` and make sure the connection mode is set to **Steam**.
2. **Host (Player A)** selects **👑 Host** and clicks **▶ Start Host & Update Mod**.
3. **Guest (Player B)** selects **🥃 Guest** and clicks **▶ Start Guest & Update Mod**.
4. **Both players** click **▷ Launch Game** (or launch via Steam) and enter a match table.
5. **Host** clicks **✦ Invite via Steam** in the launcher (or presses **`F5`** in-game) to open the Steam Overlay and invite their friend.
6. **Guest** accepts the Steam invite.
7. Once both players show as online in the room panel, **both click ✓ Ready**.
8. Enjoy your match — the bartender across from you now mirrors your friend's choices!

---

### Option 2 · LAN / Direct TCP 🏠
Great for playing on the same local network or over a virtual LAN (Radmin VPN / ZeroTier / Tailscale).

1. In **⚙ Settings**, both players select **LAN / Direct TCP** and click **Save**.
2. **Host** clicks **🛡 Firewall** once on the main screen (to allow TCP ports `7777` & `7778` in Windows Firewall), copies their **Host IP** and **Room Code**, and clicks **▶ Start Host**.
3. **Guest** enters the Host's **IP** and **Room Code**, then clicks **▶ Start Guest**.
4. Both players launch the game and click **✓ Ready**.

<details>
<summary><b>🌐 Advanced Mode: WebSocket Relay (CLI)</b></summary>

If Steam is unavailable and direct LAN isn't possible, the repository includes a lightweight `.NET 8` WebSocket relay server (`PukeyRelay`). It forwards protocol frames blindly between two PCs over standard outbound WebSockets (`ws://` / `wss://`) without inspecting match secrets:

```powershell
# On the relay server
dotnet run --project sidecar/src/PukeyRelay -- --port 8080 --bind 0.0.0.0

# PC 1 (Host)
dotnet run --project sidecar/src/PukeySidecar.Cli -- --host --lobby --relay ws://<relay-host>:8080 --room ABC123 --clear-spool

# PC 2 (Guest)
dotnet run --project sidecar/src/PukeySidecar.Cli -- --guest --lobby --relay ws://<relay-host>:8080 --room ABC123 --clear-spool
```

</details>

---

## ⌨️ In-Game Hotkeys

| Key | Action |
|---|---|
| **`F5`** | Create a Steam Lobby and open the Steam Overlay "Invite Friends" dialog |
| **`F6`** | Manually enable the `PukeyBridge` multiplayer hook |
| **`F8`** | **Emergency disable** — immediately releases the bridge and restores vanilla AI (prevents soft-locks!) |

---

## 🧩 Architecture Overview

PUKEY Online is built from four lightweight components that keep the original game files untouched:

```mermaid
flowchart LR
    subgraph PC1["👑 PC 1 · Host (Player A)"]
        G1["🎮 Game + UE4SS<br/>PukeyBridge (Lua) + pukey_steam.dll"]
        S1["⚙️ PukeySidecar<br/>Match Authority + Launcher UI"]
        G1 <-->|"Atomic JSON IPC"| S1
    end

    subgraph PC2["🥃 PC 2 · Guest (Player B)"]
        S2["⚙️ PukeySidecar<br/>Match Client + Launcher UI"]
        G2["🎮 Game + UE4SS<br/>PukeyBridge (Lua) + pukey_steam.dll"]
        S2 <-->|"Atomic JSON IPC"| G2
    end

    S1 <==>|"Steam SDR (Valve) / LAN TCP / Relay"| S2
```

- **`PukeyLauncher` (`PUKEY Online.exe`)** — WebView2 desktop app (.NET 8) handling game detection, UE4SS installation, mod updates, lobby controls, and logs.
- **`PukeySidecar`** — Authoritative match engine (.NET 8) validating turns, isolating hands/secrets, syncing board state, and managing reconnects.
- **`PukeyBridge` (`main.lua`)** — UE4SS Lua script that cleanly intercepts bartender glass selection and executes confirmed choices on the game thread.
- **`pukey_steam.dll`** — Lightweight in-process Steamworks gateway for Steam Lobbies, Overlay invites, and Valve SDR packet transport.

---

## 🗺️ Development Status & Roadmap

This project is actively evolving. Here is an honest look at what is already built and what is coming next:

- [x] Neon desktop launcher with step-by-step flow and 1-click GitHub auto-updates
- [x] Automatic UE4SS installation & debug console suppression
- [x] **Steam (Invite Friends + Valve SDR)** and **LAN / Direct TCP** networking
- [x] Core Mirror PvP: synchronized glass layouts, turn-based selection, duplicate-action guard
- [x] Initial support for **Check**, **Two Hands**, **Demon Liver**, **Trick Tax**, and simultaneous bust detection
- [x] Disconnect pause & `seq`-based match recovery
- [ ] **Full live two-PC playtesting** across long matches and all edge cases
- [ ] **Seamless rematches** between games with clean state reset
- [x] Built-in launcher UI language switcher (**RU / EN**)
- [ ] **Expanded PvP card, perk, and global rule pool**
- [ ] **Public room browser** (long-term goal)

---

## ❓ Troubleshooting (FAQ)

<details>
<summary><b>Steam Overlay won't open or my friend can't accept the invite</b></summary>

1. Make sure **both players** have Steam running and **Enable the Steam Overlay while in-game** turned on (*Steam → Settings → In Game*).
2. Launch the game **after** clicking **Start Host / Guest** in the launcher so the latest `pukey_steam.dll` is copied into `ue4ss\Mods\PukeyBridge\Scripts\`.
3. Try pressing **`F5`** directly in-game to manually create the lobby and open the invite overlay.
4. If Steam networking still acts up, switch to **⚙ Settings → LAN / Direct TCP** (works over local Wi-Fi or Radmin VPN / ZeroTier).

</details>

<details>
<summary><b>Windows SmartScreen or antivirus flags <code>PUKEY Online.exe</code></b></summary>

Release binaries are currently unsigned, so Windows SmartScreen may show a warning on first launch. Click **More info → Run anyway**. The entire source code for the launcher, sidecar, Lua bridge, and Steam DLL is open in this repository — feel free to inspect it or build from source.

</details>

<details>
<summary><b>UE4SS debug console windows pop up when launching the game</b></summary>

Open **⚙ Settings** in the launcher, uncheck **Show UE4SS debug windows**, and click **Update mod files**. The launcher automatically sets `ConsoleEnabled = 0`, `GuiConsoleEnabled = 0`, and `GuiConsoleVisible = 0` in `UE4SS-settings.ini`.

</details>

<details>
<summary><b>The match froze on the bartender's turn or the connection dropped</b></summary>

- On disconnect, the launcher displays a **PAUSE** banner — the Guest can click **Reconnect**, or either player can **Safely Leave**.
- At any time in-game, press **`F8`** to immediately disable the bridge and return control to vanilla AI so your game never stays stuck.

</details>

<details>
<summary><b>How do I report a bug?</b></summary>

1. Open the **`>_ Console`** tab in the launcher and click **Copy Log**.
2. Open a new ticket in [GitHub Issues](https://github.com/iamshiro/pukey-online-mod/issues).
3. Include your mod version (e.g., `v0.1.0`), connection mode (`Steam` or `LAN`), what happened, and paste your copied log.

</details>

---

## 🛠️ Building from Source

Want to build the mod yourself or contribute?

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- **Visual Studio 2022 / Build Tools (MSVC x64)** — required to compile `pukey_steam.dll`

### Build Commands

```powershell
# 1. Build and run Sidecar unit & integration tests (.NET 8)
dotnet test sidecar/PukeySidecar.sln

# 2. Publish the Launcher (Windows x64)
dotnet publish sidecar/src/PukeyLauncher/PukeyLauncher.csproj -c Release -r win-x64 --self-contained false

# 3. Build the native Steam gateway (pukey_steam.dll, x64)
powershell -ExecutionPolicy Bypass -File bridge/PukeySteam/build.ps1 -CopyToGame
```

### Repository Layout

```text
├── bridge/
│   ├── PukeyBridge/Scripts/main.lua   # In-game UE4SS Lua bridge
│   └── PukeySteam/                    # Native C++ Steamworks gateway (pukey_steam.dll)
├── sidecar/
│   ├── src/PukeyLauncher/             # Desktop launcher (WinForms + WebView2)
│   ├── src/PukeySidecar.Core/         # Match engine, v0 protocol, projections, transports
│   ├── src/PukeySidecar.Cli/          # CLI Host / Guest runner
│   ├── src/PukeyRelay/                # WebSocket Relay server
│   └── tests/PukeySidecar.Tests/      # Automated protocol & scenario tests
└── docs/images/                       # README banners, infographics & screenshots
```

---

<div align="center">

Made with 💜 for **Drunken Goddess Reflux** fans

If you enjoy the project, leave a ⭐ on the repo and share it with your friends!

</div>
