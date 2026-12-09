<div align="center">

# CockpitOverlay

**Компактный оверлей панели задач Windows 10/11 для контроля квот и расхода токенов Antigravity, Codex и Claude.**

[![Release](https://img.shields.io/github/v/release/ZarenOFF/CockpitOverlay?style=flat-square&color=6366f1)](https://github.com/ZarenOFF/CockpitOverlay/releases/latest)
[![Build](https://img.shields.io/github/actions/workflow/status/ZarenOFF/CockpitOverlay/release.yml?branch=main&style=flat-square)](https://github.com/ZarenOFF/CockpitOverlay/actions/workflows/release.yml)
[![Platform](https://img.shields.io/badge/Windows-10%2F11%20x64-0078D4?style=flat-square)](#быстрый-старт)
[![Stack](https://img.shields.io/badge/.NET%209%20%2B%20Rust-1f2937?style=flat-square)](#разработка)

[Скачать](#быстрый-старт) · [Возможности](#возможности) · [Управление](#управление) · [Конфигурация](#конфигурация) · [Разработка](#разработка)

</div>

---

## Возможности

- **Виджет в панели задач** — от 1 до 3 секций провайдеров (`Antigravity`, `Codex`, `Claude`) в стиле `Classic` или `Bars`, полоска контекста активной сессии, поддержка нескольких мониторов и автоматическая адаптация под светлую/тёмную тему и DPI.
- **Попап квот по наведению** — активный аккаунт, заполненность контекста и сворачиваемый список остальных аккаунтов с двухшаговым переключением без перехвата фокуса.
- **Дашборд расхода токенов** — KPI, кэш-хит, скорость генерации, оценка стоимости API, графики динамики, карта активности и таблицы по сессиям, моделям и папкам (локально, read-only).
- **Автообновление** — фоновая проверка GitHub Releases каждые 2 часа, проверка `SHA-256` и атомарная подмена `.exe` без потери настроек (в трее доступны режимы `Auto-install`, `Notify only` и `Manual only`).

## Быстрый старт

**Требования:** Windows 10/11 (x64) и [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0). Для квот Antigravity требуется запущенный **Cockpit Tools**; квоты **Codex** и **Claude** подхватываются автоматически при наличии соответствующих CLI.

1. Скачайте `CockpitOverlay.exe` со страницы [последнего релиза](https://github.com/ZarenOFF/CockpitOverlay/releases/latest).
2. Поместите файл в постоянную папку (например, `C:\Tools\CockpitOverlay\`) и запустите — рядом создастся `cockpit-overlay.json`.
3. При необходимости включите **Start with Windows** в меню ПКМ.

## Управление

| Действие | Результат |
| --- | --- |
| **Наведение** на виджет / **ЛКМ** по трею | Открыть всплывающее окно квот |
| **ЛКМ** по виджету | Открыть дашборд расхода токенов |
| **Перетаскивание** виджета | Переместить вдоль панели задач |
| **ПКМ** по виджету или иконке в трее | Настройки провайдеров, экранов, внешнего вида и обновлений |

## Конфигурация

Основные параметры можно менять через меню трея и окно **Customize widget…**; ручное редактирование доступно в `cockpit-overlay.json` (поддерживает JSONC: `//`-комментарии и висячие запятые).

<details>
<summary>Пример cockpit-overlay.json</summary>

```jsonc
{
  "widgetEnabled": true,
  "widgetStyle": "classic",          // "classic" | "bars"
  "widgetDisplays": null,            // null = основной экран, либо ["\\\\.\\DISPLAY1", ...]
  "widgetPinned": false,
  "widgetFixedPosition": false,
  "colorLevels": true,
  "contextBar": true,
  "pollIntervalSeconds": 30,

  // Отслеживание и отображение провайдеров
  "antigravityEnabled": true,
  "codexEnabled": true,
  "claudeEnabled": true,
  "widgetAntigravityEnabled": true,
  "widgetCodexEnabled": true,
  "widgetClaudeEnabled": true,

  // Автообновление
  "updateMode": "auto",              // "auto" | "notify" | "off"
  "updateCheckIntervalMinutes": 120, // 15..1440 (по умолчанию 2 часа)
  "updateRepo": null                 // null = репозиторий по умолчанию, либо "owner/repo" / https:// URL (GitHub / Forgejo)
}
```

</details>

## Разработка

```powershell
dotnet build CockpitOverlay.sln
powershell -ExecutionPolicy Bypass -File publish.ps1 -Deploy
```

Архитектура, протокол Cockpit Tools, запуск тестов и детали сборки описаны в [docs/development.md](docs/development.md).
