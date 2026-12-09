# Служебная документация (Development)

Документация по архитектуре, протоколу интеграции с **Cockpit Tools**, сборке, тестированию и настройке VS Code для `CockpitOverlay`.

## Структура проекта

- `Directory.Build.props` — единый источник версии (`<VersionPrefix>`) и метаданных сборки (`Deterministic`, `IncludeSourceRevisionInInformationalVersion` — вшивает короткий git-хэш в `InformationalVersion`).
- `CockpitOverlay.csproj` / `CockpitOverlay.sln` — решение `.NET 9` (`net9.0-windows`, WPF + WinForms `NotifyIcon`, без внешних NuGet-зависимостей).
- `AGENTS.md` — проектные правила разработки, автоматического SemVer-версионирования, тестирования и деплоя.
- `app.manifest` — манифест с поддержкой Windows 10/11 (`supportedOS`, нужно для `WS_CHILD | WS_EX_LAYERED` в `Shell_TrayWnd`), `PerMonitorV2` DPI и Common Controls v6.
- `Assets/app.ico` — общая многоразмерная иконка приложения (16–256 px), встраивается в EXE (`ApplicationIcon`) и используется в трее.
- `Native/Win32.cs` — P/Invoke-обёртки для layered-окна панели задач, `Shell_TrayWnd`, `TrayNotifyWnd`, перетаскивания, DPI, `WS_EX_NOACTIVATE`, тёмного заголовка окна (`DwmSetWindowAttribute`) и scoped 1 мс таймера (`winmm.dll` `timeBeginPeriod`/`timeEndPeriod`) для плавного скролла на высокой частоте обновления.
- `Native/WinSqlite3.cs` — P/Invoke-обёртка над системной `winsqlite3.dll` Windows 10/11 (чтение SQLite + `-wal` в режиме `SQLITE_OPEN_READONLY` без внешних NuGet-зависимостей).
- `Core/`:
  - `AppVersion.cs` — чтение версии сборки (`DisplayVersion` вида `0.2.0` для трея/UI и `FullInformationalVersion` с git-ревизией).
  - `OverlayConfig.cs` — чтение/запись `cockpit-overlay.json` (из `AppContext.BaseDirectory`), нормализация параметров (включая `DashboardPreferences` для полного сохранения состояния окна статистики токенов и `popupOthersExpanded` для запоминания раскрытия списка остальных аккаунтов в попапе), управление автозапуском в `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` с проверкой совпадения пути (`MatchesAutostartValue`).
  - `ProtobufReader.cs` — потоковый `ref struct`-парсер бинарного формата Protocol Buffers поверх `ReadOnlySpan<byte>` без лишних аллокаций.
  - `TokenUsageModels.cs` / `TokenUsageProviderRegistry.cs` / `TokenUsageScanner.cs` / `CodexTokenUsageScanner.cs` / `ClaudeTokenUsageScanner.cs` — мультипровайдерный реестр `ITokenUsageProvider` (`Antigravity`, `Codex`, `Claude` в статусе `Ready`):
    - **Antigravity**: чтение `conversation_summaries.db` и `conversations/*.db` одновременно из `~/.gemini/antigravity` (VS Code / IDE), `~/.gemini/antigravity-cli` (`agy`) и `~/.t3/userdata/providers/antigravity`, параллельный разбор SQLite при промахе кэша (`token-usage-cache.json`);
    - **Codex**: чтение индекса `state_*.sqlite` (`threads`, `thread_spawn_edges`) и `sessions|archived_sessions/**/*.jsonl` (`token_usage_record` с приоритетом и дедупликацией `response_id`, фолбэк `token_count` с дедупликацией дублей и вычитанием инклюзивных `cached_input_tokens`/`reasoning_output_tokens`, нормализация WSL `/mnt/<drive>` и `\\?\`), инкрементальный кэш `token-usage-cache-codex.json`;
    - **Claude Code**: чтение `~/.claude/projects/**/*.jsonl` и `subagents/agent-*.meta.json` с дедупликацией `message.id`/`requestId`, отделением `thinking_tokens` от `output_tokens` и привязкой субагентов, инкрементальный кэш `token-usage-cache-claude.json`.
  - `TokenPricing.cs` / `TokenUsageAggregator.cs` — расчёт эквивалентной стоимости по тарифам API и экономии кэша (`EstimateCostAndSavingsUsd`), `CacheHitPercent` по моделям и папкам, мультипровайдерные разбивки (`ProviderUsageRow`, `ProviderMetricSlice`, `OrderProviderSlicesDescending`, `DominantProvider` по дням хитмапы и разрезы провайдеров для бакетов графика и папок), форматирование T3 `worktrees` (`FormatWorkspaceDisplay`), срез хитмапы (`SliceHeatmap`), фильтрация по провайдеру/периоду/источнику/модели/папке/поиску и построение дневных/часовых серий для графика.
  - `ServerDiscovery.cs` — поиск `server.json` по правилам `cockpit-core/src/modules/data_paths.rs`:
    1. `cockpitDataDir` из конфига;
    2. переменная окружения `COCKPIT_TOOLS_DATA_DIR`;
    3. `%USERPROFILE%\.cockpit_tools-data-root.json`;
    4. `%USERPROFILE%\.cockpit_tools\server.json` и legacy `%USERPROFILE%\.antigravity_cockpit\server.json` (если найдены оба — выбирается экземпляр с большим `started_at`, затем более свежим `LastWriteTimeUtc`).
  - `CockpitProtocol.cs` — сериализация и парсинг WebSocket-сообщений Cockpit Tools (`request.get_accounts`, `request.automation`, `ping`/`pong`, push-события).
  - `CockpitWsClient.cs` — постоянный клиент `ClientWebSocket` на `ws://127.0.0.1:<ws_port>` с корреляцией `request_id`/`requestId`, `ping` каждые 30 с и экспоненциальным бэкоффом переподключения (`3s -> 5s -> 10s -> 15s -> 30s`).
  - `QuotaExtractor.cs` — извлечение окон `5h` и `Week`, фильтрация нежелательных бакетов и сортировка списка остальных аккаунтов.
  - `ResetTimeFormatter.cs` — парсинг RFC3339 / naive UTC / Unix epoch (секунды и миллисекунды) и форматирование в `4h30m`, `3d23h`, `<1m`, `reset`.
  - `QuotaModels.cs` — неизменяемые модели состояния (`OverlaySnapshot`, `AccountQuotaState`, `QuotaWindow`).
  - `QuotaMonitorService.cs` — координация опроса (`PollIntervalSeconds`), дебаунс обновлений по `event.data_changed` (500 мс), реакция на `event.account_switched` и переключение аккаунтов (`SwitchAccountAsync`).
- `rust-host/src/cli_providers.rs` — фоновые мониторы квот **Codex** (`codex app-server` JSON-RPC `initialize` → `account/read` + `account/rateLimits/read`) и **Claude** (`claude auth status` + stdio `control_request` `initialize`/`get_usage` с `skip_behaviors: true` без вызова модели, без прямого чтения OAuth-токенов и со сбросом `CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC` через `--settings` при сохранении настроек телеметрии/автообновления), `detect_installed_cli_providers` (включая обнаружение `Antigravity` по `server.json`, `agy` CLI и каталогам данных) для динамического подменю `Providers`, кэш последних валидных значений (`is_stale`), экспоненциальный бэкофф при 429/ошибках и разовая проверка через флаг `--probe-providers`.
- `rust-host/src/ws_monitor.rs` — WebSocket-монитор **Cockpit Tools** с поддержкой полной паузы/возобновления опроса по флагу `antigravityEnabled` (при отключении `Antigravity` закрывает соединение и очищает состояние до повторного включения).
- `Widget/`:
  - `TaskbarDiscovery.cs` — перечисление панелей задач (`Shell_TrayWnd` и `Shell_SecondaryTrayWnd`) и сопоставление каждой с `DeviceName` и геометрией монитора.
  - `rust-host/src/d2d_renderer.rs` — программный Direct2D/DirectWrite-рендерер виджета и попапа с векторными геометриями иконок провайдеров **Antigravity**, **Codex** и **Claude** (`draw_provider_icon`).
  - `TaskbarWidget.cs` / `rust-host/src/taskbar_widget.rs` — дочернее неактивируемое layered-окно (`WS_CHILD` в `Shell_TrayWnd` / `Shell_SecondaryTrayWnd` на `HWND_TOP`, `MA_NOACTIVATE`) с поддержкой нескольких экземпляров на разных мониторах, мультипровайдерной полосой из 1–3 секций (`Antigravity`, `Codex`, `Claude`) с учётом раздельных флагов `widget*Enabled`, разделителями и автоматическими иконками при 2+ секциях, `Context bar` под секцией `Antigravity`, заглушками `Quotas / popup only` и `Quotas / disabled` и обработкой ховера, ЛКМ, ПКМ и перетаскивания без моргания при клике по панели задач (с освобождением `RefCell`-заимствования перед `SetCapture`/`ReleaseCapture`, защищающим от реентрантного `BorrowMutError` на `WM_CAPTURECHANGED`).
  - `TrayIcon.cs` / `rust-host/src/tray_icon.rs` — иконка в трее и нативное меню (`Displays` с чекбоксами по мониторам, `Providers` для включения опроса/попапа по обнаруженным провайдерам `Antigravity`/`Codex`/`Claude`, `Widget providers` для раздельной видимости провайдеров в виджете на панели задач, подменю `Updates` для проверки/установки обновлений и выбора режима, адаптивная сводка без `Antigravity: offline` при его отключении, единый путь открытия меню по ПКМ на виджете и иконке в трее).
- `rust-host/src/updater.rs` — нативный HTTPS-автоапдейтер поверх WinHTTP (`WINHTTP_OPTION_REDIRECT_POLICY_DISALLOW_HTTPS_TO_HTTP`, поддержка `ETag`/`304 Not Modified`, работа с GitHub Releases и Forgejo/Gitea API), проверка целостности по `SHA256SUMS.txt` через Windows CNG (`bcrypt.dll`), smoke-check нового бинаря (`--version`), атомарный rename-swap `.exe` с откатом при ошибке запуска и передачей `--wait-pid`, плюс CLI-проверка `--check-update`.
- `UI/`:
  - `QuotaPopupWindow.xaml` / `.xaml.cs` / `rust-host/src/quota_popup.rs` — неактивируемое всплывающее окно (`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`), позиционируемое над виджетом с учётом рабочей области монитора и DPI; в нативном `quota_popup.rs` реализованы запоминание раскрытия списка `Other accounts` (`popupOthersExpanded`) и безопасное двухшаговое переключение аккаунтов (`⇄` → `✓`/`×`) с 250 мс защитой от случайного клика при раскрытии и 3.5 с автоотменой.
  - `TokenUsageWindow.xaml` / `.xaml.cs` — минималистичное центрированное окно аналитики расхода токенов с пульсирующими скелетонами загрузки без сдвига макета, ранним фоновым предсканом и пре-агрегацией параллельно с `InitializeComponent()`, полным автосохранением и восстановлением пользовательского состояния через `DashboardPreferences` (`period`, `granularity`, `chartModeAll`/`chartModeSingle`, `chartMetric`, `mixShowProviders`, `heatmapSpan`, `rightBreakdown`, `detailTab`, сортировки таблиц, фильтры и размеры/состояние окна), переключателем провайдеров (`Все` / `Antigravity` / `Codex` / `Claude`) и сегментными контролами в стиле `Elevated Glass`, 4 KPI-карточками с провайдерными микро-полосками и тултипами в режиме `Все`, полосой состава (`Провайдеры | Типы`), графиком `Линия` (слоистые области `Stacked Area` по провайдерам в режиме `Все`) / `Стек` / `Провайдеры` и хитмапой с раскраской по доминирующему провайдеру и батчингом векторной геометрии (`GeometryGroup`), компактной карточкой `Провайдеры | Источники`, единой карточкой со вкладками (`Сессии` с бейджами `AG`/`CL`/`CX` / `Модели` / `Папки` с 3-цветными полосками долей) и центрированной пагинацией, ленивой привязкой неактивных вкладок и раскрывающейся детальки сессии, кастомными тултипами (сортировка провайдеров по убыванию использования) и аппаратно-ускоренной плавной прокруткой (`CompositionTarget.Rendering` с дедупликацией кадров, scoped 1 мс таймером на 144 Гц+ и отменой при внешнем скролле).
- `App.xaml` / `App.xaml.cs` — `SingleInstance` mutex (`CockpitOverlay.SingleInstance`), глобальный обработчик исключений (лог в `cockpit-overlay-error.log`), таймеры задержки показа/скрытия попапа (180 мс / 260 мс), защита от наложения меню ПКМ на попап и аппаратный GPU-рендер (`RenderMode.Default`) для on-demand режима `--ui-host` при сохранении `SoftwareOnly` в standalone-режиме.
- `tests/CockpitOverlay.Tests/` — автономный консольный раннер модульных тестов без сторонних тестовых пакетов.

## Протокол Cockpit Tools

1. **Список аккаунтов** (snake_case):
   - Запрос: `{"type":"request.get_accounts","payload":{"request_id":"..."}}`
   - Ответ: `response.accounts` (`current_account_id`, `accounts[]` с полями `id`, `email`, `name`, `is_current`, `disabled`, `last_used`, `subscription_tier`).
2. **Automation API v1** (camelCase + `auth_token` из `server.json`):
   - Запрос квоты: `{"type":"request.automation","payload":{"version":1,"requestId":"...","authToken":"...","command":{"operation":"quota","platform":"antigravity","accountId":"...","refresh":false}}}`
   - Переключение аккаунта: `{"type":"request.automation","payload":{"version":1,"requestId":"...","authToken":"...","command":{"operation":"switch","platform":"antigravity_ide","accountId":"..."}}}` (при ошибке `APP_PATH_NOT_FOUND`, если Antigravity IDE не установлена, клиент автоматически повторяет с `"platform": "antigravity"` без перезапуска IDE и запоминает фолбэк на текущую сессию).
   - При ошибке `unauthorized` клиент принудительно переподключается и заново читает `server.json` (на случай перезапуска Cockpit Tools).
3. **Push-события**:
   - `event.ready`, `event.data_changed`, `event.account_switched`.

## Логика извлечения и сортировки квот

- **Исключения**: бакеты и модели `3p-*`, `3p:*`, `claude*`, `gpt-*` (всё, что содержит `claude` или `gpt`), а также устаревшие `argon:5h`, `argon:weekly`, `gemini-argon-*-5h/-weekly` отбрасываются.
- **Основные окна**:
  - `5h`: приоритет `gemini-5h` / `gemini:5h`, далее любой неисключённый бакет `*-5h` / `*:5h`. Если сводных бакетов нет (старый формат), берётся минимум `percentage` и ближайший `reset_time` среди `gemini*`-моделей (кроме `carbon`).
  - `Week`: приоритет `gemini-weekly` / `gemini:weekly`, далее любой неисключённый не-`carbon` бакет `*-weekly` / `*:weekly`.
- **Сортировка остальных аккаунтов (`SortOtherAccounts`)**:
  1. активные/доступные выше отключённых (`Disabled || IsForbidden`);
  2. аккаунты с известным `Weekly.ResetAt` выше аккаунтов без даты сброса;
  3. по возрастанию `Weekly.ResetAt` (меньше времени до сброса недельной квоты — выше);
  4. при равенстве — по `FiveHour.ResetAt`, затем по убыванию `Weekly.Percentage`, затем по `Email`.

## Версионирование, сборка, тесты и деплой

Версия приложения задаётся централизованно в `<VersionPrefix>` файла `Directory.Build.props` по правилам SemVer (`feat` → `minor`, `fix/perf/refactor` → `patch`, `BREAKING CHANGE` → `major`).

```powershell
# Сборка решения
dotnet build CockpitOverlay.sln

# Запуск модульных тестов
dotnet run --project tests/CockpitOverlay.Tests/CockpitOverlay.Tests.csproj

# Проверка локальных CLI-провайдеров (Codex и Claude) без запуска GUI
.\rust-host\target\debug\cockpit-overlay-host.exe --probe-providers

# Разовая проверка наличия обновлений из CLI
.\rust-host\target\debug\cockpit-overlay-host.exe --check-update

# Сборка релиза (прогон тестов + single-file exe + zip + .sha256 + SHA256SUMS.txt в папке publish\)
powershell -ExecutionPolicy Bypass -File publish.ps1

# Публикация через GitHub Actions (.github/workflows/release.yml):
# при пуше тега vX.Y.Z (совпадающего с <VersionPrefix> в Directory.Build.props) собирает релиз на windows-latest,
# прогоняет .NET и Rust тесты и прикрепляет к GitHub Release файлы CockpitOverlay.exe, zip, .sha256 и SHA256SUMS.txt

# Сборка и горячее обновление установленной копии пользователя (вне publish\) с перезапуском
powershell -ExecutionPolicy Bypass -File publish.ps1 -Deploy

# Если при первом деплое приложение закрыто и не в автозапуске — указать папку один раз (запомнится в .deploy-target)
powershell -ExecutionPolicy Bypass -File publish.ps1 -Deploy -DeployDir "C:\Tools\CockpitOverlay"

# Поднять версию (patch | minor | major | auto по git-истории), упаковать и задеплоить
powershell -ExecutionPolicy Bypass -File publish.ps1 -Bump patch -Deploy
```

### Работа в VS Code

- **Запуск без расширений C#**: `Ctrl+F5` / `F5` — профиль `CockpitOverlay (Run)` в `.vscode/launch.json` (использует встроенный `node-terminal` и `dotnet run`).
- **Отладка с точками останова**: профиль `CockpitOverlay (Debug, C#)` (требует `ms-dotnettools.csharp`).
- **Задачи (`Terminal → Run Task...`)**:
  - `build` (`Ctrl+Shift+B`) — сборка основного проекта;
  - `run` — сборка и запуск;
  - `test` — запуск тестов;
  - `publish` — запуск `publish.ps1` (тесты + `.exe` + `.zip` + `.sha256`);
  - `publish-deploy` — сборка и автообновление установленной копии (`-Deploy`);
  - `release-patch-deploy` / `release-minor-deploy` — подъём `patch`/`minor` версии, упаковка и автодеплой.
