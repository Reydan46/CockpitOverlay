# Служебная документация (Development)

Документация по архитектуре, протоколу интеграции с **Cockpit Tools**, сборке, тестированию и настройке VS Code для `CockpitOverlay`.

## Структура проекта

- `CockpitOverlay.csproj` / `CockpitOverlay.sln` — решение `.NET 9` (`net9.0-windows`, WPF + WinForms `NotifyIcon`, без внешних NuGet-зависимостей).
- `app.manifest` — манифест с поддержкой Windows 10/11 (`supportedOS`, нужно для `WS_CHILD | WS_EX_LAYERED` в `Shell_TrayWnd`), `PerMonitorV2` DPI и Common Controls v6.
- `Assets/app.ico` — общая многоразмерная иконка приложения (16–256 px), встраивается в EXE (`ApplicationIcon`) и используется в трее.
- `Native/Win32.cs` — P/Invoke-обёртки для layered-окна панели задач, `Shell_TrayWnd`, `TrayNotifyWnd`, перетаскивания, DPI и `WS_EX_NOACTIVATE` для всплывающего окна.
- `Core/`:
  - `OverlayConfig.cs` — чтение/запись `cockpit-overlay.json` (из `AppContext.BaseDirectory`), нормализация параметров, управление автозапуском в `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` с проверкой совпадения пути (`MatchesAutostartValue`).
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
- `Widget/`:
  - `TaskbarWidget.cs` — дочернее layered-окно (`DrawingVisual` → `RenderTargetBitmap Pbgra32` → `UpdateLayeredWindow`) с двумя колонками и обработкой ховера, кликов, ПКМ и перетаскивания.
  - `TrayIcon.cs` — программно рисуемая иконка 32×32 в трее и `ContextMenuStrip` (`ShowCheckMargin = true`, `NativeWindow`-якорь для корректного закрытия меню при открытии с виджета).
- `UI/`:
  - `QuotaPopupWindow.xaml` / `.xaml.cs` — неактивируемое всплывающее окно (`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`), позиционируемое над виджетом с учётом рабочей области монитора и DPI.
- `App.xaml` / `App.xaml.cs` — `SingleInstance` mutex (`CockpitOverlay.SingleInstance`), глобальный обработчик исключений (лог в `cockpit-overlay-error.log`), таймеры задержки показа/скрытия попапа (180 мс / 260 мс), защита от наложения меню ПКМ на попап.
- `tests/CockpitOverlay.Tests/` — автономный консольный раннер модульных тестов без сторонних тестовых пакетов.

## Протокол Cockpit Tools

1. **Список аккаунтов** (snake_case):
   - Запрос: `{"type":"request.get_accounts","payload":{"request_id":"..."}}`
   - Ответ: `response.accounts` (`current_account_id`, `accounts[]` с полями `id`, `email`, `name`, `is_current`, `disabled`, `last_used`, `subscription_tier`).
2. **Automation API v1** (camelCase + `auth_token` из `server.json`):
   - Запрос квоты: `{"type":"request.automation","payload":{"version":1,"requestId":"...","authToken":"...","command":{"operation":"quota","platform":"antigravity","accountId":"...","refresh":false}}}`
   - Переключение аккаунта: `{"type":"request.automation","payload":{"version":1,"requestId":"...","authToken":"...","command":{"operation":"switch","platform":"antigravity_ide","accountId":"..."}}}`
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

## Сборка, тесты и релиз

```powershell
# Сборка решения
dotnet build CockpitOverlay.sln

# Запуск модульных тестов
dotnet run --project tests/CockpitOverlay.Tests/CockpitOverlay.Tests.csproj

# Сборка релиза (single-file exe + zip в папке publish\)
powershell -ExecutionPolicy Bypass -File publish.ps1
```

### Работа в VS Code

- **Запуск без расширений C#**: `Ctrl+F5` / `F5` — профиль `CockpitOverlay (Run)` в `.vscode/launch.json` (использует встроенный `node-terminal` и `dotnet run`).
- **Отладка с точками останова**: профиль `CockpitOverlay (Debug, C#)` (требует `ms-dotnettools.csharp`).
- **Задачи (`Terminal → Run Task...`)**:
  - `build` (`Ctrl+Shift+B`) — сборка основного проекта;
  - `run` — сборка и запуск;
  - `test` — запуск тестов;
  - `publish` — запуск `publish.ps1` для сборки релизного `.exe` и `.zip`.
