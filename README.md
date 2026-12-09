<div align="center">

# CockpitOverlay

**A lightweight Windows 10/11 taskbar overlay for monitoring Antigravity, Codex, and Claude quotas and token usage.**

[![Release](https://img.shields.io/github/v/release/ZarenOFF/CockpitOverlay?style=flat-square&color=6366f1)](https://github.com/ZarenOFF/CockpitOverlay/releases/latest)
[![Build](https://img.shields.io/github/actions/workflow/status/ZarenOFF/CockpitOverlay/release.yml?branch=main&style=flat-square)](https://github.com/ZarenOFF/CockpitOverlay/actions/workflows/release.yml)
[![Platform](https://img.shields.io/badge/Windows-10%2F11%20x64-0078D4?style=flat-square)](#quick-start)
[![Stack](https://img.shields.io/badge/.NET%209%20%2B%20Rust-1f2937?style=flat-square)](#development)

[Download](#quick-start) · [Features](#features) · [Controls](#controls) · [Configuration](#configuration) · [Development](#development)

</div>

---

## Features

- **Taskbar widget** — displays 1 to 3 provider quota sections (`Antigravity`, `Codex`, `Claude`) in `Classic` or `Bars` style with an active session context bar, multi-monitor support, and automatic Windows light/dark theme & DPI adaptation.
- **Hover quota popup** — shows the active account, current session context fill, and a collapsible account switcher with two-step confirmation without stealing focus.
- **Token usage dashboard** — local read-only analytics across `Antigravity` (IDE / CLI / T3 Code, with `message_id` deduplication across forked conversations), `Codex`, `Claude Code`, and conditionally **Pi** (shown automatically when `~/.pi/agent` or `pi` is installed on the machine) with KPIs, cache-hit rate, generation speed, date-aware official API cost estimates, activity heatmap, session/model/workspace tables, and a **Quota capacity** calibration card on the `Antigravity` tab (`Hydrogen / Neon / Carbon`, `Active | Pool`, and manual calibration reset).
- **Auto-updates** — checks GitHub Releases every 2 hours in the background, verifies `SHA-256` against `SHA256SUMS.txt`, and atomically swaps the single-file `.exe` without touching your config (live status & check/install in the right-click Quick Menu; `Auto`, `Notify`, or `Manual` mode in **Settings → App**).

## Quick Start

**Requirements:** Windows 10/11 (x64) and [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0). **Cockpit Tools** is required for Antigravity quotas; **Codex** and **Claude** quotas are auto-detected when their CLIs are installed.

1. Download `CockpitOverlay.exe` from the [latest release](https://github.com/ZarenOFF/CockpitOverlay/releases/latest).
2. Place it in a persistent folder (e.g. `C:\Tools\CockpitOverlay\`) and launch it — `cockpit-overlay.json` will be created alongside the executable.
3. Optionally enable **Start with Windows** under **Settings → App** (opened from the right-click Quick Menu).

## Controls

| Action | Result |
| --- | --- |
| **Hover** widget / **Left-click** tray icon | Open quota popup |
| **Left-click** widget | Open token usage dashboard |
| **Drag** widget | Reposition along the taskbar |
| **Right-click** widget or tray icon | Open the stay-open Quick Menu (toggle providers, taskbar widget, `Pin`/`Fixed`/`Center`, displays, live update check/install, or open **Settings…**) |

## Configuration

Most options can be changed directly via the right-click Quick Menu or **Settings…** window (`Widget`, `Layout`, `Glass`, `App`). Manual overrides live in `cockpit-overlay.json` (JSONC supported: `//` comments and trailing commas).

<details>
<summary>Example cockpit-overlay.json</summary>

```jsonc
{
  "widgetEnabled": true,
  "widgetStyle": "classic",          // "classic" | "bars"
  "widgetDisplays": null,            // null = primary monitor, or ["\\\\.\\DISPLAY1", ...]
  "widgetPinned": false,
  "widgetFixedPosition": false,
  "colorLevels": true,
  "contextBar": true,
  "pollIntervalSeconds": 30,

  // Provider tracking & taskbar visibility
  "antigravityEnabled": true,
  "codexEnabled": true,
  "claudeEnabled": true,
  "widgetAntigravityEnabled": true,
  "widgetCodexEnabled": true,
  "widgetClaudeEnabled": true,

  // Auto-updater
  "updateMode": "auto",              // "auto" | "notify" | "off"
  "updateCheckIntervalMinutes": 120, // 15..1440 (default: 2 hours)
  "updateRepo": null                 // null = compiled default, or "owner/repo" / https:// URL (GitHub / Forgejo)
}
```

</details>

## Development

```powershell
dotnet build CockpitOverlay.sln
powershell -ExecutionPolicy Bypass -File publish.ps1 -Deploy
```

Architecture, Cockpit Tools protocol, test suite, and release workflow details are documented in [docs/development.md](docs/development.md).
