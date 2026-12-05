# HZ Lua Manager

**Current Version:** `v3.2.1` | Desktop Client for Windows (`.NET 9` WPF)

HZ Lua Manager is a Windows desktop utility for managing Steam game manifests, bypasses, multiplayer online fixes, mods, trainers, local backups, and Bring-Your-Own-Copy (BYOC) game recompilations from a single dark-themed workspace.

---

## Key Features

- **Home Dashboard & Discovery**
  Browse a featured game spotlight carousel alongside dedicated **Recently Updated**, **Recent Online Fixes**, and **Recent Game Bypasses** shelves so new releases and patches stand out right on startup.
- **HZ Manifest Catalog & Game Requests**
  Search and filter game manifests, inspect full-bleed showcase details with media galleries, DLC entries, and similar titles, or submit game requests when a title is missing.
- **Automatic FLiNG Trainer Detection**
  Supported game detail pages automatically detect available FLiNG Trainers so you can download the trainer directly from the app without hunting across external sites.
- **Online Fix & Game Bypass Catalogs**
  Filter bypass packages by provider/DRM (Ubisoft, EA, Rockstar, Denuvo, Others), check fix compatibility notes, and apply recommended Steam launch options automatically.
- **Game Library, Launch Options & Local Backups**
  Detect installed Steam games, customize launch executables/arguments, and create or restore local game backups directly from the library toolbar.
- **Built-In Mod Manager (Thunderstore & NexusMods)**
  Install, enable/disable, and update mods directly for installed Steam games with one-click Thunderstore installs (including automatic BepInEx and dependency setup) plus NexusMods browsing with archive and API Key support.
- **HZ Recomp Workspace** *(active device token required)*
  Switch into the integrated **HZ Recomp** mode from the top header to discover community game recompilations, monitor live downloads, launch installed builds, manage save files and screenshots, track upcoming projects, and request new recompilations.
- **Themes, Updater & Community Chat**
  Customize the UI across 13 dark color themes (including `Dark Cyan` and soft dark pastel accents), verify app updates straight from [GitHub Releases](https://github.com/zephiel-hz/ST-Game-Remover/releases), and chat in real time with reaction and mention notifications.

---

## Requirements

- **OS:** Windows 10 / Windows 11 (x64)
- **Runtime / SDK (for building):** [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) (`net9.0-windows`)
- **WebView2:** Microsoft Edge WebView2 Runtime (used for integrated mod browser views)

---

## Build & Run from Source

```powershell
# Clone the repository
git clone https://github.com/zephiel-hz/ST-Game-Remover.git
cd "ST-Game-Remover"

# Build the desktop client
dotnet build SteamPluginManager.csproj -c Release

# Run the application
dotnet run --project SteamPluginManager.csproj
```

Run unit tests:

```powershell
dotnet test Tests/SteamPluginManager.Tests/SteamPluginManager.Tests.csproj
```

---

## Service Configuration

Public client connection settings are stored in `Config/service-config.public.json` and copied automatically into build outputs. Privileged keys and webhook URLs must remain server-side in Supabase Edge Function secrets — see [Config/README_SERVICE_CONFIG.md](Config/README_SERVICE_CONFIG.md) for details.

---

## Notice & Bring Your Own Copy (BYOC)

- **HZ Recomp does not bundle, host, or distribute commercial game ROMs or game files.** You must supply your own legitimately owned copy of a game.
- Release distribution packages include `CHANGELOG.md` alongside `SGR.exe` so the in-app **Release Notes & Changelog** viewer stays up to date offline.

---

## Changelog

See [CHANGELOG.md](CHANGELOG.md) or browse published builds on [GitHub Releases](https://github.com/zephiel-hz/ST-Game-Remover/releases).
