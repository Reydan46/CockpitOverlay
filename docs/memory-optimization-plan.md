# План оптимизации потребления памяти CockpitOverlay

## Исходные замеры (baseline)

- **Память (Private Working Set):** ~72 МБ
- **Рабочий набор (Working Set):** ~185 МБ (`185 892 КБ`)

Откуда складывается потребление:
- В **Working Set** входят разделяемые системные и .NET DLL (CLR `.NET 9`, WPF `wpfgfx` / DirectWrite / WIC, видеодрайвер Direct3D, а также `System.Windows.Forms` / `gdiplus.dll`).
- В **Private Working Set** входят куча GC, JIT-код, буферы Direct3D/GPU-драйвера и нативные буферы рендеринга (включая регулярные `RenderTargetBitmap` и кэш `TokenUsageScanner`).

---

## Этап 1. Быстрые победы: Software WPF, dirty-check виджета, GC и сброс кэша — ✅ выполнен (v0.5.1)

**Цель:** снизить потребление примерно до **~30–45 МБ Private / ~85–120 МБ Working Set** без изменения архитектуры и UI.

- [x] 1. **Отключить Direct3D-конвейер WPF** — `App.xaml.cs`
   - В начале `OnStartup` выставить `RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly`, чтобы не загружать D3D и видеодрайвер в фоновый процесс.
- [x] 2. **Настроить GC на экономию памяти** — `CockpitOverlay.csproj`
   - Добавить `<RuntimeHostConfigurationOption Include="System.GC.ConserveMemory" Value="9" />`.
- [x] 3. **Убрать лишние перерисовки в `TaskbarWidget`** — `Widget/TaskbarWidget.cs`
   - Добавить dirty-check: кэшировать визуальный ключ (тексты 5h/Week, флаги `stale` / `hover` / `light` / `colorLevels` / `contextBar`, процент контекста, `w` / `h`, DPI).
   - Если контент не изменился, пропускать создание `DrawingVisual`, `FormattedText` и `RenderTargetBitmap`; если сдвинулись только координаты (`x` / `y`), двигать окно одним `SetWindowPos`.
   - Заморозить (`Freeze()`) и переиспользовать `Typeface` и `SolidColorBrush`.
   - Кэшировать результат `LightTaskbar()` и обновлять его по `SystemEvents.UserPreferenceChanged` вместо чтения реестра каждые 2 секунды.
- [x] 4. **Ленивый `QuotaPopupWindow` и чистка `RefreshViews()`** — `App.xaml.cs`
   - Создавать `QuotaPopupWindow` при первом вызове `ShowPopup`, а не в `OnStartup`.
   - Убрать вызов `RefreshTrayDisplays()` из `RefreshViews()` (меню дисплеев уже обновляется в `tray.MenuOpened`).
- [x] 5. **Освобождать кэш дашборда и сжимать память после закрытия `TokenUsageWindow`** — `Core/TokenUsageScanner.cs`, `Native/Win32.cs`, `App.xaml.cs`
   - Добавить `TokenUsageScanner.ReleaseMemoryCache()` (обнуляет `memoryCache` под `syncLock`; данные остаются в `token-usage-cache.json`).
   - В `tokenWindow.Closed` вызывать `ReleaseMemoryCache()`, затем компактную сборку мусора (`GCSettings.LargeObjectHeapCompactionMode = CompactOnce` + `GC.Collect`) и разовый `SetProcessWorkingSetSizeEx(..., -1, -1)` (через хелпер в `Win32.cs`).
- [x] 6. **Тесты и версия**
   - Добавить модульные тесты в `tests/CockpitOverlay.Tests/Program.cs` (dirty-check / `ReleaseMemoryCache`).
   - Поднять `PATCH` в `Directory.Build.props`, собрать решение (`dotnet build CockpitOverlay.sln`), прогнать тесты и сравнить Private / Working Set в Диспетчере задач.

---

## Этап 2. Полное удаление зависимости от WinForms — ✅ выполнен (v0.5.2)

**Цель:** дополнительно убрать ещё **~5–10 МБ Private** и **~20–30 МБ Working Set** (`System.Windows.Forms`, `System.Drawing.Common`, `gdiplus.dll`).

**Фактический результат (после Этапов 1–2):** ~**15 МБ Private Working Set** / ~**55 МБ Working Set** (против ~72 МБ / ~185 МБ baseline и ~75 МБ Working Set после Этапа 1).

- [x] 1. Убрать `<UseWindowsForms>true</UseWindowsForms>` из `CockpitOverlay.csproj`.
- [x] 2. Переписать `Widget/TrayIcon.cs` на чистый Win32: `Shell_NotifyIconW`, `CreatePopupMenu` / `AppendMenuW` / `TrackPopupMenuEx`, скрытое окно (с обработкой `TaskbarCreated`) для обработки кликов.
- [x] 3. Заменить `System.Windows.Forms.Screen` в `App.xaml.cs` и `UI/QuotaPopupWindow.xaml.cs` на Win32 `MonitorFromPoint` / `GetMonitorInfoW` (в `Widget/TaskbarDiscovery.cs` уже использовался Win32).

---

## Этап 3 (опционально). Архитектурное снижение до ~10–20 МБ

Имеет смысл только если после Этапов 1–2 захочется спуститься ниже базового «пола» WPF:

1. Вынести `TokenUsageWindow` в отдельный дочерний процесс (`CockpitOverlay.exe --dashboard`), чтобы при закрытии дашборда 100% его памяти и JIT-кода гарантированно возвращалось ОС.
2. Перевести рендер `TaskbarWidget` на чистый GDI/Direct2D и запускать WPF-диспетчер лениво только при открытии попапа.

---

## Промпт для следующей сессии (Этап 1)

```text
Выполни Этап 1 оптимизации памяти в CockpitOverlay (perf) по плану из docs/memory-optimization-plan.md:
1. В App.xaml.cs включи RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly при старте, сделай QuotaPopupWindow ленивым (создание при первом ShowPopup) и убери лишний вызов RefreshTrayDisplays() из RefreshViews().
2. В CockpitOverlay.csproj добавь <RuntimeHostConfigurationOption Include="System.GC.ConserveMemory" Value="9" />.
3. В Widget/TaskbarWidget.cs добавь dirty-check для Render() (не пересоздавай DrawingVisual/FormattedText/RenderTargetBitmap, если визуальное состояние и размер не изменились; при смене только координат используй SetWindowPos), переиспользуй замороженные SolidColorBrush/Typeface и кэшируй LightTaskbar() с обновлением по SystemEvents.UserPreferenceChanged.
4. В Core/TokenUsageScanner.cs добавь ReleaseMemoryCache(), а в App.xaml.cs при закрытии TokenUsageWindow сбрасывай кэш, выполняй компактный GC.Collect и разовый trim working set через Win32 SetProcessWorkingSetSizeEx.
5. Добавь юнит-тесты в tests/CockpitOverlay.Tests/Program.cs, подними PATCH в Directory.Build.props, прогони сборку и тесты.
```
