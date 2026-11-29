# CockpitOverlay

Лёгкий оверлей для панели задач Windows 10/11 на `.NET 9`, показывающий **5-часовую** и **недельную** квоты Antigravity (с оставшимся временем до сброса, без Claude/3P) из запущенного **Cockpit Tools**.

## Возможности

- **Виджет на панели задач** (рядом с областью уведомлений):
  - две компактные строки: `5ч` и `Нед` с процентом остатка и обратным отсчётом до сброса;
  - цветовая индикация остатка: зелёный (`>= 50%`), жёлтый (`20..49%`), красный (`< 20%`);
  - перетаскивание вдоль панели задач и закрепление на месте;
  - автоматическая подстройка под светлую/тёмную тему панели задач и DPI;
  - автоматическое восстановление после перезапуска `explorer.exe`.
- **Всплывающее окно при наведении (и клике)**:
  - не перехватывает фокус (`WS_EX_NOACTIVATE`);
  - подробная карточка активного аккаунта + список всех остальных аккаунтов с прогресс-барами, уровнем подписки и временем до сброса;
  - кнопка принудительного обновления квот (`↻`).
- **Значок в трее**:
  - быстрая сводка в подсказке, обновление квот, включение/выключение виджета, закрепление и автозапуск с Windows.

## Требования

- Windows 10 / 11 (x64)
- [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)
- Запущенный **Cockpit Tools** с включённым локальным WebSocket-сервером (по умолчанию порт `19528`, файл `server.json` в `%USERPROFILE%\.cockpit_tools` или `%USERPROFILE%\.antigravity_cockpit`).

## Сборка и запуск

```powershell
dotnet build CockpitOverlay.sln
dotnet run --project tests/CockpitOverlay.Tests/CockpitOverlay.Tests.csproj
powershell -ExecutionPolicy Bypass -File publish.ps1
```

После запуска `publish.ps1` готовый единый файл `publish\CockpitOverlay.exe` и архив `publish\CockpitOverlay-<версия>.zip` появятся в папке `publish\` (рантайм .NET 9 Desktop берётся из системы).

### VS Code

- **Запуск / отладка**: `F5` или `Ctrl+F5` (конфигурация `CockpitOverlay` в `.vscode/launch.json`, автоматически собирает проект перед запуском).
- **Сборка и публикация** (`Terminal → Run Task...` / `Ctrl+Shift+B`):
  - `build` — отладочная сборка (`Ctrl+Shift+B`);
  - `test` — запуск модульных тестов;
  - `publish` — сборка релизного single-file билда и `.zip`-архива через `publish.ps1`.

## Конфигурация (`cockpit-overlay.json`)

Создаётся автоматически рядом с `CockpitOverlay.exe`. Поддерживаются `//`-комментарии и висячие запятые:

```jsonc
{
  "widgetEnabled": true,
  "widgetOffset": 0,
  "widgetPinned": false,
  "pollIntervalSeconds": 30,
  // Опционально: явный путь к папке данных Cockpit Tools (если нестандартная)
  "cockpitDataDir": null
}
```
