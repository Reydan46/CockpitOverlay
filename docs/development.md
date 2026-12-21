# Development Guide

Technical reference for the architecture, Cockpit Tools integration protocol, build/test pipeline, and release workflow of `CockpitOverlay`.

## Project Structure

- `Directory.Build.props` — single source of truth for `<VersionPrefix>` and deterministic build metadata (`IncludeSourceRevisionInInformationalVersion` embeds the short git commit SHA into `InformationalVersion`).
- `CockpitOverlay.csproj` / `CockpitOverlay.sln` — `.NET 9` (`net9.0-windows`, WPF, zero external NuGet dependencies) used as the on-demand UI helper embedded inside the Rust host binary.
- `app.manifest` — Windows 10/11 compatibility (`supportedOS` required for `WS_CHILD | WS_EX_LAYERED` inside `Shell_TrayWnd`), `PerMonitorV2` DPI awareness, and Common Controls v6.
- `Assets/app.ico` — multi-resolution application icon (16–256 px) embedded into both binaries and used in the system tray.
- `Native/Win32.cs` — P/Invoke wrappers for layered taskbar child windows, `Shell_TrayWnd`, DPI helpers, `WS_EX_NOACTIVATE`, dark title bar (`DwmSetWindowAttribute`), and scoped 1 ms multimedia timer (`winmm.dll` `timeBeginPeriod`/`timeEndPeriod`) for smooth 144 Hz+ scrolling.
- `Native/WinSqlite3.cs` — P/Invoke wrapper over Windows built-in `winsqlite3.dll` (read-only SQLite + `-wal` access without external dependencies).
- `Core/`:
  - `AppVersion.cs` — exposes `DisplayVersion` (`0.23.2`) and `FullInformationalVersion`.
  - `OverlayConfig.cs` — JSONC config reader/writer (`cockpit-overlay.json` next to the executable), parameter normalization (including `DashboardPreferences` with `quotaCalibrationSinceMs`, `popupOthersExpanded`, `piDataDir`, and `update*` settings), and Windows autostart management (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`). Must stay field-for-field compatible with `rust-host/src/config.rs`.
  - `ProtobufReader.cs` — zero-allocation `ref struct` Protocol Buffers reader over `ReadOnlySpan<byte>`.
  - `TokenUsageModels.cs` / `TokenUsageProviderRegistry.cs` / `TokenUsageScanner.cs` / `CodexTokenUsageScanner.cs` / `ClaudeTokenUsageScanner.cs` / `PiTokenUsageScanner.cs` — multi-provider `ITokenUsageProvider` scanners (`Antigravity`, `Codex`, `Claude`, and conditional `Pi` when installed):
    - **Antigravity**: reads `conversation_summaries.db` (including `conversation_parents`) and `conversations/*.db` across `~/.gemini/antigravity` (VS Code / IDE), `~/.gemini/antigravity-cli` (`agy`), and `~/.t3/userdata/providers/antigravity` with cross-fork `message_id` deduplication and cache schema v3 (`token-usage-cache.json`);
    - **Codex**: reads `state_*.sqlite` (`threads`, `thread_spawn_edges`) and `sessions|archived_sessions/**/*.jsonl` (`token_usage_record` / `token_count` deduplication and WSL path normalization) with incremental cache `token-usage-cache-codex.json`;
    - **Claude Code**: reads `~/.claude/projects/**/*.jsonl` and `subagents/agent-*.meta.json` (`message.id`/`requestId` deduplication, `thinking_tokens` separation, subagent linking) with incremental cache `token-usage-cache-claude.json`;
    - **Pi**: auto-detected via `~/.pi/agent` (`PI_CODING_AGENT_DIR` / `PI_CODING_AGENT_SESSION_DIR` / `piDataDir`) or `pi` on `PATH`; reads `sessions/**/*.jsonl` and `models.json` (`reasoning` separation, `responseId` deduplication, `usage.cost` / zero local-model pricing, E2E `durationMs` speed without diluting TTFT) with incremental cache `token-usage-cache-pi.json`.
  - `TokenPricing.cs` / `TokenUsageAggregator.cs` — date-aware official API cost estimation (including Gemini 4, Gemini 3.8 Flash, Claude 5.5, and OpenAI GPT-6 Astra/Sol/Terra/Luna & GPT-5.x families with 1.05M context windows for GPT-6 and GPT-5.4/5.4 Pro) and cache savings (`EstimateCostAndSavingsUsd`), per-model/workspace `CacheHitPercent`, multi-provider breakdowns (`ProviderUsageRow`, `ProviderMetricSlice`), heatmap slicing, and filtering.
  - `AntigravityQuotaCapacityCalibrator.cs` — read-only Antigravity quota capacity calibration in tokens (`Hydrogen` / `Neon` / `Carbon`) from `platform-quota-history-v1.sqlite`, `antigravity_accounts.sqlite`, and `account_usage_attribution.json` with multi-account tier/pool support, cross-account contamination filtering, manual reset (`dashboard.quotaCalibrationSinceMs`), and live `OverlaySnapshot` merging.
  - `ServerDiscovery.cs` / `CockpitProtocol.cs` / `CockpitWsClient.cs` — Cockpit Tools discovery (`server.json` plus `ResolveDataDirectory`, working even when Cockpit Tools is closed) and persistent WebSocket client (`ws://127.0.0.1:<ws_port>`).
  - `QuotaExtractor.cs` / `ResetTimeFormatter.cs` / `QuotaModels.cs` / `QuotaMonitorService.cs` — `5h` and `Week` quota extraction, countdown formatting, and account switching.
- `rust-host/` — native single-file Windows host (`cockpit-overlay-host.exe` packaged as `CockpitOverlay.exe` with the WPF UI helper embedded via `build.rs` / `COCKPIT_EMBED_UI_EXE`):
  - `src/main.rs` — single-instance mutex/wake event, Win32 message loop, IPC bridge lifecycle, CLI flags (`--version`, `--check`, `--probe-providers`, `--check-update`, `--wait-pid`), and self-update swap coordination;
  - `src/config.rs` — JSONC config (`strip_jsonc` with UTF-8 BOM handling), validation, and registry autostart helpers;
  - `src/d2d_renderer.rs` — Direct2D/DirectWrite software renderer for taskbar widgets, popups, and vector provider icons (`Antigravity`, `Codex`, `Claude`);
  - `src/taskbar_widget.rs` / `src/taskbar_discovery.rs` — multi-monitor `WS_CHILD` non-activating taskbar widget with 1–3 provider sections, `Context bar`, dragging, and `explorer.exe` restart recovery;
  - `src/quota_popup.rs` — native Direct2D hover popup with collapsible `Other accounts` list and guarded two-step account switching;
  - `src/quick_menu.rs` — native Direct2D/Acrylic stay-open right-click Quick Menu with a `Track | Bar` provider matrix, `Pin` / `Fixed` / `Center` widget controls, multi-display chips, live update status/progress bar, and `Settings…` / `Exit` actions;
  - `src/ws_monitor.rs` — WebSocket quota monitor for **Cockpit Tools** with runtime pause/resume via `antigravityEnabled`;
  - `src/cli_providers.rs` — background monitors for **Codex** (`codex app-server` JSON-RPC) and **Claude** (`claude auth status` + stdio `control_request` without model token consumption), plus `--probe-providers`;
  - `src/tray_icon.rs` — native Win32 system tray icon and dynamic tooltip (`Shell_NotifyIconW`, left-click toggles `QuotaPopup`, right-click opens `QuickMenu`);
  - `src/updater.rs` — native HTTPS auto-updater over WinHTTP (`WINHTTP_OPTION_REDIRECT_POLICY_DISALLOW_HTTPS_TO_HTTP`, `ETag`/`304 Not Modified`, GitHub Releases & Forgejo/Gitea API support), Windows CNG (`bcrypt.dll`) SHA-256 verification against `SHA256SUMS.txt`, `--version` smoke check before swap, atomic `MoveFileExW` rename-swap with rollback, `--wait-pid` handoff, and `--check-update`;
  - `src/ipc.rs` / `src/ipc_server.rs` — Named Pipe JSON IPC between the Rust host and on-demand WPF UI processes (`--ui-host --mode popup|dashboard|appearance`, including `autostartEnabled` / `set_autostart`).
- `UI/` — on-demand WPF windows (`TokenUsageWindow`, `WidgetAppearanceWindow` 4-tab **Settings** window with `Widget`, `Layout`, `Glass`, `App`, `QuotaPopupWindow`, `UiHostController`).
- `tests/CockpitOverlay.Tests/` — standalone console unit test runner (zero external test framework packages).

## Cockpit Tools Protocol

1. **Account list** (`snake_case`):
   - Request: `{"type":"request.get_accounts","payload":{"request_id":"..."}}`
   - Response: `response.accounts` (`current_account_id`, `accounts[]` with `id`, `email`, `name`, `is_current`, `disabled`, `last_used`, `subscription_tier`).
2. **Automation API v1** (`camelCase` + `auth_token` from `server.json`):
   - Quota request: `{"type":"request.automation","payload":{"version":1,"requestId":"...","authToken":"...","command":{"operation":"quota","platform":"antigravity","accountId":"...","refresh":false}}}`
   - Account switch: `{"type":"request.automation","payload":{"version":1,"requestId":"...","authToken":"...","command":{"operation":"switch","platform":"antigravity_ide","accountId":"..."}}}` (automatically falls back to `"platform": "antigravity"` on `APP_PATH_NOT_FOUND` and caches the fallback for the current session).
   - On `unauthorized`, the client reconnects and re-reads `server.json`.
3. **Push events**: `event.ready`, `event.data_changed`, `event.account_switched`.

## Quota Extraction & Sorting

- **Exclusions**: `3p-*`, `3p:*`, `claude*`, `gpt-*`, and legacy `argon:5h`, `argon:weekly`, `gemini-argon-*-5h/-weekly` are ignored.
- **Primary windows**:
  - `5h`: prefers `gemini-5h` / `gemini:5h`, then any non-excluded `*-5h` / `*:5h` bucket; falls back to minimum `percentage` and nearest `reset_time` across `gemini*` models (excluding `carbon`).
  - `Week`: prefers `gemini-weekly` / `gemini:weekly`, then any non-excluded non-`carbon` `*-weekly` / `*:weekly` bucket.
- **Other accounts sort order (`SortOtherAccounts`)**:
  1. Active/available above disabled (`Disabled || IsForbidden`);
  2. Accounts with known `Weekly.ResetAt` above unknown;
  3. Ascending `Weekly.ResetAt` (soonest reset first);
  4. Tie-breakers: `FiveHour.ResetAt`, descending `Weekly.Percentage`, `Email`.

## Versioning, Build, Tests & Releases

The single version source is `<VersionPrefix>` in `Directory.Build.props` following SemVer (`feat` → `minor`, `fix/perf/refactor` → `patch`, `BREAKING CHANGE` → `major`).

```powershell
# Build .NET solution
dotnet build CockpitOverlay.sln

# Run .NET unit tests
dotnet run --project tests/CockpitOverlay.Tests/CockpitOverlay.Tests.csproj

# Run Rust unit tests
cargo test --manifest-path rust-host/Cargo.toml

# Probe local Codex & Claude CLI providers without GUI
.\rust-host\target\debug\cockpit-overlay-host.exe --probe-providers

# Check for remote updates from CLI
.\rust-host\target\debug\cockpit-overlay-host.exe --check-update

# Package release (runs all .NET & Rust tests + builds single-file exe, zip, .sha256, and SHA256SUMS.txt in publish\)
powershell -ExecutionPolicy Bypass -File publish.ps1

# Package and hot-deploy to the running/installed copy outside publish\
powershell -ExecutionPolicy Bypass -File publish.ps1 -Deploy

# Specify target folder on first deploy if not running and not in autostart (cached in .deploy-target)
powershell -ExecutionPolicy Bypass -File publish.ps1 -Deploy -DeployDir "C:\Tools\CockpitOverlay"

# Bump version (patch | minor | major | auto from git log), package, and deploy
powershell -ExecutionPolicy Bypass -File publish.ps1 -Bump patch -Deploy
```

### GitHub Actions Release Workflow

Pushing a tag `vX.Y.Z` matching `<VersionPrefix>` in `Directory.Build.props` (or manually triggering `.github/workflows/release.yml`) builds on `windows-latest` with `COCKPIT_UPDATE_REPO=${{ github.repository }}`, runs both `.NET` and Rust test suites via `publish.ps1`, executes `--version` and `--check` smoke checks, and attaches `CockpitOverlay.exe`, `CockpitOverlay-vX.Y.Z-win-x64.zip`, `.sha256`, and `SHA256SUMS.txt` to the GitHub Release.

### VS Code Setup

- **Run without C# extensions**: `Ctrl+F5` / `F5` — `CockpitOverlay (Run)` profile in `.vscode/launch.json`.
- **Debug with breakpoints**: `CockpitOverlay (Debug, C#)` (requires `ms-dotnettools.csharp`).
- **Tasks (`Terminal → Run Task...`)**: `build` (`Ctrl+Shift+B`), `run`, `test`, `publish`, `publish-deploy`, `release-patch-deploy`, `release-minor-deploy`.
