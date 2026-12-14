using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CockpitOverlay.Core;
using CockpitOverlay.Native;
using CockpitOverlay.UI;
using CockpitOverlay.Widget;

namespace CockpitOverlay.Tests;

internal static class Program
{
    private static int passed;
    private static int failed;

    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--smoke-local")
        {
            RunLocalSmoke();
            return;
        }

        Run("QuotaExtractor: извлекает gemini-5h/weekly и исключает Claude/3P/Argon", TestQuotaExtractorSummaryAndExclusions);
        Run("QuotaExtractor: поддерживает формат gemini:5h и carbon:weekly", TestQuotaExtractorColonFormat);
        Run("QuotaExtractor: fallback для старого формата без 5h/weekly бакетов", TestQuotaExtractorLegacyFallback);
        Run("QuotaExtractor: сортировка остальных аккаунтов", TestSortOtherAccounts);
        Run("ResetTimeFormatter: парсинг RFC3339, naive UTC и epoch (сек/мс)", TestResetTimeParsing);
        Run("ResetTimeFormatter: компактное форматирование обратного отсчёта на английском", TestResetTimeFormatting);
        Run("ServerDiscovery: выбор свежего server.json, .data-root и переопределения", TestServerDiscovery);
        Run("ServerDiscovery: ResolveDataDirectory при закрытом Cockpit Tools по history DB и приоритетам", TestServerDiscoveryResolveDataDirectory);
        Run("CockpitProtocol: сериализация запросов и разбор ответов/событий (включая switch)", TestCockpitProtocol);
        Run("OverlayConfig: загрузка, комментарии, нормализация и switchPlatform", TestOverlayConfig);
        Run("OverlayConfig: мультимониторность (выбор экранов, совместимость и раздельные сдвиги)", TestOverlayConfigMultiDisplay);
        Run("OverlayConfig: проверка совпадения пути автозапуска", TestAutostartMatching);
        Run("Assets: загрузка многоразмерной иконки Assets/app.ico", TestAppIcon);
        Run("AppVersion: чтение SemVer из Directory.Build.props и отсечение +metadata", TestAppVersion);
        Run("Protobuf & TokenUsageScanner: разбор gen_metadata без двойного учёта Thinking и нормализация путей", TestProtobufAndNormalization);
        Run("TokenPricing: точный расчёт эквивалентной стоимости API (включая даты переходов) и форматирование", TestTokenPricingAndFormatting);
        Run("TokenUsageScanner: дедупликация message_id внутри БД и между форками (conversation_parents, кэш v3)", TestAntigravityMessageIdDeduplication);
        Run("TokenUsageScanner + Aggregator: склейка IDE + CLI SQLite баз, субагенты, фильтры и кэш", TestDualStoreScannerAndAggregator);
        Run("TokenUsageAggregator: группировка субагентов и роёв под родительскую сессию", TestSubagentGroupingTree);
        Run("TokenUsageScanner + Aggregator: скорость генерации (tok/s, E2E), TTFT и динамика по дням", TestGenerationSpeedAndTtft);
        Run("ActiveSessionContextMonitor: контекстное окно активной сессии, лимиты моделей и фильтр субагентов", TestActiveSessionContextMonitor);
        Run("T3 Code: обнаружение antigravity-acp хранилищ, сканирование, агрегатор и контекст", TestT3AcpStoreDiscoveryAndScanning);
        Run("TaskbarWidget: dirty-check (Skip / MoveOnly / FullRender), кэш замороженных кистей и TrimWorkingSet", TestTaskbarWidgetRenderOptimization);
        Run("TaskbarWidget: фиксированное позиционирование и конвертация offset при изменении трея", TestTaskbarWidgetFixedPosition);
        Run("TokenUsageScanner: ReleaseMemoryCache освобождает кэш в памяти с сохранением дискового кэша", TestTokenUsageScannerReleaseMemoryCache);
        Run("TokenUsageProviderCatalog & Aggregator: провайдеры Antigravity/Codex/Claude, фильтр и CacheSavingsUsd", TestTokenUsageProvidersAndFilter);
        Run("TokenUsageAggregator: мультипровайдерные разбивки (KPI/график/хитмапа/папки и убывающая сортировка)", TestMultiProviderAggregationBreakdowns);
        Run("CodexTokenUsageScanner: state SQLite, token_usage_record/token_count без дублей, субагенты и кэш", TestCodexTokenUsageScanner);
        Run("ClaudeTokenUsageScanner: транскрипты JSONL, дедупликация message.id, thinking, субагенты и кэш", TestClaudeTokenUsageScanner);
        Run("PiTokenUsageScanner: обнаружение, models.json, JSONL, reasoning/cost/speed и кэш", TestPiTokenUsageScanner);
        Run("TokenUsageScanner: параллельный скан 16 БД с WAL и source-gen кэшем без вычисляемых полей", TestParallelScannerWithWalAndCache);
        Run("TokenUsageWindow: XAML-инициализация в STA, вкладки, провайдеры, фильтры и зум", TestTokenUsageWindowLifecycle);
        Run("TokenUsageWindow: мультипровайдер (Все/Antigravity/Codex/Claude) и запоминание вкладки (STA)", TestTokenUsageWindowMultiProviderPersistence);
        Run("TokenUsageWindow: условное отображение Pi (скрыт без харнесса / виден при наличии) (STA)", TestTokenUsageWindowPiConditionalVisibility);
        Run("TokenUsageWindow: полное сохранение и восстановление всех настроек при перезапуске (STA)", TestTokenUsageWindowPreferencesPersistence);
        Run("TokenUsageWindow: скелетоны загрузки без сдвига макета и ленивые вкладки (STA)", TestTokenUsageWindowSkeletonLifecycle);
        Run("Win32 TrayIcon & Monitor helpers: без WinForms/System.Drawing", TestWin32TrayAndMonitorHelpers);
        Run("WidgetAppearanceWindow: инициализация XAML в STA и round-trip настроек", TestWidgetAppearanceWindowLifecycle);
        Run("QuotaPopupWindow: форматирование бейджей/email, XAML-инициализация в STA и аккордеон", TestQuotaPopupFormattingAndLifecycle);
        Run("UiHostIpc: разбор CLI-аргументов --ui-host, сериализация JSON и обмен по Named Pipe", TestUiHostIpc);
        Run("TokenUsageWindow & App: аппаратный рендер --ui-host, 1мс таймер и плавный скролл 144Hz", TestDashboardRenderModeAndSmoothScroll);
        Run("AntigravityQuotaCapacityCalibrator: мультиаккаунт (один/разные тарифы), атрибуция и SQLite", TestAntigravityQuotaCapacityCalibration);
        Run("TokenUsageWindow: компактная карточка ёмкости квоты и переключение Активный/Пул (STA)", TestTokenUsageWindowQuotaCapacityCard);

        Console.WriteLine();
        Console.WriteLine($"Итого: {passed} пройдено, {failed} провалено.");
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool cond, string message)
    {
        if (!cond) throw new InvalidOperationException(message);
    }

    private static void AssertEqual<T>(T actual, T expected, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            throw new InvalidOperationException($"{label}: ожидалось '{expected}', получено '{actual}'");
    }

    private static void TestQuotaExtractorSummaryAndExclusions()
    {
        var raw = new List<RawModelQuota>
        {
            new("3p-5h", "Claude (5h)", 10, "2099-01-01T01:00:00Z", false),
            new("3p-weekly", "Claude (Weekly)", 20, "2099-01-05T00:00:00Z", false),
            new("claude-sonnet-4-5", "Claude Sonnet", 15, "2099-01-01T01:00:00Z", false),
            new("gpt-oss-120b", "GPT OSS", 30, "2099-01-01T01:00:00Z", false),
            new("argon:5h", "Argon 5h", 40, "2099-01-01T01:00:00Z", false),
            new("gemini-argon-wtu-weekly", "Argon Weekly", 50, "2099-01-05T00:00:00Z", false),
            new("gemini-5h", null, 85, "2099-01-01T05:00:00Z", false),
            new("gemini-weekly", null, 62, "2099-01-07T00:00:00Z", false),
            new("gemini-carbon-wtu-weekly", null, 91, "2099-01-08T00:00:00Z", false),
            new("gemini-3-pro-high", "Gemini 3 Pro", 75, "2099-01-01T05:00:00Z", false),
        };

        var (five, weekly, extras) = QuotaExtractor.Extract(raw);

        Assert(five is not null, "FiveHour должен быть найден");
        AssertEqual(five!.Percentage, 85, "FiveHour.Percentage");
        AssertEqual(five.Label, "5h", "FiveHour.Label");
        Assert(five.ResetAt.HasValue, "FiveHour.ResetAt должен быть распарсен");

        Assert(weekly is not null, "Weekly должен быть найден");
        AssertEqual(weekly!.Percentage, 62, "Weekly.Percentage");
        AssertEqual(weekly.Label, "Week", "Weekly.Label");

        AssertEqual(extras.Count, 1, "ExtraWindows.Count");
        AssertEqual(extras[0].Id, "gemini-carbon-wtu-weekly", "ExtraWindows[0].Id");
        AssertEqual(extras[0].Label, "Carbon (Week)", "ExtraWindows[0].Label");
        AssertEqual(extras[0].Percentage, 91, "ExtraWindows[0].Percentage");
    }

    private static void TestQuotaExtractorColonFormat()
    {
        var raw = new List<RawModelQuota>
        {
            new("claude:5h", null, 0, "2099-01-01T02:00:00Z", true),
            new("claude:weekly", null, 0, "2099-01-02T00:00:00Z", true),
            new("gemini:5h", null, 120, "2099-01-01T03:00:00Z", false),
            new("gemini:weekly", null, -5, "2099-01-06T00:00:00Z", null),
        };

        var (five, weekly, extras) = QuotaExtractor.Extract(raw);
        AssertEqual(five?.Percentage, 100, "Clamped max 100%");
        AssertEqual(weekly?.Percentage, 0, "Clamped min 0%");
        AssertEqual(weekly?.IsExhausted, true, "Weekly IsExhausted");
        AssertEqual(extras.Count, 0, "Claude исключён из ExtraWindows");
    }

    private static void TestQuotaExtractorLegacyFallback()
    {
        var raw = new List<RawModelQuota>
        {
            new("claude-3-7-sonnet", null, 5, "2099-01-01T01:00:00Z", null),
            new("gemini-3-pro", null, 70, "2099-01-01T04:00:00Z", null),
            new("gemini-3-flash", null, 40, "2099-01-01T02:30:00Z", null),
        };

        var (five, weekly, extras) = QuotaExtractor.Extract(raw);
        Assert(five is not null, "Legacy fallback должен вернуть 5h");
        AssertEqual(five!.Percentage, 40, "Минимум среди Gemini моделей");
        AssertEqual(five.ResetAt, new DateTimeOffset(2099, 1, 1, 2, 30, 0, TimeSpan.Zero), "Самый ранний сброс");
        Assert(weekly is null, "Weekly отсутствует в legacy данных");
        AssertEqual(extras.Count, 0, "ExtraWindows пуст");
    }

    private static void TestSortOtherAccounts()
    {
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var list = new[]
        {
            MakeAcc("later@test", false, false, 90, 90, now.AddDays(6)),
            MakeAcc("disabled@test", true, false, 100, 100, now.AddHours(2)),
            MakeAcc("soonest@test", false, false, 20, 40, now.AddDays(1)),
            MakeAcc("no-reset@test", false, false, 80, 75, null),
            MakeAcc("mid@test", false, false, 60, 70, now.AddDays(3)),
        };

        var sorted = QuotaExtractor.SortOtherAccounts(list);
        AssertEqual(sorted[0].Email, "soonest@test", "Первый — с самым близким сбросом Week");
        AssertEqual(sorted[1].Email, "mid@test", "Второй — со средним временем до сброса Week");
        AssertEqual(sorted[2].Email, "later@test", "Третий — с самым поздним сбросом Week");
        AssertEqual(sorted[3].Email, "no-reset@test", "Четвёртый — без времени сброса Week");
        AssertEqual(sorted[4].Email, "disabled@test", "Последний — отключённый");
    }

    private static AccountQuotaState MakeAcc(
        string email,
        bool disabled,
        bool forbidden,
        int? p5,
        int? pW,
        DateTimeOffset? weeklyReset = null) =>
        new(
            email, email, null, false, disabled, null, "available", null, false, forbidden,
            p5.HasValue ? new QuotaWindow("gemini:5h", "5h", p5.Value, null, p5.Value == 0) : null,
            pW.HasValue ? new QuotaWindow("gemini:weekly", "Week", pW.Value, weeklyReset, pW.Value == 0) : null,
            Array.Empty<QuotaWindow>());

    private static void TestResetTimeParsing()
    {
        var rfc = ResetTimeFormatter.ParseResetTime("2026-11-29T20:00:00Z");
        AssertEqual(rfc, new DateTimeOffset(2026, 11, 29, 20, 0, 0, TimeSpan.Zero), "RFC3339");

        var naive = ResetTimeFormatter.ParseResetTime("2026-11-29 20:00:00");
        AssertEqual(naive, new DateTimeOffset(2026, 11, 29, 20, 0, 0, TimeSpan.Zero), "Naive UTC");

        var sec = ResetTimeFormatter.ParseResetTime("1795982400");
        AssertEqual(sec, DateTimeOffset.FromUnixTimeSeconds(1795982400), "Unix seconds");

        var ms = ResetTimeFormatter.ParseResetTime("1795982400000");
        AssertEqual(ms, DateTimeOffset.FromUnixTimeMilliseconds(1795982400000), "Unix milliseconds");

        Assert(ResetTimeFormatter.ParseResetTime(null) is null, "null");
        Assert(ResetTimeFormatter.ParseResetTime("-") is null, "dash");
        Assert(ResetTimeFormatter.ParseResetTime("not-a-date") is null, "invalid");
    }

    private static void TestResetTimeFormatting()
    {
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

        AssertEqual(ResetTimeFormatter.FormatCompact(null, now), "—", "null");
        AssertEqual(ResetTimeFormatter.FormatCompact(now.AddSeconds(-1), now), "reset", "past");
        AssertEqual(ResetTimeFormatter.FormatCompact(now.AddSeconds(30), now), "<1m", "<1m");
        AssertEqual(ResetTimeFormatter.FormatCompact(now.AddMinutes(42), now), "42m", "minutes");
        AssertEqual(ResetTimeFormatter.FormatCompact(now.AddHours(2).AddMinutes(15), now), "2h15m", "hours+min");
        AssertEqual(ResetTimeFormatter.FormatCompact(now.AddHours(3), now), "3h", "exact hours");
        AssertEqual(ResetTimeFormatter.FormatCompact(now.AddDays(4).AddHours(12), now), "4d12h", "days+hours");
        AssertEqual(ResetTimeFormatter.FormatCompact(now.AddDays(2), now), "2d", "exact days");
    }

    private static void TestServerDiscovery()
    {
        var root = Path.Combine(Path.GetTempPath(), "cockpit_overlay_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var home = Path.Combine(root, "home");
            var primary = Path.Combine(home, ".cockpit_tools");
            var legacy = Path.Combine(home, ".antigravity_cockpit");
            var custom = Path.Combine(root, "custom");
            var explicitDir = Path.Combine(root, "explicit");
            Directory.CreateDirectory(primary);
            Directory.CreateDirectory(legacy);
            Directory.CreateDirectory(custom);
            Directory.CreateDirectory(explicitDir);

            File.WriteAllText(
                Path.Combine(legacy, "server.json"),
                """{"ws_port":19528,"version":"4.0.0","pid":1,"started_at":100,"auth_token":"tok-leg","automation_version":1}""");
            File.WriteAllText(
                Path.Combine(primary, "server.json"),
                """{"ws_port":19529,"version":"4.1.0","pid":2,"started_at":200,"auth_token":"tok-pri","automation_version":1}""");

            var autoFound = ServerDiscovery.Discover(home, null, null);
            Assert(autoFound is not null, "Auto discovery must succeed");
            AssertEqual(autoFound!.Status.WsPort, 19529, "Picks newer started_at");
            AssertEqual(autoFound.Status.AuthToken, "tok-pri", "Primary token");

            File.WriteAllText(
                Path.Combine(custom, "server.json"),
                """{"ws_port":19530,"version":"4.2.0","pid":3,"started_at":300,"auth_token":"tok-cus","automation_version":1}""");
            File.WriteAllText(
                Path.Combine(home, ".cockpit_tools-data-root.json"),
                JsonSerializer.Serialize(custom));

            var prefFound = ServerDiscovery.Discover(home, null, null);
            AssertEqual(prefFound?.Status.WsPort, 19530, "Preference file wins over default dirs");

            var envDir = Path.Combine(root, "env");
            Directory.CreateDirectory(envDir);
            File.WriteAllText(
                Path.Combine(envDir, "server.json"),
                """{"ws_port":19531,"version":"4.3.0","pid":4,"started_at":400,"auth_token":"tok-env","automation_version":1}""");
            var envFound = ServerDiscovery.Discover(home, envDir, null);
            AssertEqual(envFound?.Status.WsPort, 19531, "Env var wins over preference file");

            File.WriteAllText(
                Path.Combine(explicitDir, "server.json"),
                """{"ws_port":19532,"version":"4.4.0","pid":5,"started_at":500,"auth_token":"tok-exp","automation_version":1}""");
            var expFound = ServerDiscovery.Discover(home, envDir, explicitDir);
            AssertEqual(expFound?.Status.WsPort, 19532, "Explicit override wins");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void TestCockpitProtocol()
    {
        var reqAccountsJson = CockpitProtocol.BuildGetAccountsRequest("r1");
        using (var doc = JsonDocument.Parse(reqAccountsJson))
        {
            AssertEqual(doc.RootElement.GetProperty("type").GetString(), "request.get_accounts", "get_accounts type");
            AssertEqual(doc.RootElement.GetProperty("payload").GetProperty("request_id").GetString(), "r1", "get_accounts request_id");
        }

        var reqAutoJson = CockpitProtocol.BuildAutomationQuotaRequest("r2", "secret", "acc-1", true);
        using (var doc = JsonDocument.Parse(reqAutoJson))
        {
            var payload = doc.RootElement.GetProperty("payload");
            AssertEqual(doc.RootElement.GetProperty("type").GetString(), "request.automation", "automation type");
            AssertEqual(payload.GetProperty("version").GetInt32(), 1, "version");
            AssertEqual(payload.GetProperty("requestId").GetString(), "r2", "requestId camelCase");
            AssertEqual(payload.GetProperty("authToken").GetString(), "secret", "authToken camelCase");
            var cmd = payload.GetProperty("command");
            AssertEqual(cmd.GetProperty("operation").GetString(), "quota", "operation");
            AssertEqual(cmd.GetProperty("platform").GetString(), "antigravity", "platform");
            AssertEqual(cmd.GetProperty("accountId").GetString(), "acc-1", "accountId");
            AssertEqual(cmd.GetProperty("refresh").GetBoolean(), true, "refresh");
        }

        var reqSwitchJson = CockpitProtocol.BuildAutomationSwitchRequest("r-sw", "secret", "acc-2");
        using (var doc = JsonDocument.Parse(reqSwitchJson))
        {
            var payload = doc.RootElement.GetProperty("payload");
            AssertEqual(doc.RootElement.GetProperty("type").GetString(), "request.automation", "switch type");
            AssertEqual(payload.GetProperty("requestId").GetString(), "r-sw", "switch requestId");
            AssertEqual(payload.GetProperty("authToken").GetString(), "secret", "switch authToken");
            var cmd = payload.GetProperty("command");
            AssertEqual(cmd.GetProperty("operation").GetString(), "switch", "switch operation");
            AssertEqual(cmd.GetProperty("platform").GetString(), "antigravity_ide", "switch platform");
            AssertEqual(cmd.GetProperty("accountId").GetString(), "acc-2", "switch accountId");
        }

        const string accountsRespJson = """
            {
              "type": "response.accounts",
              "payload": {
                "request_id": "r1",
                "current_account_id": "a1",
                "accounts": [
                  { "id": "a1", "email": "one@example.com", "name": "One", "is_current": true, "disabled": false, "last_used": 100, "subscription_tier": "PRO" },
                  { "id": "a2", "email": "two@example.com", "name": null, "is_current": false, "disabled": false, "last_used": 90 }
                ]
              }
            }
            """;
        var envAcc = CockpitProtocol.ParseEnvelope(accountsRespJson);
        AssertEqual(envAcc.Kind, WsEventKind.AccountsResponse, "AccountsResponse kind");
        AssertEqual(envAcc.RequestId, "r1", "AccountsResponse request_id");
        var parsedAcc = CockpitProtocol.ParseAccountsResponse(envAcc.Payload);
        AssertEqual(parsedAcc.Accounts.Count, 2, "Accounts count");
        AssertEqual(parsedAcc.Accounts[0].SubscriptionTier, "PRO", "SubscriptionTier");
        AssertEqual(parsedAcc.Accounts[0].IsCurrent, true, "IsCurrent");

        const string quotaOkJson = """
            {
              "type": "response.automation",
              "payload": {
                "version": 1,
                "requestId": "r2",
                "status": "ok",
                "data": {
                  "platform": "antigravity",
                  "accountId": "a1",
                  "quota": {
                    "status": "available",
                    "updatedAt": 1795982400,
                    "data": {
                      "models": [
                        { "name": "gemini-5h", "percentage": 88, "reset_time": "2099-01-01T05:00:00Z", "summary_exhausted": false },
                        { "name": "gemini-weekly", "percentage": 54, "reset_time": "2099-01-06T00:00:00Z", "summary_exhausted": false }
                      ]
                    }
                  }
                }
              }
            }
            """;
        var envQuota = CockpitProtocol.ParseEnvelope(quotaOkJson);
        AssertEqual(envQuota.Kind, WsEventKind.AutomationResponse, "AutomationResponse kind");
        AssertEqual(envQuota.RequestId, "r2", "AutomationResponse requestId");
        var parsedQuota = CockpitProtocol.ParseAutomationQuotaResponse(envQuota.Payload);
        Assert(parsedQuota.IsOk && parsedQuota.Quota is not null, "Quota parsed ok");
        AssertEqual(parsedQuota.Quota!.Models.Count, 2, "Models count");
        AssertEqual(parsedQuota.Quota.UpdatedAt, DateTimeOffset.FromUnixTimeSeconds(1795982400), "UpdatedAt");

        const string switchOkJson = """
            {
              "type": "response.automation",
              "payload": {
                "version": 1,
                "requestId": "r-sw",
                "status": "ok",
                "data": {
                  "platform": "antigravity_ide",
                  "accountId": "a2",
                  "effect": "client_credentials_applied",
                  "warnings": ["client_launch_failed"]
                }
              }
            }
            """;
        var envSwitch = CockpitProtocol.ParseEnvelope(switchOkJson);
        var parsedSwitch = CockpitProtocol.ParseAutomationSwitchResponse(envSwitch.Payload);
        Assert(parsedSwitch.IsOk, "Switch ok");
        AssertEqual(parsedSwitch.Effect, "client_credentials_applied", "Switch effect");
        AssertEqual(parsedSwitch.Warnings.Count, 1, "Switch warnings count");
        AssertEqual(parsedSwitch.Warnings[0], "client_launch_failed", "Switch warning");

        const string quotaErrJson = """
            {
              "type": "response.automation",
              "payload": { "version": 1, "requestId": "r3", "status": "error", "code": "unauthorized", "message": "Unauthorized" }
            }
            """;
        var envErr = CockpitProtocol.ParseEnvelope(quotaErrJson);
        var parsedErr = CockpitProtocol.ParseAutomationQuotaResponse(envErr.Payload);
        Assert(!parsedErr.IsOk && parsedErr.Error?.Code == "unauthorized", "Unauthorized parsed");

        var parsedSwitchErr = CockpitProtocol.ParseAutomationSwitchResponse(envErr.Payload);
        Assert(!parsedSwitchErr.IsOk && parsedSwitchErr.Error?.Code == "unauthorized", "Switch unauthorized parsed");

        Assert(
            QuotaMonitorService.ShouldFallbackToCredentialsSwitch("antigravity_ide", "APP_PATH_NOT_FOUND"),
            "Fallback enabled for antigravity_ide APP_PATH_NOT_FOUND");
        Assert(
            QuotaMonitorService.ShouldFallbackToCredentialsSwitch("ANTIGRAVITY_IDE", "app_path_not_found"),
            "Fallback check is case-insensitive");
        Assert(
            !QuotaMonitorService.ShouldFallbackToCredentialsSwitch("antigravity", "APP_PATH_NOT_FOUND"),
            "No fallback when already using antigravity platform");
        Assert(
            !QuotaMonitorService.ShouldFallbackToCredentialsSwitch("antigravity_ide", "unauthorized"),
            "No fallback on unauthorized");
        Assert(
            !QuotaMonitorService.ShouldFallbackToCredentialsSwitch("antigravity_ide", null),
            "No fallback on null error code");

        var readyEnv = CockpitProtocol.ParseEnvelope("""{"type":"event.ready","payload":{"version":"4.2.1"}}""");
        AssertEqual(readyEnv.Kind, WsEventKind.Ready, "Ready kind");
        AssertEqual(readyEnv.Version, "4.2.1", "Ready version");

        var changedEnv = CockpitProtocol.ParseEnvelope("""{"type":"event.data_changed","payload":{"source":"quota_refresh"}}""");
        AssertEqual(changedEnv.Kind, WsEventKind.DataChanged, "DataChanged kind");

        var switchedEnv = CockpitProtocol.ParseEnvelope("""{"type":"event.account_switched","payload":{"account_id":"a2","email":"two@example.com"}}""");
        AssertEqual(switchedEnv.Kind, WsEventKind.AccountSwitched, "AccountSwitched kind");
        AssertEqual(switchedEnv.Email, "two@example.com", "AccountSwitched email");
    }

    private static void TestOverlayConfig()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cockpit_overlay_cfg_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "cockpit-overlay.json");
            File.WriteAllText(path, """
                {
                  // комментарий
                  "widgetEnabled": false,
                  "widgetOffset": -10,
                  "widgetPinned": true,
                  "widgetFixedPosition": true,
                  "widgetStyle": "invalid-style",
                  "widgetBarTimeAlign": "unknown",
                  "widgetFont": "   ",
                  "widgetFontScale": 5.0,
                  "widgetPaddingX": -3,
                  "widgetGap": 99,
                  "widgetBarWidth": 5,
                  "widgetBarHeight": -1.0,
                  "widgetIconSize": 100,
                  "pollIntervalSeconds": 2,
                  "cockpitDataDir": "  C:\\data  ",
                  "switchPlatform": "   ",
                  "dashboardZoom": 2.5,
                  "popupBlurMode": "unknown",
                  "popupOpacity": 5,
                  "popupOthersExpanded": true,
                  "antigravityEnabled": false,
                  "codexEnabled": false,
                  "widgetCodexEnabled": false,
                  "codexPollIntervalSeconds": 5,
                  "claudePollIntervalSeconds": 99999,
                  "codexCliPath": "  C:\\bin\\codex.exe  ",
                  "claudeCliPath": "   ",
                  "codexDataDir": "  D:\\data\\codex  ",
                  "claudeDataDir": "   ",
                  "piDataDir": "  D:\\data\\pi  ",
                  "dashboardProvider": "  CODEX  ",
                  "updateMode": "invalid-mode",
                  "updateCheckIntervalMinutes": 5,
                  "updateRepo": "  https://github.com/ZarenOFF/CockpitOverlay  ",
                }
                """);

            var cfg = OverlayConfig.Load(path);
            AssertEqual(cfg.WidgetEnabled, false, "WidgetEnabled");
            AssertEqual(cfg.WidgetOffset, 0, "WidgetOffset clamped to >= 0");
            AssertEqual(cfg.WidgetPinned, true, "WidgetPinned");
            AssertEqual(cfg.WidgetFixedPosition, true, "WidgetFixedPosition");
            AssertEqual(cfg.WidgetStyle, OverlayConfig.WidgetStyleClassic, "Invalid WidgetStyle normalized to classic");
            AssertEqual(cfg.WidgetShowIcon, false, "WidgetShowIcon default");
            AssertEqual(cfg.WidgetShowBarLabels, true, "WidgetShowBarLabels default");
            AssertEqual(cfg.WidgetShowBarPercent, false, "WidgetShowBarPercent default");
            AssertEqual(cfg.WidgetBarTimeAlign, OverlayConfig.BarTimeAlignLeft, "Invalid WidgetBarTimeAlign normalized to left");
            AssertEqual(cfg.WidgetFont, (string?)null, "Whitespace WidgetFont normalized to null");
            AssertEqual(cfg.WidgetFontScale, OverlayConfig.MaxWidgetFontScale, "WidgetFontScale clamped to max");
            AssertEqual(cfg.WidgetPaddingX, OverlayConfig.MinWidgetPaddingX, "WidgetPaddingX clamped to min");
            AssertEqual(cfg.WidgetGap, OverlayConfig.MaxWidgetGap, "WidgetGap clamped to max");
            AssertEqual(cfg.WidgetBarWidth, OverlayConfig.MinWidgetBarWidth, "WidgetBarWidth clamped to min");
            AssertEqual(cfg.WidgetBarHeight, OverlayConfig.DefaultWidgetBarHeight, "Non-positive WidgetBarHeight reset to default");
            AssertEqual(cfg.WidgetIconSize, OverlayConfig.MaxWidgetIconSize, "WidgetIconSize clamped to max");
            AssertEqual(cfg.ColorLevels, true, "ColorLevels default");
            AssertEqual(cfg.PollIntervalSeconds, OverlayConfig.MinPollIntervalSeconds, "PollInterval clamped");
            AssertEqual(cfg.CockpitDataDir, @"C:\data", "CockpitDataDir trimmed");
            AssertEqual(cfg.SwitchPlatform, CockpitProtocol.AntigravityIdePlatform, "SwitchPlatform default");
            AssertEqual(cfg.DashboardZoom, OverlayConfig.MaxDashboardZoom, "DashboardZoom clamped to max");
            AssertEqual(cfg.PopupBlurMode, OverlayConfig.PopupBlurAcrylic, "Invalid PopupBlurMode normalized to acrylic");
            AssertEqual(cfg.PopupOpacity, OverlayConfig.MinPopupOpacity, "PopupOpacity clamped to min");
            AssertEqual(cfg.PopupOthersExpanded, true, "PopupOthersExpanded loaded");
            AssertEqual(cfg.AntigravityEnabled, false, "AntigravityEnabled loaded");
            AssertEqual(cfg.CodexEnabled, false, "CodexEnabled loaded");
            AssertEqual(cfg.ClaudeEnabled, true, "ClaudeEnabled default");
            AssertEqual(cfg.WidgetAntigravityEnabled, true, "WidgetAntigravityEnabled default");
            AssertEqual(cfg.WidgetCodexEnabled, false, "WidgetCodexEnabled loaded");
            AssertEqual(cfg.WidgetClaudeEnabled, true, "WidgetClaudeEnabled default");
            AssertEqual(cfg.CodexPollIntervalSeconds, OverlayConfig.MinCodexPollIntervalSeconds, "CodexPollIntervalSeconds clamped to min");
            AssertEqual(cfg.ClaudePollIntervalSeconds, OverlayConfig.MaxClaudePollIntervalSeconds, "ClaudePollIntervalSeconds clamped to max");
            AssertEqual(cfg.CodexCliPath, @"C:\bin\codex.exe", "CodexCliPath trimmed");
            AssertEqual(cfg.ClaudeCliPath, (string?)null, "Whitespace ClaudeCliPath normalized to null");
            AssertEqual(cfg.CodexDataDir, @"D:\data\codex", "CodexDataDir trimmed");
            AssertEqual(cfg.ClaudeDataDir, (string?)null, "Whitespace ClaudeDataDir normalized to null");
            AssertEqual(cfg.PiDataDir, @"D:\data\pi", "PiDataDir trimmed");
            AssertEqual(cfg.DashboardProvider, OverlayConfig.DashboardProviderCodex, "DashboardProvider normalized");
            AssertEqual(OverlayConfig.NormalizeDashboardProvider("invalid"), OverlayConfig.DashboardProviderAll, "Invalid DashboardProvider falls back to all");
            AssertEqual(OverlayConfig.NormalizeDashboardProvider("  PI  "), OverlayConfig.DashboardProviderPi, "NormalizeDashboardProvider pi");
            AssertEqual(OverlayConfig.ParseDashboardProvider("claude"), (TokenProviderKind?)TokenProviderKind.Claude, "ParseDashboardProvider claude");
            AssertEqual(OverlayConfig.ParseDashboardProvider("pi"), (TokenProviderKind?)TokenProviderKind.Pi, "ParseDashboardProvider pi");
            AssertEqual(OverlayConfig.ParseDashboardProvider("all"), (TokenProviderKind?)null, "ParseDashboardProvider all");
            AssertEqual(OverlayConfig.FormatDashboardProvider(TokenProviderKind.Codex), OverlayConfig.DashboardProviderCodex, "FormatDashboardProvider codex");
            AssertEqual(OverlayConfig.FormatDashboardProvider(TokenProviderKind.Pi), OverlayConfig.DashboardProviderPi, "FormatDashboardProvider pi");
            AssertEqual(OverlayConfig.FormatDashboardProvider(null), OverlayConfig.DashboardProviderAll, "FormatDashboardProvider null");
            AssertEqual(cfg.UpdateMode, OverlayConfig.UpdateModeAuto, "Invalid UpdateMode falls back to auto");
            AssertEqual(cfg.UpdateCheckIntervalMinutes, OverlayConfig.MinUpdateCheckIntervalMinutes, "UpdateCheckIntervalMinutes clamped to min");
            AssertEqual(cfg.UpdateRepo, "https://github.com/ZarenOFF/CockpitOverlay", "UpdateRepo trimmed");

            cfg.WidgetOffset = 120;
            cfg.WidgetStyle = " BARS ";
            cfg.WidgetShowIcon = true;
            cfg.WidgetShowBarLabels = false;
            cfg.WidgetShowBarPercent = true;
            cfg.WidgetBarTimeAlign = " CENTER ";
            cfg.WidgetFont = "  Cascadia Mono  ";
            cfg.WidgetFontScale = 1.15;
            cfg.WidgetPaddingX = 14;
            cfg.WidgetGap = 12;
            cfg.WidgetBarWidth = 64;
            cfg.WidgetBarHeight = 6.5;
            cfg.WidgetIconSize = 20;
            cfg.PollIntervalSeconds = 45;
            cfg.ColorLevels = false;
            cfg.SwitchPlatform = "antigravity";
            cfg.DashboardZoom = 1.2;
            cfg.AntigravityEnabled = true;
            cfg.CodexEnabled = true;
            cfg.ClaudeEnabled = false;
            cfg.WidgetAntigravityEnabled = false;
            cfg.WidgetCodexEnabled = true;
            cfg.WidgetClaudeEnabled = false;
            cfg.CodexPollIntervalSeconds = 180;
            cfg.ClaudePollIntervalSeconds = 420;
            cfg.ClaudeCliPath = "  C:\\bin\\claude.exe  ";
            cfg.ClaudeDataDir = "  E:\\claude  ";
            cfg.PiDataDir = "  E:\\pi-agent  ";
            cfg.DashboardProvider = " claude ";
            cfg.UpdateMode = " NOTIFY ";
            cfg.UpdateCheckIntervalMinutes = 99999;
            cfg.UpdateRepo = "   ";
            cfg.PopupOthersExpanded = false;
            cfg.Save(path);

            var reloaded = OverlayConfig.Load(path);
            AssertEqual(reloaded.PopupOthersExpanded, false, "Saved PopupOthersExpanded false");
            reloaded.PopupOthersExpanded = true;
            reloaded.Save(path);
            reloaded = OverlayConfig.Load(path);
            AssertEqual(reloaded.PopupOthersExpanded, true, "Saved PopupOthersExpanded true");
            AssertEqual(reloaded.DashboardProvider, OverlayConfig.DashboardProviderClaude, "Saved DashboardProvider");
            AssertEqual(reloaded.ClaudeDataDir, @"E:\claude", "Saved ClaudeDataDir");
            AssertEqual(reloaded.PiDataDir, @"E:\pi-agent", "Saved PiDataDir");
            AssertEqual(reloaded.WidgetOffset, 120, "Saved WidgetOffset");
            AssertEqual(reloaded.WidgetStyle, OverlayConfig.WidgetStyleBars, "Saved WidgetStyle normalized to bars");
            AssertEqual(reloaded.WidgetShowIcon, true, "Saved WidgetShowIcon");
            AssertEqual(reloaded.WidgetShowBarLabels, false, "Saved WidgetShowBarLabels");
            AssertEqual(reloaded.WidgetShowBarPercent, true, "Saved WidgetShowBarPercent");
            AssertEqual(reloaded.WidgetBarTimeAlign, OverlayConfig.BarTimeAlignCenter, "Saved WidgetBarTimeAlign normalized to center");
            AssertEqual(reloaded.WidgetFont, "Cascadia Mono", "Saved WidgetFont trimmed");
            AssertEqual(reloaded.WidgetFontScale, 1.15, "Saved WidgetFontScale");
            AssertEqual(reloaded.WidgetPaddingX, 14, "Saved WidgetPaddingX");
            AssertEqual(reloaded.WidgetGap, 12, "Saved WidgetGap");
            AssertEqual(reloaded.WidgetBarWidth, 64, "Saved WidgetBarWidth");
            AssertEqual(reloaded.WidgetBarHeight, 6.5, "Saved WidgetBarHeight");
            AssertEqual(reloaded.WidgetIconSize, 20, "Saved WidgetIconSize");
            AssertEqual(reloaded.PollIntervalSeconds, 45, "Saved PollIntervalSeconds");
            AssertEqual(reloaded.ColorLevels, false, "Saved ColorLevels");
            AssertEqual(reloaded.SwitchPlatform, "antigravity", "Saved SwitchPlatform");
            AssertEqual(reloaded.DashboardZoom, 1.2, "Saved DashboardZoom");
            AssertEqual(reloaded.AntigravityEnabled, true, "Saved AntigravityEnabled");
            AssertEqual(reloaded.CodexEnabled, true, "Saved CodexEnabled");
            AssertEqual(reloaded.ClaudeEnabled, false, "Saved ClaudeEnabled");
            AssertEqual(reloaded.WidgetAntigravityEnabled, false, "Saved WidgetAntigravityEnabled");
            AssertEqual(reloaded.WidgetCodexEnabled, true, "Saved WidgetCodexEnabled");
            AssertEqual(reloaded.WidgetClaudeEnabled, false, "Saved WidgetClaudeEnabled");
            AssertEqual(reloaded.CodexPollIntervalSeconds, 180, "Saved CodexPollIntervalSeconds");
            AssertEqual(reloaded.ClaudePollIntervalSeconds, 420, "Saved ClaudePollIntervalSeconds");
            AssertEqual(reloaded.CodexCliPath, @"C:\bin\codex.exe", "Saved CodexCliPath");
            AssertEqual(reloaded.ClaudeCliPath, @"C:\bin\claude.exe", "Saved ClaudeCliPath trimmed");
            AssertEqual(reloaded.UpdateMode, OverlayConfig.UpdateModeNotify, "Saved UpdateMode normalized");
            AssertEqual(reloaded.UpdateCheckIntervalMinutes, OverlayConfig.MaxUpdateCheckIntervalMinutes, "Saved UpdateCheckIntervalMinutes clamped to max");
            AssertEqual(reloaded.UpdateRepo, (string?)null, "Whitespace UpdateRepo normalized to null");

            reloaded.ResetWidgetAppearance();
            AssertEqual(reloaded.WidgetEnabled, false, "ResetWidgetAppearance preserves WidgetEnabled");
            AssertEqual(reloaded.WidgetPinned, true, "ResetWidgetAppearance preserves WidgetPinned");
            AssertEqual(reloaded.WidgetFixedPosition, true, "ResetWidgetAppearance preserves WidgetFixedPosition");
            AssertEqual(reloaded.WidgetOffset, 120, "ResetWidgetAppearance preserves WidgetOffset");
            AssertEqual(reloaded.PopupOthersExpanded, true, "ResetWidgetAppearance preserves PopupOthersExpanded");
            AssertEqual(new OverlayConfig().PopupOthersExpanded, false, "Default PopupOthersExpanded is false");
            AssertEqual(reloaded.WidgetStyle, OverlayConfig.WidgetStyleClassic, "ResetWidgetAppearance resets WidgetStyle");
            AssertEqual(reloaded.WidgetShowIcon, false, "ResetWidgetAppearance resets WidgetShowIcon");
            AssertEqual(reloaded.WidgetShowBarLabels, true, "ResetWidgetAppearance resets WidgetShowBarLabels");
            AssertEqual(reloaded.WidgetShowBarPercent, false, "ResetWidgetAppearance resets WidgetShowBarPercent");
            AssertEqual(reloaded.WidgetBarTimeAlign, OverlayConfig.BarTimeAlignLeft, "ResetWidgetAppearance resets WidgetBarTimeAlign");
            AssertEqual(reloaded.WidgetFont, (string?)null, "ResetWidgetAppearance resets WidgetFont");
            AssertEqual(reloaded.ColorLevels, true, "ResetWidgetAppearance resets ColorLevels");
            AssertEqual(reloaded.ContextBar, true, "ResetWidgetAppearance resets ContextBar");
            AssertEqual(reloaded.WidgetFontScale, OverlayConfig.DefaultWidgetFontScale, "ResetWidgetAppearance resets WidgetFontScale");
            AssertEqual(reloaded.WidgetPaddingX, OverlayConfig.DefaultWidgetPaddingX, "ResetWidgetAppearance resets WidgetPaddingX");
            AssertEqual(reloaded.WidgetGap, OverlayConfig.DefaultWidgetGap, "ResetWidgetAppearance resets WidgetGap");
            AssertEqual(reloaded.WidgetBarWidth, OverlayConfig.DefaultWidgetBarWidth, "ResetWidgetAppearance resets WidgetBarWidth");
            AssertEqual(reloaded.WidgetBarHeight, OverlayConfig.DefaultWidgetBarHeight, "ResetWidgetAppearance resets WidgetBarHeight");
            AssertEqual(reloaded.WidgetIconSize, OverlayConfig.DefaultWidgetIconSize, "ResetWidgetAppearance resets WidgetIconSize");
            AssertEqual(reloaded.AntigravityEnabled, true, "ResetWidgetAppearance preserves AntigravityEnabled");
            AssertEqual(reloaded.CodexEnabled, true, "ResetWidgetAppearance preserves CodexEnabled");
            AssertEqual(new OverlayConfig().AntigravityEnabled, true, "Default AntigravityEnabled is true");
            AssertEqual(reloaded.ClaudeEnabled, false, "ResetWidgetAppearance preserves ClaudeEnabled");
            AssertEqual(reloaded.WidgetAntigravityEnabled, false, "ResetWidgetAppearance preserves WidgetAntigravityEnabled");
            AssertEqual(reloaded.WidgetCodexEnabled, true, "ResetWidgetAppearance preserves WidgetCodexEnabled");
            AssertEqual(reloaded.WidgetClaudeEnabled, false, "ResetWidgetAppearance preserves WidgetClaudeEnabled");
            AssertEqual(new OverlayConfig().WidgetCodexEnabled, true, "Default WidgetCodexEnabled is true");
            AssertEqual(reloaded.CodexPollIntervalSeconds, 180, "ResetWidgetAppearance preserves CodexPollIntervalSeconds");
            AssertEqual(reloaded.ClaudePollIntervalSeconds, 420, "ResetWidgetAppearance preserves ClaudePollIntervalSeconds");
            AssertEqual(reloaded.CodexCliPath, @"C:\bin\codex.exe", "ResetWidgetAppearance preserves CodexCliPath");
            AssertEqual(reloaded.ClaudeCliPath, @"C:\bin\claude.exe", "ResetWidgetAppearance preserves ClaudeCliPath");
            AssertEqual(reloaded.UpdateMode, OverlayConfig.UpdateModeNotify, "ResetWidgetAppearance preserves UpdateMode");
            AssertEqual(new OverlayConfig().UpdateMode, OverlayConfig.UpdateModeAuto, "Default UpdateMode is auto");
            AssertEqual(new OverlayConfig().UpdateCheckIntervalMinutes, OverlayConfig.DefaultUpdateCheckIntervalMinutes, "Default UpdateCheckIntervalMinutes is 120");

            // Legacy JSON without "dashboard" produces valid defaults
            AssertEqual(reloaded.Dashboard.Period, DashboardPreferences.Period30d, "Default Dashboard.Period is 30");
            AssertEqual(reloaded.Dashboard.Granularity, DashboardPreferences.GranularityDay, "Default Dashboard.Granularity is day");
            AssertEqual(reloaded.Dashboard.ChartModeAll, DashboardPreferences.ChartModeProviderStack, "Default Dashboard.ChartModeAll is providerStack");
            AssertEqual(reloaded.Dashboard.ChartModeSingle, DashboardPreferences.ChartModeLine, "Default Dashboard.ChartModeSingle is line");
            AssertEqual(reloaded.Dashboard.ChartMetric, DashboardPreferences.MetricTotalTokens, "Default Dashboard.ChartMetric is totalTokens");
            AssertEqual(reloaded.Dashboard.MixShowProviders, true, "Default Dashboard.MixShowProviders is true");
            AssertEqual(reloaded.Dashboard.HeatmapSpan, DashboardPreferences.HeatmapSpan6m, "Default Dashboard.HeatmapSpan is 6m");
            AssertEqual(reloaded.Dashboard.RightBreakdown, DashboardPreferences.BreakdownProviders, "Default Dashboard.RightBreakdown is providers");
            AssertEqual(reloaded.Dashboard.DetailTab, DashboardPreferences.DetailTabSessions, "Default Dashboard.DetailTab is sessions");
            AssertEqual(reloaded.Dashboard.HideEmptySessions, true, "Default Dashboard.HideEmptySessions is true");
            AssertEqual(reloaded.Dashboard.GroupSubagents, true, "Default Dashboard.GroupSubagents is true");

            // Normalization & round-trip of custom DashboardPreferences
            reloaded.Dashboard = new DashboardPreferences
            {
                Period = "ALL",
                Granularity = "HOUR",
                ChartModeAll = "LINE",
                ChartModeSingle = "providerStack", // invalid for single -> falls back to line
                ChartMetric = "COSTUSD",
                MixShowProviders = false,
                HeatmapSpan = "1Y",
                RightBreakdown = "SURFACES",
                DetailTab = "WORKSPACES",
                HideEmptySessions = false,
                GroupSubagents = false,
                SessionsSortCol = "turns",
                SessionsSortDesc = false,
                ModelsSortCol = "bogus_col",
                ModelsSortDesc = true,
                WorkspacesSortCol = "cost",
                WorkspacesSortDesc = false,
                WindowWidth = 5000,
                WindowHeight = 300,
                WindowMaximized = true,
                QuotaCalibrationSinceMs = 1_765_000_000_123L,
            };
            reloaded.Save(path);

            var dashReloaded = OverlayConfig.Load(path);
            AssertEqual(dashReloaded.Dashboard.Period, DashboardPreferences.PeriodAll, "Dashboard.Period normalized");
            AssertEqual(dashReloaded.Dashboard.Granularity, DashboardPreferences.GranularityHour, "Dashboard.Granularity normalized");
            AssertEqual(dashReloaded.Dashboard.ChartModeAll, DashboardPreferences.ChartModeLine, "Dashboard.ChartModeAll normalized");
            AssertEqual(dashReloaded.Dashboard.ChartModeSingle, DashboardPreferences.ChartModeLine, "Invalid single providerStack normalized to line");
            AssertEqual(dashReloaded.Dashboard.ChartMetric, DashboardPreferences.MetricCostUsd, "Dashboard.ChartMetric normalized");
            AssertEqual(dashReloaded.Dashboard.MixShowProviders, false, "Dashboard.MixShowProviders persisted");
            AssertEqual(dashReloaded.Dashboard.HeatmapSpan, DashboardPreferences.HeatmapSpan1y, "Dashboard.HeatmapSpan normalized");
            AssertEqual(dashReloaded.Dashboard.RightBreakdown, DashboardPreferences.BreakdownSurfaces, "Dashboard.RightBreakdown normalized");
            AssertEqual(dashReloaded.Dashboard.DetailTab, DashboardPreferences.DetailTabWorkspaces, "Dashboard.DetailTab normalized");
            AssertEqual(dashReloaded.Dashboard.HideEmptySessions, false, "Dashboard.HideEmptySessions persisted");
            AssertEqual(dashReloaded.Dashboard.GroupSubagents, false, "Dashboard.GroupSubagents persisted");
            AssertEqual(dashReloaded.Dashboard.SessionsSortCol, "Turns", "Dashboard.SessionsSortCol normalized");
            AssertEqual(dashReloaded.Dashboard.SessionsSortDesc, false, "Dashboard.SessionsSortDesc persisted");
            AssertEqual(dashReloaded.Dashboard.ModelsSortCol, "Total", "Invalid ModelsSortCol falls back to Total");
            AssertEqual(dashReloaded.Dashboard.WorkspacesSortCol, "Cost", "Dashboard.WorkspacesSortCol normalized");
            AssertEqual(dashReloaded.Dashboard.WorkspacesSortDesc, false, "Dashboard.WorkspacesSortDesc persisted");
            AssertEqual(dashReloaded.Dashboard.WindowWidth, (int?)DashboardPreferences.MaxWindowWidth, "WindowWidth clamped to max");
            AssertEqual(dashReloaded.Dashboard.WindowHeight, (int?)DashboardPreferences.MinWindowHeight, "WindowHeight clamped to min");
            AssertEqual(dashReloaded.Dashboard.WindowMaximized, true, "WindowMaximized persisted");
            AssertEqual(dashReloaded.Dashboard.QuotaCalibrationSinceMs, (long?)1_765_000_000_123L, "QuotaCalibrationSinceMs persisted");

            var invalidSincePrefs = dashReloaded.Dashboard.Clone();
            invalidSincePrefs.QuotaCalibrationSinceMs = -42;
            invalidSincePrefs.Normalize();
            AssertEqual(invalidSincePrefs.QuotaCalibrationSinceMs, (long?)null, "Non-positive QuotaCalibrationSinceMs normalized to null");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void TestOverlayConfigMultiDisplay()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cockpit_overlay_disp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var displays = new (string DeviceName, bool IsPrimary)[]
            {
                (@"\\.\DISPLAY1", true),
                (@"\\.\DISPLAY2", false),
            };

            // 1. Legacy/default state (WidgetDisplays == null): only primary is enabled, offset falls back to WidgetOffset
            var cfg = new OverlayConfig { WidgetOffset = 42 };
            Assert(cfg.IsDisplayEnabled(@"\\.\DISPLAY1", true), "Primary enabled by default");
            Assert(!cfg.IsDisplayEnabled(@"\\.\DISPLAY2", false), "Secondary disabled by default");
            AssertEqual(cfg.GetDisplayOffset(@"\\.\DISPLAY1", true), 42, "Primary offset falls back to legacy WidgetOffset");
            AssertEqual(cfg.GetDisplayOffset(@"\\.\DISPLAY2", false), 0, "Secondary offset defaults to 0");

            // 2. Enable secondary display -> both enabled
            cfg.SetDisplayEnabled(@"\\.\DISPLAY2", true, displays);
            Assert(cfg.IsDisplayEnabled(@"\\.\DISPLAY1", true), "Primary stays enabled when adding secondary");
            Assert(cfg.IsDisplayEnabled(@"\\.\DISPLAY2", false), "Secondary enabled");

            // 3. Disable primary display -> only secondary enabled
            cfg.SetDisplayEnabled(@"\\.\DISPLAY1", false, displays);
            Assert(!cfg.IsDisplayEnabled(@"\\.\DISPLAY1", true), "Primary disabled");
            Assert(cfg.IsDisplayEnabled(@"\\.\DISPLAY2", false), "Secondary remains enabled");

            // 4. Per-display offsets + normalization + save/reload
            cfg.SetDisplayOffset(@"\\.\DISPLAY1", true, 64);
            cfg.SetDisplayOffset(@"\\.\DISPLAY2", false, 150);
            AssertEqual(cfg.WidgetOffset, 64, "Primary offset mirrors to legacy WidgetOffset");

            cfg.WidgetDisplays!.Add(@"  \\.\display2  ");
            cfg.WidgetDisplays.Add("   ");
            cfg.WidgetDisplayOffsets![@"\\.\DISPLAY3"] = -25;

            var path = Path.Combine(dir, "cockpit-overlay.json");
            cfg.Save(path);

            var reloaded = OverlayConfig.Load(path);
            AssertEqual(reloaded.WidgetDisplays?.Count ?? -1, 1, "Deduplicated WidgetDisplays count");
            Assert(!reloaded.IsDisplayEnabled(@"\\.\DISPLAY1", true), "Reloaded primary disabled");
            Assert(reloaded.IsDisplayEnabled(@"\\.\DISPLAY2", false), "Reloaded secondary enabled");
            AssertEqual(reloaded.GetDisplayOffset(@"\\.\DISPLAY1", true), 64, "Reloaded primary offset");
            AssertEqual(reloaded.GetDisplayOffset(@"\\.\DISPLAY2", false), 150, "Reloaded secondary offset");
            AssertEqual(reloaded.GetDisplayOffset(@"\\.\DISPLAY3", false), 0, "Negative display offset clamped to 0");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void TestAutostartMatching()
    {
        const string toolsExe = @"C:\Tools\CockpitOverlay\CockpitOverlay.exe";
        const string debugExe = @"D:\Programming\CCharp\CockpitOverlay\bin\Debug\net9.0-windows\win-x64\CockpitOverlay.exe";

        Assert(OverlayConfig.MatchesAutostartValue($"\"{toolsExe}\"", toolsExe), "Exact quoted match");
        Assert(OverlayConfig.MatchesAutostartValue($"\"{toolsExe.ToLowerInvariant()}\"", toolsExe), "Case-insensitive quoted match");
        Assert(OverlayConfig.MatchesAutostartValue(toolsExe, toolsExe), "Unquoted match");
        Assert(!OverlayConfig.MatchesAutostartValue($"\"{debugExe}\"", toolsExe), "Different path must return false");
        Assert(!OverlayConfig.MatchesAutostartValue(null, toolsExe), "Null registry value");
        Assert(!OverlayConfig.MatchesAutostartValue("", toolsExe), "Empty registry value");
        Assert(!OverlayConfig.MatchesAutostartValue("\"unclosed", toolsExe), "Malformed quotes");
    }

    private static void TestAppIcon()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? icoPath = null;
        for (int depth = 0; dir is not null && depth < 8; depth++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Assets", "app.ico");
            if (File.Exists(candidate))
            {
                icoPath = candidate;
                break;
            }
        }

        Assert(icoPath is not null, "Assets/app.ico должен существовать");
        var icoBytes = File.ReadAllBytes(icoPath!);
        foreach (int sz in new[] { 16, 24, 32 })
        {
            IntPtr hIcon = TrayIcon.CreateIconFromIcoBytes(icoBytes, sz, sz);
            Assert(hIcon != IntPtr.Zero, $"CreateIconFromIcoBytes должен вернуть валидный HICON для {sz}x{sz}");
            try
            {
                Assert(Win32.GetIconInfo(hIcon, out var iconInfo), $"GetIconInfo должен успешно отрабатывать для {sz}x{sz}");
                try
                {
                    IntPtr hBmp = iconInfo.hbmColor != IntPtr.Zero ? iconInfo.hbmColor : iconInfo.hbmMask;
                    Assert(hBmp != IntPtr.Zero, $"GetIconInfo должен вернуть bitmap для {sz}x{sz}");
                    int res = Win32.GetObject(hBmp, Marshal.SizeOf<Win32.BITMAP>(), out var bmp);
                    Assert(res > 0, $"GetObject должен вернуть информацию о bitmap для {sz}x{sz}");
                    AssertEqual(bmp.bmWidth, sz, $"Icon width {sz}");
                    int expectedHeight = iconInfo.hbmColor != IntPtr.Zero ? sz : sz * 2;
                    AssertEqual(bmp.bmHeight, expectedHeight, $"Icon height {sz}");
                }
                finally
                {
                    if (iconInfo.hbmColor != IntPtr.Zero) Win32.DeleteObject(iconInfo.hbmColor);
                    if (iconInfo.hbmMask != IntPtr.Zero) Win32.DeleteObject(iconInfo.hbmMask);
                }
            }
            finally
            {
                Win32.DestroyIcon(hIcon);
            }
        }
    }

    private static void TestWin32TrayAndMonitorHelpers()
    {
        AssertEqual(TrayIcon.TruncateTooltip("CockpitOverlay"), "CockpitOverlay", "Short tooltip unchanged");
        var exact127 = new string('a', 127);
        AssertEqual(TrayIcon.TruncateTooltip(exact127), exact127, "127-char tooltip unchanged");
        var long150 = new string('b', 150);
        AssertEqual(TrayIcon.TruncateTooltip(long150).Length, 127, "150-char tooltip truncated to 127");

        AssertEqual(TrayIcon.EscapeMenuText("A & B"), "A && B", "Ampersand escaped for Win32 menu");
        AssertEqual(TrayIcon.CreateIconFromIcoBytes(ReadOnlySpan<byte>.Empty, 16, 16), IntPtr.Zero, "Empty ICO returns IntPtr.Zero");
        AssertEqual(TrayIcon.CreateIconFromIcoBytes(new byte[] { 1, 2, 3, 4, 5, 6, 7 }, 16, 16), IntPtr.Zero, "Malformed ICO returns IntPtr.Zero");

        Assert(Win32.TryGetMonitorWorkArea(new Win32.POINT(0, 0), out var wa), "TryGetMonitorWorkArea succeeds for (0,0)");
        Assert(wa.Width > 0 && wa.Height > 0, $"WorkArea must have positive dimensions, got {wa.Width}x{wa.Height}");

        Assert(Win32.TryGetMonitorDeviceName(new Win32.POINT(0, 0), out var dev), "TryGetMonitorDeviceName succeeds for (0,0)");
        Assert(!string.IsNullOrWhiteSpace(dev), "Monitor device name must be non-empty");

        var referenced = typeof(TrayIcon).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name)
            .Where(n => n is not null)
            .ToList();
        Assert(!referenced.Any(n => string.Equals(n, "System.Windows.Forms", StringComparison.OrdinalIgnoreCase)),
            "CockpitOverlay must not reference System.Windows.Forms");
        Assert(!referenced.Any(n =>
                string.Equals(n, "System.Drawing", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(n, "System.Drawing.Common", StringComparison.OrdinalIgnoreCase)),
            "CockpitOverlay must not reference System.Drawing / System.Drawing.Common");
    }

    private static void TestAppVersion()
    {
        AssertEqual(AppVersion.StripBuildMetadata("0.2.0+abc1234"), "0.2.0", "Strip +sha metadata");
        AssertEqual(AppVersion.StripBuildMetadata("1.4.2-rc.1+deadbeef"), "1.4.2-rc.1", "Preserve prerelease tag");
        AssertEqual(AppVersion.StripBuildMetadata("0.2.0"), "0.2.0", "Plain SemVer");
        AssertEqual(AppVersion.StripBuildMetadata("   "), "0.0.0", "Whitespace fallback");
        AssertEqual(AppVersion.StripBuildMetadata(null), "0.0.0", "Null fallback");

        var parts = AppVersion.DisplayVersion.Split('-')[0].Split('.');
        AssertEqual(parts.Length, 3, $"DisplayVersion '{AppVersion.DisplayVersion}' must have Major.Minor.Patch");
        Assert(int.TryParse(parts[0], out _) && int.TryParse(parts[1], out _) && int.TryParse(parts[2], out _), "Numeric SemVer parts");
        Assert(!AppVersion.DisplayVersion.Contains('+'), "DisplayVersion must not contain +sha");
        Assert(AppVersion.DisplayVersion != "0.0.0", "DisplayVersion should come from Directory.Build.props");
    }

    private static void TestProtobufAndNormalization()
    {
        // 1. Standard Gemini 4 call with separate pure output (field 9) and thinking (field 10), plus combined field 3
        var usageMsg = ProtoConcat(
            ProtoVarint(1, 1532),
            ProtoVarint(2, 15829), // input
            ProtoVarint(3, 672),   // combined 464 + 208
            ProtoVarint(5, 64969), // cache read
            ProtoVarint(6, 24),    // Google Gemini provider
            ProtoVarint(9, 464),   // pure output
            ProtoVarint(10, 208)); // thinking

        var genInfo = ProtoConcat(
            ProtoVarint(3, 1532),
            ProtoBytes(4, usageMsg),
            ProtoString(19, "gemini-4-neon"),
            ProtoBytes(20, ProtoKv("trajectory_source", "CORTEX_TRAJECTORY_SOURCE_VSCODE")),
            ProtoBytes(20, ProtoKv("last_step_index", "6")),
            ProtoString(21, "Gemini 4 Neon (High)"));

        var topBlob = ProtoConcat(
            ProtoBytes(2, new byte[] { 7, 8, 9 }),
            ProtoBytes(1, genInfo));

        Assert(TokenUsageScanner.TryParseGenMetadata(topBlob, out var parsed), "TryParseGenMetadata must succeed");
        AssertEqual(parsed.FirstStepIndex, 7, "FirstStepIndex");
        AssertEqual(parsed.LastStepIndex, 6, "LastStepIndex");
        AssertEqual(parsed.ModelDisplayName, "Gemini 4 Neon (High)", "ModelDisplayName from field 21");
        AssertEqual(parsed.ProviderName, "Google Gemini", "ProviderName");
        AssertEqual(parsed.InputTokens, 15829L, "InputTokens");
        AssertEqual(parsed.OutputTokens, 464L, "OutputTokens excludes Thinking");
        AssertEqual(parsed.ThinkingTokens, 208L, "ThinkingTokens");
        AssertEqual(parsed.CacheReadTokens, 64969L, "CacheReadTokens");

        // 2. Thinking-only tool call where field 9 (pure output = 0) is omitted in proto3
        var thinkOnlyUsage = ProtoConcat(
            ProtoVarint(1, 1320),
            ProtoVarint(2, 11468),
            ProtoVarint(3, 7),
            ProtoVarint(6, 24),
            ProtoVarint(10, 7));
        var thinkOnlyBlob = ProtoBytes(1, ProtoConcat(
            ProtoVarint(3, 1320),
            ProtoBytes(4, thinkOnlyUsage),
            ProtoString(21, "Gemini 3.8 Flash (Low)")));

        Assert(TokenUsageScanner.TryParseGenMetadata(thinkOnlyBlob, out var thinkParsed), "Thinking-only call");
        AssertEqual(thinkParsed.OutputTokens, 0L, "OutputTokens must remain 0 when all 7 tokens are thinking");
        AssertEqual(thinkParsed.ThinkingTokens, 7L, "ThinkingTokens == 7");

        // 3. Fallback model_enum resolution when field 21 is missing (avoids 'Model M533')
        AssertEqual(
            TokenUsageScanner.ResolveModelDisplayName(null, 1533, null, "MODEL_PLACEHOLDER_M533"),
            "Gemini 4 Neon (Medium)",
            "Fallback M533 -> Gemini 4 Neon (Medium)");

        // 4. Workspace URI normalization merges VS Code (%3A lowercase drive) and CLI (uppercase drive)
        var wsVsCode = TokenUsageScanner.NormalizeWorkspace("file:///d%3A/Programming/Go/BUNKR/");
        var wsCli = TokenUsageScanner.NormalizeWorkspace("file:///D:/Programming/Go/BUNKR");
        AssertEqual(wsVsCode.FullPath, @"D:\Programming\Go\BUNKR", "Normalized VS Code path");
        AssertEqual(wsCli.FullPath, @"D:\Programming\Go\BUNKR", "Normalized CLI path");
        AssertEqual(wsVsCode.Name, "BUNKR", "Workspace leaf name");

        var wsWsl = TokenUsageScanner.NormalizeWorkspace("/mnt/d/Programming/Go/BUNKR");
        var wsUnc = TokenUsageScanner.NormalizeWorkspace(@"\\?\d:\Programming\Go\BUNKR\");
        AssertEqual(wsWsl.FullPath, @"D:\Programming\Go\BUNKR", "Normalized WSL /mnt/d path");
        AssertEqual(wsUnc.FullPath, @"D:\Programming\Go\BUNKR", "Normalized UNC \\\\?\\ path");

        var singleLineTitle = TokenUsageScanner.ResolveTitle("id-1", "Первая строка   заголовка\nВторая строка\nТретья", null, null);
        AssertEqual(singleLineTitle, "Первая строка заголовка", "ResolveTitle strips newlines and collapses whitespace");
        var cappedTitle = TokenUsageScanner.ResolveTitle("id-2", new string('A', 120), null, null);
        Assert(cappedTitle.Length <= 96 && cappedTitle.EndsWith('…'), "ResolveTitle truncates oversized titles");
    }

    private static void TestTokenPricingAndFormatting()
    {
        double cHydrogen = TokenPricing.EstimateCostUsd(
            "Gemini 4 Hydrogen (High)", "Google Gemini",
            inputTokens: 10_784_794,
            thinkingTokens: 110_349,
            outputTokens: 622_381,
            cacheReadTokens: 113_429_834);
        AssertEqual(TokenPricing.FormatApproxUsd(cHydrogen), "≈ $30.18", "Hydrogen High cost matches official rate ($1.50/$7.50/$0.075)");

        double cNeon = TokenPricing.EstimateCostUsd(
            "Gemini 4 Neon (Medium)", "Google Gemini",
            inputTokens: 10_592_780,
            thinkingTokens: 215_789,
            outputTokens: 212_159,
            cacheReadTokens: 38_549_121);
        AssertEqual(TokenPricing.FormatApproxUsd(cNeon), "≈ $43.98", "Neon cost matches official rate ($3.00/$15.00/$0.15)");

        AssertEqual(TokenPricing.FormatCompactTokens(184_398_006), "184.40M", "Compact M");
        AssertEqual(TokenPricing.FormatCompactTokens(859_051), "859.1K", "Compact K");
        AssertEqual(TokenPricing.FormatGroupedInt(22_125_872), "22 125 872", "Space-grouped int");

        // Cache savings: (inputRate - cacheReadRate) * cacheReadTokens / 1M
        double geminiSavings = TokenPricing.EstimateCacheSavingsUsd("Gemini 4 Neon (Medium)", "Google Gemini", 10_000_000);
        Assert(Math.Abs(geminiSavings - 28.50) < 0.001, $"Gemini Neon 10M cache savings = $28.50, got {geminiSavings}");
        double claudeSavings = TokenPricing.EstimateCacheSavingsUsd("Claude Sonnet 4.5", "Anthropic", 1_000_000);
        Assert(Math.Abs(claudeSavings - 2.70) < 0.001, $"Claude Sonnet 1M cache savings = $2.70, got {claudeSavings}");
        double openaiSavings = TokenPricing.EstimateCacheSavingsUsd("GPT-5", "OpenAI", 2_000_000);
        Assert(Math.Abs(openaiSavings - 2.25) < 0.001, $"OpenAI GPT-5 2M cache savings = $2.25, got {openaiSavings}");
        AssertEqual(TokenPricing.EstimateCacheSavingsUsd("Gemini 4 Neon", "Google", 0), 0.0, "Zero cache read -> 0 savings");

        var (comboCostH, comboSavH) = TokenPricing.EstimateCostAndSavingsUsd(
            "Gemini 4 Hydrogen (High)", "Google Gemini",
            inputTokens: 10_784_794,
            thinkingTokens: 110_349,
            outputTokens: 622_381,
            cacheReadTokens: 113_429_834);
        double expectedSavH = TokenPricing.EstimateCacheSavingsUsd("Gemini 4 Hydrogen (High)", "Google Gemini", 113_429_834);
        Assert(Math.Abs(comboCostH - cHydrogen) < 1e-12, "EstimateCostAndSavingsUsd CostUsd matches EstimateCostUsd (Gemini)");
        Assert(Math.Abs(comboSavH - expectedSavH) < 1e-12, "EstimateCostAndSavingsUsd CacheSavingsUsd matches EstimateCacheSavingsUsd (Gemini)");

        var (comboCostC, comboSavC) = TokenPricing.EstimateCostAndSavingsUsd(
            "Claude Sonnet 4.5", "Anthropic",
            inputTokens: 250_000,
            thinkingTokens: 50_000,
            outputTokens: 120_000,
            cacheReadTokens: 1_000_000,
            cacheWriteTokens: 40_000);
        double expectedCostC = TokenPricing.EstimateCostUsd("Claude Sonnet 4.5", "Anthropic", 250_000, 50_000, 120_000, 1_000_000, 40_000);
        Assert(Math.Abs(comboCostC - expectedCostC) < 1e-12, "EstimateCostAndSavingsUsd CostUsd matches EstimateCostUsd (Claude)");
        Assert(Math.Abs(comboSavC - claudeSavings) < 1e-12, "EstimateCostAndSavingsUsd CacheSavingsUsd matches EstimateCacheSavingsUsd (Claude)");

        var (comboCostO, comboSavO) = TokenPricing.EstimateCostAndSavingsUsd(
            "GPT-5", "OpenAI",
            inputTokens: 500_000,
            thinkingTokens: 0,
            outputTokens: 100_000,
            cacheReadTokens: 2_000_000);
        double expectedCostO = TokenPricing.EstimateCostUsd("GPT-5", "OpenAI", 500_000, 0, 100_000, 2_000_000);
        Assert(Math.Abs(comboCostO - expectedCostO) < 1e-12, "EstimateCostAndSavingsUsd CostUsd matches EstimateCostUsd (OpenAI)");
        Assert(Math.Abs(comboSavO - openaiSavings) < 1e-12, "EstimateCostAndSavingsUsd CacheSavingsUsd matches EstimateCacheSavingsUsd (OpenAI)");

        // Time-aware official pricing transitions
        var decBefore = TokenPricing.TsDec1_2026Ms - 1_000;
        var decAt = TokenPricing.TsDec1_2026Ms;
        foreach (var modelName in new[] { "Gemini 4 Carbon (Medium)", "gemini-4-carbon-high", "Gemini 4 Argon (High)", "pro-orchestrator" })
        {
            var rBefore = TokenPricing.GetRate(modelName, "Google Gemini", decBefore);
            AssertEqual(rBefore, new TokenPricing.ModelRate(2.00, 10.00, 0.10, 0.0), $"{modelName} intro rate before Dec 1, 2026");

            var rAfter = TokenPricing.GetRate(modelName, "Google Gemini", decAt);
            AssertEqual(rAfter, new TokenPricing.ModelRate(4.00, 20.00, 0.20, 0.0), $"{modelName} standard rate from Dec 1, 2026");
        }

        // timestampMs <= 0 must not trigger historical pre-Dec-2026 discount
        AssertEqual(
            TokenPricing.GetRate("Gemini 4 Carbon (Medium)", "Google Gemini", 0),
            new TokenPricing.ModelRate(4.00, 20.00, 0.20, 0.0),
            "timestampMs=0 uses current baseline rate");

        foreach (var flash38 in new[] { "Gemini 3.8 Flash (Low)", "gemini-3.8-flash" })
        {
            AssertEqual(
                TokenPricing.GetRate(flash38, "Google Gemini", TokenPricing.TsJan1_2027Ms - 1),
                new TokenPricing.ModelRate(0.75, 3.75, 0.075, 0.0),
                $"{flash38} intro rate before Jan 1, 2027");
            AssertEqual(
                TokenPricing.GetRate(flash38, "Google Gemini", TokenPricing.TsJan1_2027Ms),
                new TokenPricing.ModelRate(1.50, 7.50, 0.15, 0.0),
                $"{flash38} standard rate from Jan 1, 2027");
        }

        AssertEqual(
            TokenPricing.GetRate("Gemini 4 Neon (High)", "Google Gemini", TokenPricing.TsJan12_2027Ms - 1).CacheWritePerMillion,
            0.0,
            "Neon cache-write free before Jan 12, 2027");
        AssertEqual(
            TokenPricing.GetRate("Gemini 4 Neon (High)", "Google Gemini", TokenPricing.TsJan12_2027Ms).CacheWritePerMillion,
            3.75,
            "Neon cache-write $3.75 from Jan 12, 2027");
        AssertEqual(
            TokenPricing.GetRate("Gemini 4 Hydrogen (High)", "Google Gemini", TokenPricing.TsJan12_2027Ms - 1).CacheWritePerMillion,
            0.0,
            "Hydrogen cache-write free before Jan 12, 2027");
        AssertEqual(
            TokenPricing.GetRate("Gemini 4 Hydrogen (High)", "Google Gemini", TokenPricing.TsJan12_2027Ms).CacheWritePerMillion,
            1.875,
            "Hydrogen cache-write $1.875 from Jan 12, 2027");

        // Model-specific rates across Claude, Gemini 3.x/2.5, and OpenAI
        AssertEqual(TokenPricing.GetRate("Claude Opus 5.5", "Anthropic Claude"), new TokenPricing.ModelRate(4.00, 20.00, 0.20, 5.00), "Claude Opus 5.5");
        AssertEqual(TokenPricing.GetRate("claude-opus-5-5", "Anthropic Claude"), new TokenPricing.ModelRate(4.00, 20.00, 0.20, 5.00), "claude-opus-5-5 slug");
        AssertEqual(TokenPricing.GetRate("Claude Sonnet 5.5", "Anthropic Claude"), new TokenPricing.ModelRate(2.00, 10.00, 0.10, 2.50), "Claude Sonnet 5.5");
        AssertEqual(TokenPricing.GetRate("Claude Opus 4.6", "Anthropic Claude"), new TokenPricing.ModelRate(5.00, 25.00, 0.50, 6.25), "Claude Opus 4.6");
        AssertEqual(TokenPricing.GetRate("Claude Opus 4", "Anthropic Claude"), new TokenPricing.ModelRate(15.00, 75.00, 1.50, 18.75), "Claude Opus 4");
        AssertEqual(TokenPricing.GetRate("Gemini 3.1 Pro (High)", "Google Gemini"), new TokenPricing.ModelRate(2.00, 12.00, 0.20, 2.00), "Gemini 3.1 Pro");
        AssertEqual(TokenPricing.GetRate("Gemini 3.1 Flash-Lite", "Google Gemini"), new TokenPricing.ModelRate(0.25, 1.50, 0.025, 0.25), "Gemini 3.1 Flash-Lite");
        AssertEqual(TokenPricing.GetRate("gpt-oss-120b", "OpenAI"), new TokenPricing.ModelRate(0.15, 0.60, 0.075, 0.15), "gpt-oss-120b");
        AssertEqual(TokenPricing.GetRate("GPT-OSS 120B", "Other"), new TokenPricing.ModelRate(0.15, 0.60, 0.075, 0.15), "GPT-OSS 120B");
        AssertEqual(TokenPricing.GetRate("GPT-5", "OpenAI"), new TokenPricing.ModelRate(1.25, 10.00, 0.125, 1.25), "Codex GPT-5");
        AssertEqual(TokenPricing.GetRate("GPT-5.1", "OpenAI"), new TokenPricing.ModelRate(1.25, 10.00, 0.125, 1.25), "GPT-5.1");
        AssertEqual(TokenPricing.GetRate("gpt-5.1-codex", "OpenAI"), new TokenPricing.ModelRate(1.25, 10.00, 0.125, 1.25), "gpt-5.1-codex");
        AssertEqual(TokenPricing.GetRate("GPT-5 Mini", "OpenAI"), new TokenPricing.ModelRate(0.25, 2.00, 0.025, 0.25), "GPT-5 Mini");
        AssertEqual(TokenPricing.GetRate("gpt-5.1-codex-mini", "OpenAI"), new TokenPricing.ModelRate(0.25, 2.00, 0.025, 0.25), "gpt-5.1-codex-mini");
        AssertEqual(TokenPricing.GetRate("GPT-5 Nano", "OpenAI"), new TokenPricing.ModelRate(0.05, 0.40, 0.005, 0.05), "GPT-5 Nano");
        AssertEqual(TokenPricing.GetRate("GPT-5.3 Codex", "OpenAI"), new TokenPricing.ModelRate(1.75, 14.00, 0.175, 1.75), "GPT-5.3 Codex");
        AssertEqual(TokenPricing.GetRate("GPT-5.2", "OpenAI"), new TokenPricing.ModelRate(1.75, 14.00, 0.175, 1.75), "GPT-5.2");
        AssertEqual(TokenPricing.GetRate("GPT-5.4", "OpenAI"), new TokenPricing.ModelRate(2.50, 15.00, 0.25, 2.50), "GPT-5.4");
        AssertEqual(TokenPricing.GetRate("gpt-5.4-codex", "OpenAI"), new TokenPricing.ModelRate(2.50, 15.00, 0.25, 2.50), "gpt-5.4-codex");
        AssertEqual(TokenPricing.GetRate("GPT-5.4 Pro", "OpenAI"), new TokenPricing.ModelRate(30.00, 180.00, 30.00, 30.00), "GPT-5.4 Pro");
        AssertEqual(TokenPricing.EstimateCacheSavingsUsd("GPT-5.4 Pro", "OpenAI", 1_000_000), 0.0, "GPT-5.4 Pro has no cached input discount");
        AssertEqual(TokenPricing.GetRate("GPT-5.4 Mini", "OpenAI"), new TokenPricing.ModelRate(0.75, 4.50, 0.075, 0.75), "GPT-5.4 Mini");
        AssertEqual(TokenPricing.GetRate("GPT-5.4 Nano", "OpenAI"), new TokenPricing.ModelRate(0.20, 1.25, 0.02, 0.20), "GPT-5.4 Nano");
        AssertEqual(TokenPricing.GetRate("GPT-4o", "OpenAI"), new TokenPricing.ModelRate(2.50, 10.00, 1.25, 2.50), "GPT-4o OpenAI default");
        AssertEqual(TokenPricing.GetRate("codex-auto-review", "OpenAI"), new TokenPricing.ModelRate(2.50, 10.00, 1.25, 2.50), "codex-auto-review OpenAI default");
        AssertEqual(TokenPricing.GetRate("o4-mini", "OpenAI"), new TokenPricing.ModelRate(0.15, 0.60, 0.075, 0.15), "o4-mini OpenAI mini");

        var astra63Rate = new TokenPricing.ModelRate(8.00, 40.00, 0.40, 10.00);
        AssertEqual(TokenPricing.GetRate("GPT-6.3 Astra", "OpenAI"), astra63Rate, "GPT-6.3 Astra");
        AssertEqual(TokenPricing.GetRate("gpt-6.3-astra", "OpenAI"), astra63Rate, "gpt-6.3-astra slug");
        AssertEqual(TokenPricing.GetRate("gpt-6.3-astra-2026-12-11", "OpenAI"), astra63Rate, "gpt-6.3-astra dated slug");
        AssertEqual(TokenPricing.GetRate("Astra 6.3", null), astra63Rate, "Astra 6.3 with null provider");
        AssertEqual(TokenPricing.GetRate("Astra 6.3", "Other"), astra63Rate, "Astra 6.3 with Other provider");
        AssertEqual(TokenPricing.GetRate("GPT-6.2 Astra", "OpenAI"), astra63Rate, "GPT-6.2 Astra");
        AssertEqual(TokenPricing.GetRate("GPT-6.3 Astra", "Pi · Local"), new TokenPricing.ModelRate(0.0, 0.0, 0.0, 0.0), "Local Pi guard overrides Astra rate");

        var astra60Rate = new TokenPricing.ModelRate(10.00, 50.00, 1.00, 12.50);
        AssertEqual(TokenPricing.GetRate("GPT-6 Astra", "OpenAI"), astra60Rate, "GPT-6 Astra initial");
        AssertEqual(TokenPricing.GetRate("gpt-6-astra", "OpenAI"), astra60Rate, "gpt-6-astra initial slug");
        AssertEqual(TokenPricing.GetRate("gpt-6.0-astra", "OpenAI"), astra60Rate, "gpt-6.0-astra initial slug");
        AssertEqual(TokenPricing.GetRate("Astra 6", "Other"), astra60Rate, "Astra 6 initial");
        AssertEqual(TokenPricing.GetRate("Astra 6.0", "Other"), astra60Rate, "Astra 6.0 initial");

        AssertEqual(TokenPricing.GetRate("GPT-6.2 Sol", "OpenAI"), new TokenPricing.ModelRate(2.00, 10.00, 0.10, 2.50), "GPT-6.2 Sol");
        AssertEqual(TokenPricing.GetRate("gpt-6-sol", "OpenAI"), new TokenPricing.ModelRate(2.00, 10.00, 0.10, 2.50), "gpt-6-sol");
        AssertEqual(TokenPricing.GetRate("GPT-6.1 Terra", "OpenAI"), new TokenPricing.ModelRate(1.00, 5.00, 0.05, 1.25), "GPT-6.1 Terra");
        AssertEqual(TokenPricing.GetRate("gpt-6-terra", "OpenAI"), new TokenPricing.ModelRate(1.00, 5.00, 0.05, 1.25), "gpt-6-terra");
        AssertEqual(TokenPricing.GetRate("GPT-6 Luna", "OpenAI"), new TokenPricing.ModelRate(0.10, 0.50, 0.01, 0.125), "GPT-6 Luna");
        AssertEqual(TokenPricing.GetRate("gpt-6-luna", "OpenAI"), new TokenPricing.ModelRate(0.10, 0.50, 0.01, 0.125), "gpt-6-luna");

        AssertEqual(CodexTokenUsageScanner.FormatCodexModelDisplayName("gpt-6.3-astra"), "GPT-6.3 Astra", "Codex formats gpt-6.3-astra");
        var (astraCost, astraSavings) = TokenPricing.EstimateCostAndSavingsUsd(
            "GPT-6.3 Astra", "OpenAI",
            inputTokens: 500_000,
            thinkingTokens: 100_000,
            outputTokens: 150_000,
            cacheReadTokens: 2_000_000,
            cacheWriteTokens: 100_000);
        Assert(Math.Abs(astraCost - 15.80) < 1e-9, $"GPT-6.3 Astra cost expected $15.80, got {astraCost}");
        Assert(Math.Abs(astraSavings - 15.20) < 1e-9, $"GPT-6.3 Astra cache savings expected $15.20, got {astraSavings}");

        // End-to-end aggregator check across Dec 1, 2026 transition
        var nov30Ms = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var dec05Now = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        var dec05Ms = dec05Now.ToUnixTimeMilliseconds();
        var transitionReport = new TokenScanReport(
            "ide", "cli", true, false, 1, 0, 1, 1, dec05Now,
            new[]
            {
                new SessionUsageEntry(
                    "carbon-span", "Carbon span", "Repo", @"D:\Repo",
                    SessionSurfaceKind.VsCode, false, SessionDataState.SqliteExact, null, null, null, 2, nov30Ms, dec05Ms,
                    new[]
                    {
                        new GenerationTurnBucket(nov30Ms, "Gemini 4 Carbon (Medium)", "Gemini 4 Carbon (Medium)", "Google Gemini", 1, 1_000_000, 0, 0, 0, 0),
                        new GenerationTurnBucket(dec05Ms, "Gemini 4 Carbon (Medium)", "Gemini 4 Carbon (Medium)", "Google Gemini", 1, 1_000_000, 0, 0, 0, 0),
                    })
            });
        var transitionSnap = TokenUsageAggregator.Build(transitionReport, new TokenDashboardFilter { PeriodDays = 30 }, nowOverride: dec05Now);
        Assert(Math.Abs(transitionSnap.TotalCostUsd - 6.00) < 1e-6, $"Carbon across Dec 1 transition expected $6.00 ($2+$4), got {transitionSnap.TotalCostUsd}");

        AssertEqual(TokenPricing.FormatGroupedInt(0), "0", "FormatGroupedInt zero");
        AssertEqual(TokenPricing.FormatGroupedInt(1_234_567), "1 234 567", "FormatGroupedInt space grouping");
    }

    private static void TestAntigravityMessageIdDeduplication()
    {
        Assert(TokenUsageScanner.HashMessageId("   ") is null, "Whitespace-only message_id hashes to null");
        AssertEqual(TokenUsageScanner.HashMessageId("  msg-1 "), TokenUsageScanner.HashMessageId("msg-1"), "HashMessageId trims whitespace deterministically");

        var tempRoot = Path.Combine(Path.GetTempPath(), "CockpitOverlayMsgDedupTest_" + Guid.NewGuid().ToString("N"));
        var ideDir = Path.Combine(tempRoot, "antigravity");
        var cliDir = Path.Combine(tempRoot, "antigravity-cli");
        var cacheFile = Path.Combine(tempRoot, "token-cache-v3.json");

        Directory.CreateDirectory(Path.Combine(ideDir, "conversations"));

        try
        {
            var now = DateTimeOffset.UtcNow;
            long baseSec = (now.ToUnixTimeSeconds() / 60) * 60 - 3600;
            var isoNow = now.ToString("yyyy-MM-dd HH:mm:ss+00:00");

            const string rootId = "aaaa1111-0000-0000-0000-000000000001";
            const string forkId = "bbbb2222-0000-0000-0000-000000000002";
            const string orphanForkId = "cccc3333-0000-0000-0000-000000000003";

            var summariesDb = Path.Combine(ideDir, "conversation_summaries.db");
            CreateSummariesDb(summariesDb, new[]
            {
                (rootId, "Root Chat", "", 6, isoNow, "[\"file:///D:/Work/Repo\"]", "IDE", "", "", 0, ""),
                (forkId, "Forked Chat", "", 3, isoNow, "[\"file:///D:/Work/Repo\"]", "IDE", "", "", 0, ""),
                (orphanForkId, "Orphan Fork", "", 2, isoNow, "[\"file:///D:/Work/Repo\"]", "IDE", "", "", 0, ""),
            });

            using (var db = WinSqlite3.Database.OpenReadWriteCreate(summariesDb))
            {
                db.Execute("CREATE TABLE conversation_parents (conversation_id TEXT PRIMARY KEY, parent_id TEXT NOT NULL);");
                using var ins = db.Prepare("INSERT INTO conversation_parents (conversation_id, parent_id) VALUES (?1, ?2);");
                ins.BindText(1, forkId);
                ins.BindText(2, rootId);
                ins.StepDone();
            }

            // Root has msg-1 (duplicated inside same DB), msg-2, and two legacy calls without message_id
            CreateConversationDb(
                Path.Combine(ideDir, "conversations", rootId + ".db"),
                rootId,
                sourceCode: 22,
                workspaceUri: "file:///D:/Work/Repo",
                stepSec: baseSec,
                calls: new (long, string, long, long, long, long, string?)[]
                {
                    (1525L, "Gemini 4 Hydrogen (High)", 1_000L, 100L, 200L, 5_000L, "msg-1"),
                    (1525L, "Gemini 4 Hydrogen (High)", 1_000L, 100L, 200L, 5_000L, "msg-1"),
                    (1525L, "Gemini 4 Hydrogen (High)", 2_000L, 100L, 300L, 6_000L, "msg-2"),
                    (1525L, "Gemini 4 Hydrogen (High)", 500L, 10L, 20L, 1_000L, null),
                    (1525L, "Gemini 4 Hydrogen (High)", 500L, 10L, 20L, 1_000L, null),
                });

            // Fork (linked via conversation_parents) inherits msg-1 & msg-2 and adds msg-3 in the same minute as msg-2
            CreateConversationDb(
                Path.Combine(ideDir, "conversations", forkId + ".db"),
                forkId,
                sourceCode: 22,
                workspaceUri: "file:///D:/Work/Repo",
                stepSec: baseSec + 20,
                calls: new (long, string, long, long, long, long, string?)[]
                {
                    (1525L, "Gemini 4 Hydrogen (High)", 1_000L, 100L, 200L, 5_000L, "msg-1"),
                    (1525L, "Gemini 4 Hydrogen (High)", 2_000L, 100L, 300L, 6_000L, "msg-2"),
                    (1525L, "Gemini 4 Hydrogen (High)", 3_000L, 150L, 400L, 8_000L, "msg-3"),
                });

            // Later fork without conversation_parents link containing only inherited turns
            CreateConversationDb(
                Path.Combine(ideDir, "conversations", orphanForkId + ".db"),
                orphanForkId,
                sourceCode: 22,
                workspaceUri: "file:///D:/Work/Repo",
                stepSec: baseSec + 1800,
                calls: new (long, string, long, long, long, long, string?)[]
                {
                    (1525L, "Gemini 4 Hydrogen (High)", 1_000L, 100L, 200L, 5_000L, "msg-1"),
                    (1525L, "Gemini 4 Hydrogen (High)", 2_000L, 100L, 300L, 6_000L, "msg-2"),
                });

            long expectedTotal =
                (1_000L + 100L + 200L + 5_000L) +
                (2_000L + 100L + 300L + 6_000L) +
                2L * (500L + 10L + 20L + 1_000L) +
                (3_000L + 150L + 400L + 8_000L);

            var scanner = new TokenUsageScanner(cacheFile);
            var cold = scanner.Scan(ideDir, cliDir, forceRescan: false, customT3Dirs: Array.Empty<string>());
            AssertEqual(cold.CacheMisses, 3, "Cold scan misses 3 DBs");
            AssertEqual(cold.Sessions.Count, 3, "3 sessions scanned");

            void AssertDeduplicatedReport(TokenScanReport r, string phase)
            {
                var rootRow = r.Sessions.First(s => s.ConversationId == rootId);
                var forkRow = r.Sessions.First(s => s.ConversationId == forkId);
                var orphanRow = r.Sessions.First(s => s.ConversationId == orphanForkId);

                AssertEqual(rootRow.Buckets.Sum(b => b.CallCount), 4, $"{phase}: root keeps 2 unique msg_id + 2 legacy turns");
                AssertEqual(forkRow.Buckets.Sum(b => b.CallCount), 1, $"{phase}: fork keeps only incremental msg-3");
                AssertEqual(forkRow.Buckets.Sum(b => b.TotalTokens), 11_550L, $"{phase}: fork keeps only msg-3 tokens");
                AssertEqual(forkRow.Surface, SessionSurfaceKind.VsCode, $"{phase}: fork remains top-level VsCode session, not Subagent");
                Assert(forkRow.ParentConversationId is null, $"{phase}: fork ParentConversationId remains null");

                AssertEqual(orphanRow.Buckets.Count, 0, $"{phase}: orphan fork with only inherited turns has 0 buckets");
                AssertEqual(orphanRow.DataState, SessionDataState.EmptySession, $"{phase}: orphan fork becomes EmptySession");

                AssertEqual(r.Sessions.Sum(s => s.Buckets.Sum(b => b.CallCount)), 5, $"{phase}: total deduplicated turns == 5");
                AssertEqual(r.Sessions.Sum(s => s.Buckets.Sum(b => b.TotalTokens)), expectedTotal, $"{phase}: total deduplicated tokens match");
            }

            AssertDeduplicatedReport(cold, "Cold scan");

            // Warm disk cache reload (v3) must preserve exact deduplication across conversations
            scanner.ReleaseMemoryCache();
            var warm = scanner.Scan(ideDir, cliDir, forceRescan: false, customT3Dirs: Array.Empty<string>());
            AssertEqual(warm.CacheHits, 3, "Warm v3 cache hits all 3 DBs");
            AssertEqual(warm.CacheMisses, 0, "Warm v3 cache 0 misses");
            AssertDeduplicatedReport(warm, "Warm v3 cache");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestDualStoreScannerAndAggregator()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "CockpitOverlayDualScanTest_" + Guid.NewGuid().ToString("N"));
        var ideDir = Path.Combine(tempRoot, "antigravity");
        var cliDir = Path.Combine(tempRoot, "antigravity-cli");
        var cacheFile = Path.Combine(tempRoot, "token-cache.json");

        Directory.CreateDirectory(Path.Combine(ideDir, "conversations"));
        Directory.CreateDirectory(Path.Combine(cliDir, "conversations"));

        try
        {
            var now = DateTimeOffset.UtcNow;
            long nowSec = now.ToUnixTimeSeconds();
            var isoNow = now.ToString("yyyy-MM-dd HH:mm:ss+00:00");

            const string ideConvId = "11111111-aaaa-bbbb-cccc-000000000001";
            const string cliConvId = "22222222-aaaa-bbbb-cccc-000000000002";
            const string subConvId = "33333333-aaaa-bbbb-cccc-000000000003";
            const string emptyCliId = "44444444-aaaa-bbbb-cccc-000000000004";

            // IDE conversation_summaries.db has IDE session + synced CLI sessions with empty title (just like real Antigravity!)
            CreateSummariesDb(Path.Combine(ideDir, "conversation_summaries.db"), new[]
            {
                (ideConvId, "IDE Feature Work", "", 10, isoNow, "[\"file:///d%3A/Programming/Go/BUNKR\"]", "", "", "", 0, ""),
                (cliConvId, "", "Raw CLI preview", 8, isoNow, "[\"file:///D:/Programming/Go/BUNKR\"]", "CORTEX_TRAJECTORY_SOURCE_CLI", "", "", 0, ""),
                (subConvId, "", "", 5, isoNow, "[\"file:///D:/Programming/Go/BUNKR\"]", "CORTEX_TRAJECTORY_SOURCE_CLI", "research", cliConvId, 1, ""),
                (emptyCliId, "", "", 0, "0001-01-01 00:00:00+00:00", "[\"file:///C:/Users/Test\"]", "CORTEX_TRAJECTORY_SOURCE_CLI", "", "", 0, ""),
            });

            // CLI conversation_summaries.db holds the real CLI title!
            CreateSummariesDb(Path.Combine(cliDir, "conversation_summaries.db"), new[]
            {
                (cliConvId, "Pixel Art Scene Asset Redesign", "Raw CLI preview", 8, isoNow, "[\"file:///D:/Programming/Go/BUNKR\"]", "", "", "", 0, ""),
                (subConvId, "", "", 5, isoNow, "[\"file:///D:/Programming/Go/BUNKR\"]", "", "research", cliConvId, 1, ""),
                (emptyCliId, "", "", 0, "0001-01-01 00:00:00+00:00", "[\"file:///C:/Users/Test\"]", "", "", "", 0, ""),
            });

            // IDE .db in antigravity/conversations
            CreateConversationDb(
                Path.Combine(ideDir, "conversations", ideConvId + ".db"),
                ideConvId,
                sourceCode: 22,
                workspaceUri: "file:///d:/Programming/Go/BUNKR",
                stepSec: nowSec - 3600,
                calls: new[]
                {
                    (1525L, "Gemini 4 Hydrogen (High)", 100_000L, 1_000L, 4_000L, 500_000L),
                });

            // CLI .db + Subagent .db + Empty .db in antigravity-cli/conversations
            CreateConversationDb(
                Path.Combine(cliDir, "conversations", cliConvId + ".db"),
                cliConvId,
                sourceCode: 17,
                workspaceUri: "file:///D:/Programming/Go/BUNKR",
                stepSec: nowSec - 1800,
                calls: new[]
                {
                    (1533L, "Gemini 4 Neon (Medium)", 50_000L, 500L, 2_000L, 200_000L),
                });

            CreateConversationDb(
                Path.Combine(cliDir, "conversations", subConvId + ".db"),
                subConvId,
                sourceCode: 17,
                workspaceUri: "file:///D:/Programming/Go/BUNKR",
                stepSec: nowSec - 1200,
                calls: new[]
                {
                    (1437L, "Gemini 4 Carbon (Medium)", 20_000L, 300L, 800L, 80_000L),
                });

            CreateConversationDb(
                Path.Combine(cliDir, "conversations", emptyCliId + ".db"),
                emptyCliId,
                sourceCode: 17,
                workspaceUri: "file:///C:/Users/Test",
                stepSec: nowSec - 600,
                calls: Array.Empty<(long, string, long, long, long, long)>());

            var scanner = new TokenUsageScanner(cacheFile);

            // First scan: 4 cache misses
            var report1 = scanner.Scan(ideDir, cliDir, forceRescan: false, customT3Dirs: Array.Empty<string>());
            AssertEqual(report1.DbFilesChecked, 4, "All 4 DBs across IDE + CLI checked");
            AssertEqual(report1.CacheMisses, 4, "First scan misses cache");
            AssertEqual(report1.CacheHits, 0, "First scan 0 cache hits");

            // Second scan: 4 cache hits!
            var report2 = scanner.Scan(ideDir, cliDir, forceRescan: false, customT3Dirs: Array.Empty<string>());
            AssertEqual(report2.CacheHits, 4, "Second scan hits disk/memory cache");
            AssertEqual(report2.CacheMisses, 0, "Second scan 0 cache misses");

            // Aggregate with flat sessions (HideEmptySessions = true, GroupSubagents = false)
            var snap = TokenUsageAggregator.Build(report2, new TokenDashboardFilter { PeriodDays = 30, HideEmptySessions = true, GroupSubagents = false });
            AssertEqual(snap.MatchingSessionCount, 3, "Empty 0-turn CLI session hidden by default");
            AssertEqual(snap.TotalTurnCount, 3, "3 total LLM turns across IDE + CLI + Subagent");
            AssertEqual(snap.InputTokens, 170_000L, "Merged InputTokens (100k + 50k + 20k)");
            AssertEqual(snap.ThinkingTokens, 1_800L, "Merged ThinkingTokens (1000 + 500 + 300)");
            AssertEqual(snap.OutputTokens, 6_800L, "Merged OutputTokens (4000 + 2000 + 800)");
            AssertEqual(snap.CacheReadTokens, 780_000L, "Merged CacheReadTokens");

            // Both IDE and CLI BUNKR sessions must merge into a single BUNKR workspace row!
            AssertEqual(snap.Workspaces.Count, 1, "Single merged BUNKR workspace");
            AssertEqual(snap.Workspaces[0].Name, "BUNKR", "Workspace name");
            AssertEqual(snap.Workspaces[0].SessionCount, 3, "3 BUNKR sessions");

            // CLI session title was recovered from antigravity-cli/conversation_summaries.db and has real model (not Unknown!)
            var cliRow = snap.Sessions.First(s => s.ConversationId == cliConvId);
            AssertEqual(cliRow.Title, "Pixel Art Scene Asset Redesign", "Recovered CLI title");
            AssertEqual(cliRow.Surface, SessionSurfaceKind.Cli, "CLI surface classified");
            AssertEqual(cliRow.PrimaryModelLabel, "Gemini 4 Neon (Medium)", "CLI model resolved");

            // Subagent classified properly with non-zero tokens!
            var subSurface = snap.Surfaces.First(s => s.Surface == SessionSurfaceKind.Subagent);
            AssertEqual(subSurface.SessionCount, 1, "1 Subagent session");
            AssertEqual(subSurface.TotalTokens, 101_100L, "Subagent tokens counted");

            // Efficiency metrics, 365-day heatmap, per-session model breakdown & SpecificDayLocal cross-filter
            Assert(snap.CacheHitPercent > 80.0 && snap.CacheHitPercent < 85.0, "CacheHitPercent calculated");
            Assert(snap.AvgCostPerTurnUsd > 0.0, "AvgCostPerTurnUsd calculated");
            Assert(snap.Heatmap.ActiveDaysCount >= 1, "Heatmap has active days");
            Assert(snap.Heatmap.PeakDayTokens >= 605_000L, "Heatmap PeakDayTokens");
            Assert(snap.Heatmap.Cells.Any(c => !c.IsOutOfRange && c.IntensityLevel == 4), "Heatmap peak cell level 4");
            AssertEqual(cliRow.ModelBreakdowns.Count, 1, "Session ModelBreakdowns populated");
            AssertEqual(cliRow.ModelBreakdowns[0].ModelDisplayName, "Gemini 4 Neon (Medium)", "Session breakdown model");

            var peakDay = snap.Heatmap.PeakDateLocal!.Value;
            var snapDay = TokenUsageAggregator.Build(report2, new TokenDashboardFilter
            {
                PeriodDays = 30,
                SpecificDayLocal = peakDay,
                HideEmptySessions = true,
            });
            AssertEqual(snapDay.ChartPoints.Count, 24, "SpecificDayLocal zooms chart into 24 hourly buckets");
            AssertEqual(snapDay.TotalTokens, snap.Heatmap.PeakDayTokens, "SpecificDayLocal matches peak day tokens");

            // Unchecking HideEmptySessions reveals empty session with clear label (never 'Unknown')
            var snapWithEmpty = TokenUsageAggregator.Build(report2, new TokenDashboardFilter { PeriodDays = 30, HideEmptySessions = false, GroupSubagents = false });
            AssertEqual(snapWithEmpty.MatchingSessionCount, 4, "4 sessions when HideEmptySessions=false");
            var emptyRow = snapWithEmpty.Sessions.First(s => s.ConversationId == emptyCliId);
            AssertEqual(emptyRow.PrimaryModelLabel, "— (пустая)", "Empty session clearly labeled");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestSubagentGroupingTree()
    {
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var parentId = "parent-11111111";
        var child1Id = "child-22222222";
        var grandChildId = "grand-33333333";
        var orphanSubId = "orphan-44444444";

        var sessions = new List<SessionUsageEntry>
        {
            new(
                ConversationId: parentId,
                Title: "Main feature task",
                WorkspaceName: "CockpitOverlay",
                WorkspacePath: @"D:\Programming\CCharp\CockpitOverlay",
                Surface: SessionSurfaceKind.VsCode,
                IsCliBacking: false,
                DataState: SessionDataState.SqliteExact,
                AgentName: null,
                ParentConversationId: null,
                GroupId: null,
                StepCount: 10,
                CreatedAtMs: nowMs - 60_000,
                LastModifiedAtMs: nowMs - 30_000,
                Buckets: new[]
                {
                    new GenerationTurnBucket(nowMs - 40_000, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 2, 10_000, 1_000, 2_000, 50_000, 0),
                }),
            new(
                ConversationId: child1Id,
                Title: "Researcher subagent",
                WorkspaceName: "CockpitOverlay",
                WorkspacePath: @"D:\Programming\CCharp\CockpitOverlay",
                Surface: SessionSurfaceKind.Subagent,
                IsCliBacking: false,
                DataState: SessionDataState.SqliteExact,
                AgentName: "research",
                ParentConversationId: parentId,
                GroupId: null,
                StepCount: 4,
                CreatedAtMs: nowMs - 50_000,
                LastModifiedAtMs: nowMs - 20_000,
                Buckets: new[]
                {
                    new GenerationTurnBucket(nowMs - 25_000, "Gemini 4 Carbon (Medium)", "Gemini 4 Carbon (Medium)", "Google Gemini", 1, 5_000, 500, 1_000, 20_000, 0),
                }),
            new(
                ConversationId: grandChildId,
                Title: "Nested helper worker",
                WorkspaceName: "CockpitOverlay",
                WorkspacePath: @"D:\Programming\CCharp\CockpitOverlay",
                Surface: SessionSurfaceKind.Swarm,
                IsCliBacking: false,
                DataState: SessionDataState.SqliteExact,
                AgentName: "worker-1",
                ParentConversationId: child1Id,
                GroupId: "swarm-1",
                StepCount: 3,
                CreatedAtMs: nowMs - 45_000,
                LastModifiedAtMs: nowMs - 10_000,
                Buckets: new[]
                {
                    new GenerationTurnBucket(nowMs - 15_000, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 1, 4_000, 200, 800, 10_000, 0),
                }),
            new(
                ConversationId: orphanSubId,
                Title: "Orphan subagent",
                WorkspaceName: "CockpitOverlay",
                WorkspacePath: @"D:\Programming\CCharp\CockpitOverlay",
                Surface: SessionSurfaceKind.Subagent,
                IsCliBacking: false,
                DataState: SessionDataState.SqliteExact,
                AgentName: "browser",
                ParentConversationId: "missing-parent-9999",
                GroupId: null,
                StepCount: 2,
                CreatedAtMs: nowMs - 35_000,
                LastModifiedAtMs: nowMs - 5_000,
                Buckets: new[]
                {
                    new GenerationTurnBucket(nowMs - 5_000, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 1, 2_000, 100, 400, 5_000, 0),
                }),
        };

        var report = new TokenScanReport(
            IdeDataDir: "ide",
            CliDataDir: "cli",
            IdeDirExists: true,
            CliDirExists: false,
            DbFilesChecked: 4,
            CacheHits: 0,
            CacheMisses: 4,
            DurationMs: 1,
            SyncedAt: DateTimeOffset.UtcNow,
            Sessions: sessions);

        // Grouped mode: parent absorbs both direct child and grandchild; orphan stays top-level
        var grouped = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 30, GroupSubagents = true });
        AssertEqual(grouped.Sessions.Count, 2, "2 top-level rows in grouped mode (parent + orphan)");

        var parentRow = grouped.Sessions.First(s => s.ConversationId == parentId);
        AssertEqual(parentRow.ChildCount, 2, "Parent contains child and grandchild");
        AssertEqual(parentRow.TurnCount, 4, "Grouped TurnCount sums parent + children");
        AssertEqual(parentRow.OwnTurnCount, 2, "OwnTurnCount preserves parent turns");
        AssertEqual(parentRow.TotalTokens, 104_500L, "Grouped TotalTokens = 63000 + 26500 + 15000");
        AssertEqual(parentRow.OwnTotalTokens, 63_000L, "OwnTotalTokens preserves parent total");
        AssertEqual(parentRow.ModelBreakdowns.Count, 2, "Merged model breakdowns include child model");
        AssertEqual(parentRow.UpdatedAtMs, nowMs - 10_000, "Grouped UpdatedAtMs takes latest child timestamp");

        // Search by child agent name still matches parent group
        var byChildSearch = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 30, GroupSubagents = true, SearchQuery = "worker-1" });
        AssertEqual(byChildSearch.Sessions.Count, 1, "Search by child agent matches parent row");
        AssertEqual(byChildSearch.Sessions[0].ConversationId, parentId, "Matched row is parent");

        // Flat mode shows all 4 rows separately
        var flat = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 30, GroupSubagents = false });
        AssertEqual(flat.Sessions.Count, 4, "4 rows in flat mode");

        // Filtering explicitly by Subagent surface keeps subagents visible (does not hide them under parents)
        var onlySub = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 30, GroupSubagents = true, Surface = SessionSurfaceKind.Subagent });
        AssertEqual(onlySub.Sessions.Count, 2, "Subagent surface filter shows both subagents flat");
    }

    private static void TestGenerationSpeedAndTtft()
    {
        // 1. Parse field 11 (TTFT) and field 12 (stream duration) from gen_metadata protobuf
        var usageMsg = ProtoConcat(
            ProtoVarint(1, 1533),
            ProtoVarint(2, 5000),
            ProtoVarint(3, 2105),
            ProtoVarint(6, 24),
            ProtoVarint(9, 613),
            ProtoVarint(10, 1492));
        var ttftDur = ProtoConcat(ProtoVarint(1, 5), ProtoVarint(2, 307_235_200));      // 5307 ms
        var streamDur = ProtoConcat(ProtoVarint(1, 12), ProtoVarint(2, 781_160_000));   // 12781 ms

        var genInfo = ProtoConcat(
            ProtoVarint(3, 1533),
            ProtoBytes(4, usageMsg),
            ProtoBytes(11, ttftDur),
            ProtoBytes(12, streamDur),
            ProtoString(21, "Gemini 4 Neon (Medium)"));

        var topBlob = ProtoConcat(ProtoBytes(2, new byte[] { 24 }), ProtoBytes(1, genInfo));
        Assert(TokenUsageScanner.TryParseGenMetadata(topBlob, out var parsed), "TryParseGenMetadata with durations");
        AssertEqual(parsed.TtftMs, 5307L, "Parsed TTFT ms");
        AssertEqual(parsed.StreamDurationMs, 12781L, "Parsed StreamDuration ms");

        // 2. Weighted speed & TTFT aggregation across days, models, sessions & grouped subagents
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.FromHours(3));
        long day1Ms = new DateTimeOffset(2026, 12, 1, 14, 0, 0, TimeSpan.FromHours(3)).ToUnixTimeMilliseconds();
        long day2Ms = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.FromHours(3)).ToUnixTimeMilliseconds();

        var sessions = new List<SessionUsageEntry>
        {
            new(
                ConversationId: "sess-parent",
                Title: "Main Session",
                WorkspaceName: "Repo",
                WorkspacePath: @"D:\Repo",
                Surface: SessionSurfaceKind.VsCode,
                IsCliBacking: false,
                DataState: SessionDataState.SqliteExact,
                AgentName: null,
                ParentConversationId: null,
                GroupId: null,
                StepCount: 6,
                CreatedAtMs: day1Ms,
                LastModifiedAtMs: day2Ms,
                Buckets: new[]
                {
                    // Day 1: 1000 gen tokens in 5s stream (200 tok/s), TTFT 5s => E2E 100 tok/s
                    new GenerationTurnBucket(day1Ms, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini",
                        CallCount: 1, InputTokens: 5000, ThinkingTokens: 400, OutputTokens: 600, CacheReadTokens: 10_000, CacheWriteTokens: 0,
                        TtftMs: 5_000, StreamDurationMs: 5_000, TimedCallCount: 1, TimedGeneratedTokens: 1_000),
                    // Day 2: 2000 gen tokens in 20s stream (100 tok/s), TTFT 10s => E2E 66.7 tok/s
                    new GenerationTurnBucket(day2Ms, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini",
                        CallCount: 1, InputTokens: 5000, ThinkingTokens: 500, OutputTokens: 1500, CacheReadTokens: 10_000, CacheWriteTokens: 0,
                        TtftMs: 10_000, StreamDurationMs: 20_000, TimedCallCount: 1, TimedGeneratedTokens: 2_000),
                }),
            new(
                ConversationId: "sess-child",
                Title: "Child Subagent",
                WorkspaceName: "Repo",
                WorkspacePath: @"D:\Repo",
                Surface: SessionSurfaceKind.Subagent,
                IsCliBacking: false,
                DataState: SessionDataState.SqliteExact,
                AgentName: "research",
                ParentConversationId: "sess-parent",
                GroupId: null,
                StepCount: 2,
                CreatedAtMs: day2Ms,
                LastModifiedAtMs: day2Ms,
                Buckets: new[]
                {
                    // Day 2 child: 3000 gen tokens in 10s stream (300 tok/s), TTFT 3s
                    new GenerationTurnBucket(day2Ms, "Gemini 4 Hydrogen (High)", "Gemini 4 Hydrogen (High)", "Google Gemini",
                        CallCount: 1, InputTokens: 2000, ThinkingTokens: 1000, OutputTokens: 2000, CacheReadTokens: 5_000, CacheWriteTokens: 0,
                        TtftMs: 3_000, StreamDurationMs: 10_000, TimedCallCount: 1, TimedGeneratedTokens: 3_000),
                }),
        };

        var report = new TokenScanReport("ide", "cli", true, false, 2, 0, 2, 1, now, sessions);
        var snap = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 7, GroupSubagents = true }, nowOverride: now);

        // Total weighted: 6000 gen tokens / 35s stream = 171.428 tok/s; E2E = 6000 / (18s + 35s) = 113.207 tok/s; avg TTFT = 18s / 3 = 6.0s
        Assert(Math.Abs(snap.AvgTokensPerSecond - (6000.0 / 35.0)) < 0.05, $"Snapshot AvgTokensPerSecond expected ~171.43, got {snap.AvgTokensPerSecond}");
        Assert(Math.Abs(snap.AvgE2ETokensPerSecond - (6000.0 / 53.0)) < 0.05, $"Snapshot AvgE2ETokensPerSecond expected ~113.21, got {snap.AvgE2ETokensPerSecond}");
        Assert(Math.Abs(snap.AvgTtftSeconds - 6.0) < 0.01, $"Snapshot AvgTtftSeconds expected 6.0, got {snap.AvgTtftSeconds}");

        // Model speeds
        var neon = snap.Models.First(m => m.ModelDisplayName == "Gemini 4 Neon (Medium)");
        Assert(Math.Abs(neon.TokensPerSecond - 120.0) < 0.05, $"Neon weighted speed = 3000 / 25s = 120 tok/s, got {neon.TokensPerSecond}");
        Assert(Math.Abs(neon.AvgTtftSeconds - 7.5) < 0.01, $"Neon avg TTFT = 15s / 2 = 7.5s, got {neon.AvgTtftSeconds}");

        var hydrogen = snap.Models.First(m => m.ModelDisplayName == "Gemini 4 Hydrogen (High)");
        Assert(Math.Abs(hydrogen.TokensPerSecond - 300.0) < 0.05, $"Hydrogen speed = 300 tok/s, got {hydrogen.TokensPerSecond}");

        // Grouped session absorbs child timing
        AssertEqual(snap.Sessions.Count, 1, "Grouped into 1 parent session");
        var parentRow = snap.Sessions[0];
        Assert(Math.Abs(parentRow.TokensPerSecond - (6000.0 / 35.0)) < 0.05, "Grouped parent session speed includes child");
        Assert(Math.Abs(parentRow.AvgTtftSeconds - 6.0) < 0.01, "Grouped parent session TTFT includes child");

        // Daily chart buckets carry per-day weighted speeds & TTFT!
        var ptDay1 = snap.ChartPoints.First(p => p.BucketStartLocal.Date == new DateTime(2026, 12, 1));
        var ptDay2 = snap.ChartPoints.First(p => p.BucketStartLocal.Date == new DateTime(2026, 12, 2));
        Assert(Math.Abs(ptDay1.GetMetricValue(ChartMetricKind.TokensPerSecond) - 200.0) < 0.05, "Day 1 chart speed = 200 tok/s");
        Assert(Math.Abs(ptDay1.GetMetricValue(ChartMetricKind.AvgTtftSeconds) - 5.0) < 0.01, "Day 1 chart TTFT = 5.0s");
        Assert(Math.Abs(ptDay2.GetMetricValue(ChartMetricKind.TokensPerSecond) - (5000.0 / 30.0)) < 0.05, "Day 2 chart speed = 5000 / 30s = 166.7 tok/s");
        Assert(Math.Abs(ptDay2.GetMetricValue(ChartMetricKind.AvgTtftSeconds) - 6.5) < 0.01, "Day 2 chart TTFT = 13s / 2 = 6.5s");

        // Heatmap cells also carry per-day speed & TTFT
        var hmDay1 = snap.Heatmap.Cells.First(c => c.DateLocal.Date == new DateTime(2026, 12, 1));
        Assert(Math.Abs(hmDay1.TokensPerSecond - 200.0) < 0.05, "Heatmap Day 1 speed = 200 tok/s");
        Assert(Math.Abs(hmDay1.AvgTtftSeconds - 5.0) < 0.01, "Heatmap Day 1 TTFT = 5.0s");
    }

    private static void TestActiveSessionContextMonitor()
    {
        AssertEqual(TokenPricing.GetContextWindowTokens("Gemini 4 Neon (Medium)", "Google Gemini"), 1_000_000L, "Gemini 1M window");
        AssertEqual(TokenPricing.GetContextWindowTokens("Claude Sonnet 4.5", "Anthropic Claude"), 200_000L, "Claude 200K window");
        AssertEqual(TokenPricing.GetContextWindowTokens("GPT-5", "OpenAI"), 400_000L, "OpenAI 400K window");
        AssertEqual(TokenPricing.GetContextWindowTokens("GPT-5.2", "OpenAI"), 400_000L, "GPT-5.2 400K window");
        AssertEqual(TokenPricing.GetContextWindowTokens("GPT-5.3 Codex", "OpenAI"), 400_000L, "GPT-5.3 Codex 400K window");
        AssertEqual(TokenPricing.GetContextWindowTokens("GPT-5.4 Mini", "OpenAI"), 400_000L, "GPT-5.4 Mini 400K window");
        AssertEqual(TokenPricing.GetContextWindowTokens("GPT-5.4 Nano", "OpenAI"), 400_000L, "GPT-5.4 Nano 400K window");
        AssertEqual(TokenPricing.GetContextWindowTokens("o4-mini", "OpenAI"), 400_000L, "o4-mini 400K window");
        AssertEqual(TokenPricing.GetContextWindowTokens("GPT-5.4", "OpenAI"), 1_050_000L, "GPT-5.4 1.05M window");
        AssertEqual(TokenPricing.GetContextWindowTokens("GPT-5.4 Pro", "OpenAI"), 1_050_000L, "GPT-5.4 Pro 1.05M window");
        AssertEqual(TokenPricing.GetContextWindowTokens("GPT-6.3 Astra", "OpenAI"), 1_050_000L, "GPT-6.3 Astra 1.05M window");
        AssertEqual(TokenPricing.GetContextWindowTokens("Astra 6.3", null), 1_050_000L, "Astra 6.3 1.05M window");
        AssertEqual(TokenPricing.GetContextWindowTokens("GPT-6.2 Sol", "OpenAI"), 1_050_000L, "GPT-6.2 Sol 1.05M window");
        AssertEqual(TokenPricing.GetContextWindowTokens("gpt-6.1-terra", "OpenAI"), 1_050_000L, "gpt-6.1-terra 1.05M window");
        AssertEqual(TokenPricing.GetContextWindowTokens("gpt-6-luna", "OpenAI"), 1_050_000L, "gpt-6-luna 1.05M window");
        AssertEqual(TokenUsageScanner.ResolveProviderName(0, "astra-6.3", "Astra 6.3"), "OpenAI", "Astra 6.3 resolves provider OpenAI");

        var cfgPath = Path.Combine(Path.GetTempPath(), $"cockpit-ctx-cfg-{Guid.NewGuid():N}.json");
        try
        {
            var cfg = OverlayConfig.Load(cfgPath);
            AssertEqual(cfg.ContextBar, true, "ContextBar defaults to true");
            cfg.ContextBar = false;
            cfg.Save(cfgPath);
            var reloaded = OverlayConfig.Load(cfgPath);
            AssertEqual(reloaded.ContextBar, false, "ContextBar persists false");
        }
        finally
        {
            try { File.Delete(cfgPath); } catch { }
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), $"cockpit-ctx-test-{Guid.NewGuid():N}");
        var ideDir = Path.Combine(tempRoot, "antigravity");
        var cliDir = Path.Combine(tempRoot, "antigravity-cli");
        Directory.CreateDirectory(Path.Combine(ideDir, "conversations"));
        Directory.CreateDirectory(Path.Combine(cliDir, "conversations"));

        try
        {
            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var mainId = "aaaaaaaa-1111-1111-1111-111111111111";
            var subId = "bbbbbbbb-2222-2222-2222-222222222222";

            CreateSummariesDb(Path.Combine(ideDir, "conversation_summaries.db"), new[]
            {
                (mainId, "Active IDE Session", "", 8, "2026-11-30 12:00:00Z", "[\"file:///D:/App\"]", "", "", "", 0, ""),
                (subId, "Fresh Subagent", "", 2, "2026-11-30 12:05:00Z", "[\"file:///D:/App\"]", "", "research", mainId, 1, ""),
            });

            var mainDb = Path.Combine(ideDir, "conversations", mainId + ".db");
            var subDb = Path.Combine(ideDir, "conversations", subId + ".db");

            CreateConversationDb(
                mainDb,
                mainId,
                sourceCode: 1,
                workspaceUri: "file:///D:/App",
                stepSec: nowSec - 120,
                calls: new[]
                {
                    (1533L, "Gemini 4 Neon (Medium)", 20_000L, 500L, 1_000L, 30_000L),
                    (1533L, "Gemini 4 Neon (Medium)", 50_000L, 800L, 1_500L, 100_000L),
                });

            CreateConversationDb(
                subDb,
                subId,
                sourceCode: 1,
                workspaceUri: "file:///D:/App",
                stepSec: nowSec - 30,
                calls: new[]
                {
                    (1533L, "Gemini 4 Neon (Medium)", 5_000L, 100L, 200L, 10_000L),
                });

            // Make subagent DB even newer than main DB — monitor must still pick main session!
            File.SetLastWriteTimeUtc(mainDb, DateTime.UtcNow.AddSeconds(-20));
            File.SetLastWriteTimeUtc(subDb, DateTime.UtcNow.AddSeconds(-2));

            var ctx = ActiveSessionContextMonitor.ScanLatestActiveSession(ideDir, cliDir, customT3Dirs: Array.Empty<string>());
            Assert(ctx is not null, "ActiveSessionContext must be detected");
            AssertEqual(ctx!.ConversationId, mainId, "Must skip subagent and select main session");
            AssertEqual(ctx.Title, "Active IDE Session", "Resolved session title");
            AssertEqual(ctx.ContextTokens, 150_000L, "Latest gen_metadata context = Input(50k) + CacheRead(100k)");
            AssertEqual(ctx.MaxContextTokens, 1_000_000L, "Gemini 1M limit");
            Assert(Math.Abs(ctx.FillPercent - 15.0) < 0.01, $"Expected ~15.0% fill, got {ctx.FillPercent}");
            AssertEqual(ctx.Surface, SessionSurfaceKind.VsCode, "Detected IDE surface");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestT3AcpStoreDiscoveryAndScanning()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cockpit-t3-test-{Guid.NewGuid():N}");
        var ideDir = Path.Combine(tempRoot, "antigravity");
        var cliDir = Path.Combine(tempRoot, "antigravity-cli");
        var t3ProvidersRoot = Path.Combine(tempRoot, "t3", "userdata", "providers", "antigravity");
        var t3AcpDir = Path.Combine(t3ProvidersRoot, "deadbeef1234", "antigravity-acp");
        var cacheFile = Path.Combine(tempRoot, "token-cache.json");

        Directory.CreateDirectory(Path.Combine(ideDir, "conversations"));
        Directory.CreateDirectory(Path.Combine(cliDir, "conversations"));
        Directory.CreateDirectory(Path.Combine(t3AcpDir, "conversations"));

        try
        {
            var discovered = TokenUsageScanner.DiscoverT3AcpDirectories(t3ProvidersRoot);
            AssertEqual(discovered.Count, 1, "Must discover 1 T3 antigravity-acp directory");
            AssertEqual(Path.GetFullPath(discovered[0]), Path.GetFullPath(t3AcpDir), "Discovered T3 ACP path matches");

            var now = DateTimeOffset.UtcNow;
            var nowSec = now.ToUnixTimeSeconds();
            var ideId = "11111111-1111-1111-1111-111111111111";
            var t3MainId = "22222222-2222-2222-2222-222222222222";
            var t3SubId = "33333333-3333-3333-3333-333333333333";

            CreateSummariesDb(Path.Combine(ideDir, "conversation_summaries.db"), new[]
            {
                (ideId, "IDE Task", "", 2, now.AddMinutes(-10).ToString("yyyy-MM-dd HH:mm:ss+00:00"), "[\"file:///D:/Work/Repo\"]", "", "", "", 0, ""),
            });

            CreateSummariesDb(Path.Combine(t3AcpDir, "conversation_summaries.db"), new[]
            {
                // Antigravity ACP syncs cloud summaries for IDE sessions too; only .db location marks T3
                (ideId, "IDE Task", "", 2, now.AddMinutes(-10).ToString("yyyy-MM-dd HH:mm:ss+00:00"), "[\"file:///D:/Work/Repo\"]", "", "", "", 0, ""),
                (t3MainId, "T3 Antigravity Session", "", 6, now.ToString("yyyy-MM-dd HH:mm:ss+00:00"), "[\"file:///D:/Work/Repo\"]", "CLI", "", "", 0, ""),
                (t3SubId, "T3 Worker", "", 2, now.ToString("yyyy-MM-dd HH:mm:ss+00:00"), "[\"file:///D:/Work/Repo\"]", "CLI", "research", t3MainId, 1, ""),
            });

            var ideDbPath = Path.Combine(ideDir, "conversations", ideId + ".db");
            var t3MainDbPath = Path.Combine(t3AcpDir, "conversations", t3MainId + ".db");
            var t3SubDbPath = Path.Combine(t3AcpDir, "conversations", t3SubId + ".db");

            CreateConversationDb(
                ideDbPath,
                ideId,
                sourceCode: 1,
                workspaceUri: "file:///D:/Work/Repo",
                stepSec: nowSec - 600,
                calls: new[]
                {
                    (1533L, "Gemini 4 Neon (Medium)", 10_000L, 100L, 200L, 40_000L),
                });

            CreateConversationDb(
                t3MainDbPath,
                t3MainId,
                sourceCode: 17,
                workspaceUri: "file:///D:/Work/Repo",
                stepSec: nowSec - 60,
                calls: new[]
                {
                    (1533L, "Gemini 4 Neon (Medium)", 80_000L, 500L, 1_500L, 120_000L),
                });

            CreateConversationDb(
                t3SubDbPath,
                t3SubId,
                sourceCode: 17,
                workspaceUri: "file:///D:/Work/Repo",
                stepSec: nowSec - 20,
                calls: new[]
                {
                    (1533L, "Gemini 4 Neon (Medium)", 5_000L, 50L, 100L, 10_000L),
                });

            var scanner = new TokenUsageScanner(cacheFile);
            var report = scanner.Scan(ideDir, cliDir, forceRescan: false, customT3Dirs: discovered);
            AssertEqual(report.T3DirExists, true, "Report T3DirExists must be true");
            AssertEqual(report.T3DataDirs?.Count ?? 0, 1, "Report T3DataDirs count");
            AssertEqual(report.DbFilesChecked, 3, "IDE + T3 main + T3 sub DBs checked");

            var snap = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 30, HideEmptySessions = true, GroupSubagents = false });
            AssertEqual(snap.MatchingSessionCount, 3, "All 3 sessions included");

            var ideRow = snap.Sessions.First(s => s.ConversationId == ideId);
            AssertEqual(ideRow.Surface, SessionSurfaceKind.VsCode, "IDE session remains VsCode even when summary synced into T3 ACP summaries DB");

            var t3Row = snap.Sessions.First(s => s.ConversationId == t3MainId);
            AssertEqual(t3Row.Title, "T3 Antigravity Session", "T3 session title resolved");
            AssertEqual(t3Row.Surface, SessionSurfaceKind.T3, "T3 ACP main session classified as T3 even with CLI sourceCode=17");

            var t3SubRow = snap.Sessions.First(s => s.ConversationId == t3SubId);
            AssertEqual(t3SubRow.Surface, SessionSurfaceKind.Subagent, "T3 subagent still classified as Subagent");

            var t3SurfaceRow = snap.Surfaces.First(s => s.Surface == SessionSurfaceKind.T3);
            AssertEqual(t3SurfaceRow.Label, "T3 Code", "T3 surface label");
            AssertEqual(t3SurfaceRow.SessionCount, 1, "T3 surface session count");
            AssertEqual(t3SurfaceRow.TotalTokens, 202_000L, "T3 surface total tokens");

            var filteredT3 = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 30, Surface = SessionSurfaceKind.T3, GroupSubagents = true });
            AssertEqual(filteredT3.MatchingSessionCount, 1, "Surface filter T3 returns only T3 session");

            File.SetLastWriteTimeUtc(ideDbPath, DateTime.UtcNow.AddMinutes(-5));
            File.SetLastWriteTimeUtc(t3MainDbPath, DateTime.UtcNow.AddSeconds(-10));
            File.SetLastWriteTimeUtc(t3SubDbPath, DateTime.UtcNow.AddSeconds(-2));

            var ctx = ActiveSessionContextMonitor.ScanLatestActiveSession(ideDir, cliDir, customT3Dirs: discovered);
            Assert(ctx is not null, "ActiveSessionContext must pick up T3 session");
            AssertEqual(ctx!.ConversationId, t3MainId, "Must skip T3 subagent and pick newer T3 main session");
            AssertEqual(ctx.Surface, SessionSurfaceKind.T3, "ActiveSessionContext surface must be T3");
            AssertEqual(ctx.ContextTokens, 200_000L, "T3 context tokens = Input(80k) + CacheRead(120k)");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestTaskbarWidgetRenderOptimization()
    {
        var baseKey = TaskbarWidget.BuildRenderStateKey(
            scale: 1.25,
            light: false,
            hover: false,
            colorLevels: true,
            widgetStyle: OverlayConfig.WidgetStyleClassic,
            showIcon: false,
            showBarLabels: true,
            showBarPercent: false,
            barTimeAlign: OverlayConfig.BarTimeAlignLeft,
            widgetFont: null,
            fontScale: OverlayConfig.DefaultWidgetFontScale,
            paddingX: OverlayConfig.DefaultWidgetPaddingX,
            elementGap: OverlayConfig.DefaultWidgetGap,
            barWidth: OverlayConfig.DefaultWidgetBarWidth,
            barHeight: OverlayConfig.DefaultWidgetBarHeight,
            iconSize: OverlayConfig.DefaultWidgetIconSize,
            showQuota: true,
            fiveHourPercent: 85,
            fiveHourResetText: "3h12m",
            weeklyPercent: 60,
            weeklyResetText: "4d",
            isStale: false,
            drawContextBar: true,
            contextFillPermille: 425,
            offlineTitle: string.Empty,
            offlineSubtitle: string.Empty,
            offlineSubColorArgb: 0);

        AssertEqual(
            TaskbarWidget.DecideRenderAction(null, baseKey, 0, 0, 0, 0, 100, 1000, 140, 48),
            TaskbarWidget.RenderAction.FullRender,
            "First render without previous key must be FullRender");

        AssertEqual(
            TaskbarWidget.DecideRenderAction(baseKey, baseKey, 100, 1000, 140, 48, 100, 1000, 140, 48),
            TaskbarWidget.RenderAction.Skip,
            "Unchanged state and bounds must Skip");

        AssertEqual(
            TaskbarWidget.DecideRenderAction(baseKey, baseKey, 100, 1000, 140, 48, 132, 1000, 140, 48),
            TaskbarWidget.RenderAction.MoveOnly,
            "Changed X/Y with identical state and size must MoveOnly");

        AssertEqual(
            TaskbarWidget.DecideRenderAction(baseKey, baseKey, 100, 1000, 140, 48, 100, 1000, 144, 48),
            TaskbarWidget.RenderAction.FullRender,
            "Changed width must FullRender");

        var hoveredKey = baseKey with { Hover = true };
        var pctChangedKey = baseKey with { FiveHourPercent = 84 };
        var timeChangedKey = baseKey with { FiveHourResetText = "3h11m" };
        var ctxChangedKey = baseKey with { ContextFillPermille = 426 };
        var themeChangedKey = baseKey with { Light = true };
        var colorLevelsChangedKey = baseKey with { ColorLevels = false };
        var styleChangedKey = baseKey with { WidgetStyle = OverlayConfig.WidgetStyleBars };
        var iconChangedKey = baseKey with { ShowIcon = true };
        var barLabelsChangedKey = baseKey with { ShowBarLabels = false };
        var barPercentChangedKey = baseKey with { ShowBarPercent = true };
        var barTimeAlignChangedKey = baseKey with { BarTimeAlign = OverlayConfig.BarTimeAlignRight };
        var fontChangedKey = baseKey with { WidgetFont = "Cascadia Mono" };
        var fontScaleChangedKey = baseKey with { FontScaleMilli = 1150 };
        var paddingChangedKey = baseKey with { PaddingX = 14 };
        var gapChangedKey = baseKey with { ElementGap = 14 };
        var barWidthChangedKey = baseKey with { BarWidth = 60 };
        var barHeightChangedKey = baseKey with { BarHeightDeci = 65 };
        var iconSizeChangedKey = baseKey with { IconSize = 20 };

        foreach (var changed in new[]
        {
            hoveredKey, pctChangedKey, timeChangedKey, ctxChangedKey, themeChangedKey,
            colorLevelsChangedKey, styleChangedKey, iconChangedKey, barLabelsChangedKey, barPercentChangedKey, barTimeAlignChangedKey, fontChangedKey,
            fontScaleChangedKey, paddingChangedKey, gapChangedKey, barWidthChangedKey, barHeightChangedKey, iconSizeChangedKey
        })
        {
            AssertEqual(
                TaskbarWidget.DecideRenderAction(baseKey, changed, 100, 1000, 140, 48, 100, 1000, 140, 48),
                TaskbarWidget.RenderAction.FullRender,
                $"Changed visual state ({changed}) must trigger FullRender");
        }

        // QuotaBarColor checks for all ranges (dark/light) and colorLevels=false
        AssertEqual(TaskbarWidget.QuotaBarColor(80, true, false), Color.FromRgb(0x22, 0xC5, 0x5E), "QuotaBarColor >=50 dark");
        AssertEqual(TaskbarWidget.QuotaBarColor(80, true, true), Color.FromRgb(0x16, 0xA3, 0x4A), "QuotaBarColor >=50 light");
        AssertEqual(TaskbarWidget.QuotaBarColor(35, true, false), Color.FromRgb(0xFA, 0xCC, 0x15), "QuotaBarColor 20-49 dark");
        AssertEqual(TaskbarWidget.QuotaBarColor(35, true, true), Color.FromRgb(0xD9, 0x77, 0x06), "QuotaBarColor 20-49 light");
        AssertEqual(TaskbarWidget.QuotaBarColor(10, true, false), Color.FromRgb(0xF8, 0x51, 0x49), "QuotaBarColor <20 dark");
        AssertEqual(TaskbarWidget.QuotaBarColor(10, true, true), Color.FromRgb(0xDC, 0x26, 0x26), "QuotaBarColor <20 light");
        AssertEqual(TaskbarWidget.QuotaBarColor(10, false, false), Color.FromRgb(0x6E, 0x8B, 0xFF), "QuotaBarColor colorLevels=false dark");
        AssertEqual(TaskbarWidget.QuotaBarColor(10, false, true), Color.FromRgb(0x3B, 0x82, 0xF6), "QuotaBarColor colorLevels=false light");

        // Typeface caching & resolution
        var tf1 = TaskbarWidget.GetTypeface("Cascadia Mono", System.Windows.FontWeights.Normal);
        var tf2 = TaskbarWidget.GetTypeface("  Cascadia Mono ", System.Windows.FontWeights.Normal);
        var tfOther = TaskbarWidget.GetTypeface("Consolas", System.Windows.FontWeights.Normal);
        Assert(ReferenceEquals(tf1, tf2), "Same font and weight must reuse cached Typeface");
        Assert(!ReferenceEquals(tf1, tfOther), "Different fonts must return distinct Typeface instances");

        // Frozen Antigravity icon geometry
        Assert(TaskbarWidget.AntigravityIconGeometry is not null && TaskbarWidget.AntigravityIconGeometry.IsFrozen, "AntigravityIconGeometry must be non-null and frozen");

        var c1 = Color.FromRgb(0xF8, 0xFA, 0xFC);
        var b1 = TaskbarWidget.GetFrozenBrush(c1);
        var b2 = TaskbarWidget.GetFrozenBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
        Assert(b1.IsFrozen, "Cached brush must be frozen");
        Assert(ReferenceEquals(b1, b2), "Same color must reuse cached SolidColorBrush instance");

        Assert(Win32.TrimWorkingSet(), "Win32.TrimWorkingSet must succeed on current process");
    }

    private static void TestTaskbarWidgetFixedPosition()
    {
        // Screen 1920px wide, tray starts at 1620 (300px wide), widget width 120, relative offset = 40
        int xRel = TaskbarWidget.ComputeWidgetX(0, 1920, 1620, 120, 40, 1.0, fixedPosition: false);
        AssertEqual(xRel, 1460, "Relative anchor X");

        int fixedOff = TaskbarWidget.ConvertOffsetForAnchorMode(40, 1920, 1620, 1.0, toFixed: true);
        AssertEqual(fixedOff, 340, "Convert relative offset to fixed");
        AssertEqual(
            TaskbarWidget.ComputeWidgetX(0, 1920, 1620, 120, fixedOff, 1.0, fixedPosition: true),
            1460,
            "Fixed anchor X matches initial position");

        // Tray shrinks to 200px wide (trayLeft = 1720) -> fixed stays at 1460, relative shifts to 1560
        AssertEqual(
            TaskbarWidget.ComputeWidgetX(0, 1920, 1720, 120, fixedOff, 1.0, fixedPosition: true),
            1460,
            "Fixed position must not shift when tray shrinks");
        AssertEqual(
            TaskbarWidget.ComputeWidgetX(0, 1920, 1720, 120, 40, 1.0, fixedPosition: false),
            1560,
            "Relative position shifts when tray shrinks");

        // Tray expands far left (trayLeft = 1500) -> clamped to prevent overlap
        AssertEqual(
            TaskbarWidget.ComputeWidgetX(0, 1920, 1500, 120, fixedOff, 1.0, fixedPosition: true),
            1380,
            "Fixed position clamps against tray expansion");

        // Convert back to relative at trayLeft = 1720 -> keeps X = 1460
        int relBack = TaskbarWidget.ConvertOffsetForAnchorMode(fixedOff, 1920, 1720, 1.0, toFixed: false);
        AssertEqual(relBack, 140, "Convert fixed offset back to relative");
        AssertEqual(
            TaskbarWidget.ComputeWidgetX(0, 1920, 1720, 120, relBack, 1.0, fixedPosition: false),
            1460,
            "Converted relative offset preserves X");

        var (minRel, maxRel) = TaskbarWidget.DragOffsetBounds(0, 2560, 2200, 160, 1.25, fixedPosition: false);
        AssertEqual(minRel, 0, "Relative drag minOffset");
        AssertEqual(maxRel, (int)Math.Round((2200 - 160) / 1.25), "Relative drag maxOffset");

        var (minFix, maxFix) = TaskbarWidget.DragOffsetBounds(0, 2560, 2200, 160, 1.25, fixedPosition: true);
        AssertEqual(minFix, (int)Math.Round((2560 - 2200) / 1.25), "Fixed drag minOffset");
        AssertEqual(maxFix, (int)Math.Round((2560 - 160) / 1.25), "Fixed drag maxOffset");

        // Center horizontally on primary monitor (0..1920, tray=1620, width=120 -> centerX=900)
        int centerRel = TaskbarWidget.ComputeCenteredOffset(0, 1920, 1620, 120, 1.0, fixedPosition: false);
        AssertEqual(centerRel, 600, "Centered relative offset");
        AssertEqual(TaskbarWidget.ComputeWidgetX(0, 1920, 1620, 120, centerRel, 1.0, fixedPosition: false), 900, "Centered relative X");

        int centerFix = TaskbarWidget.ComputeCenteredOffset(0, 1920, 1620, 120, 1.0, fixedPosition: true);
        AssertEqual(centerFix, 900, "Centered fixed offset");
        AssertEqual(TaskbarWidget.ComputeWidgetX(0, 1920, 1620, 120, centerFix, 1.0, fixedPosition: true), 900, "Centered fixed X");

        // Secondary monitor to the left (-2560..0) at 1.25 DPI, clock at -100, width=160 -> centerX=-1360
        int secCenter = TaskbarWidget.ComputeCenteredOffset(-2560, 0, -100, 160, 1.25, fixedPosition: true);
        AssertEqual(TaskbarWidget.ComputeWidgetX(-2560, 0, -100, 160, secCenter, 1.25, fixedPosition: true), -1360, "Centered secondary monitor X");
    }

    private static void TestTokenUsageScannerReleaseMemoryCache()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "CockpitOverlayReleaseCache_" + Guid.NewGuid().ToString("N"));
        var ideDir = Path.Combine(tempRoot, "antigravity");
        var cliDir = Path.Combine(tempRoot, "antigravity-cli");
        var cacheFile = Path.Combine(tempRoot, "token-cache.json");
        Directory.CreateDirectory(Path.Combine(ideDir, "conversations"));
        Directory.CreateDirectory(Path.Combine(cliDir, "conversations"));

        try
        {
            var now = DateTimeOffset.UtcNow;
            var convId = "cccccccc-1111-2222-3333-444444444444";
            CreateSummariesDb(Path.Combine(ideDir, "conversation_summaries.db"), new[]
            {
                (convId, "Cache Release Test", "", 2, now.ToString("yyyy-MM-dd HH:mm:ss+00:00"), "[\"file:///D:/App\"]", "", "", "", 0, ""),
            });

            CreateConversationDb(
                Path.Combine(ideDir, "conversations", convId + ".db"),
                convId,
                sourceCode: 22,
                workspaceUri: "file:///D:/App",
                stepSec: now.ToUnixTimeSeconds() - 60,
                calls: new[]
                {
                    (1533L, "Gemini 4 Neon (Medium)", 10_000L, 200L, 400L, 50_000L),
                });

            var scanner = new TokenUsageScanner(cacheFile);
            Assert(!scanner.HasMemoryCache, "Before first Scan memoryCache is null");

            var first = scanner.Scan(ideDir, cliDir, forceRescan: false, customT3Dirs: Array.Empty<string>());
            AssertEqual(first.CacheMisses, 1, "First scan misses cache");
            Assert(scanner.HasMemoryCache, "After Scan memoryCache is populated");
            Assert(File.Exists(cacheFile), "Disk cache file is persisted");

            scanner.ReleaseMemoryCache();
            Assert(!scanner.HasMemoryCache, "ReleaseMemoryCache drops in-memory cache");
            Assert(File.Exists(cacheFile), "Disk cache file remains intact after ReleaseMemoryCache");

            var second = scanner.Scan(ideDir, cliDir, forceRescan: false, customT3Dirs: Array.Empty<string>());
            AssertEqual(second.CacheHits, 1, "Second scan reloads from disk cache with hit");
            AssertEqual(second.CacheMisses, 0, "Second scan has 0 cache misses");
            AssertEqual(second.Sessions.Count, 1, "Reloaded session count matches");
            Assert(scanner.HasMemoryCache, "memoryCache is repopulated after reloading from disk");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestTokenUsageProvidersAndFilter()
    {
        var tempScanner = new TokenUsageScanner(null);
        var defaultProviders = TokenUsageProviderCatalog.CreateDefaultProviders(tempScanner, () => null, () => null, includePi: false);
        AssertEqual(defaultProviders.Count, 3, "Default providers count without Pi (Antigravity, Codex, Claude)");
        AssertEqual(TokenUsageProviderCatalog.CountImplemented(defaultProviders), 3, "All 3 providers are implemented (Ready)");
        AssertEqual(defaultProviders[0].Descriptor.Kind, TokenProviderKind.Antigravity, "Provider 0 is Antigravity");
        AssertEqual(defaultProviders[0].Descriptor.Availability, TokenProviderAvailability.Ready, "Antigravity Ready");
        AssertEqual(defaultProviders[1].Descriptor.Kind, TokenProviderKind.Codex, "Provider 1 is Codex");
        AssertEqual(defaultProviders[1].Descriptor.Availability, TokenProviderAvailability.Ready, "Codex Ready");
        AssertEqual(defaultProviders[2].Descriptor.Kind, TokenProviderKind.Claude, "Provider 2 is Claude");
        AssertEqual(defaultProviders[2].Descriptor.Availability, TokenProviderAvailability.Ready, "Claude Ready");

        var withPiProviders = TokenUsageProviderCatalog.CreateDefaultProviders(tempScanner, () => null, () => null, includePi: true);
        AssertEqual(withPiProviders.Count, 4, "Default providers count with Pi (Antigravity, Codex, Claude, Pi)");
        AssertEqual(TokenUsageProviderCatalog.CountImplemented(withPiProviders), 4, "All 4 providers are implemented (Ready)");
        AssertEqual(withPiProviders[3].Descriptor.Kind, TokenProviderKind.Pi, "Provider 3 is Pi");
        AssertEqual(withPiProviders[3].Descriptor.Availability, TokenProviderAvailability.Ready, "Pi Ready");

        // Planned provider Scan must safely remain ComingSoon and return empty report
        var plannedCodex = new PlannedTokenUsageProvider(TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Codex));
        AssertEqual(plannedCodex.Descriptor.Availability, TokenProviderAvailability.ComingSoon, "PlannedTokenUsageProvider forces ComingSoon");
        var codexEmpty = plannedCodex.Scan(forceRescan: false);
        AssertEqual(codexEmpty.Sessions.Count, 0, "Planned provider scan returns 0 sessions");

        var reviewRate = TokenPricing.GetRate("codex-auto-review", "OpenAI");
        AssertEqual(reviewRate.InputPerMillion, 2.50, "codex-auto-review priced as OpenAI default");
        var o4MiniRate = TokenPricing.GetRate("o4-mini", "OpenAI");
        AssertEqual(o4MiniRate.InputPerMillion, 0.15, "o4-mini priced as OpenAI mini");

        // Multi-provider filtering and CacheSavingsUsd aggregation (Neon: $3.00 in, $0.15 cache read -> $2.85/1M saved)
        var now = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        long nowMs = now.ToUnixTimeMilliseconds();
        var sessions = new List<SessionUsageEntry>
        {
            new(
                ConversationId: "ag-1",
                Title: "Antigravity Task",
                WorkspaceName: "RepoA",
                WorkspacePath: @"D:\RepoA",
                Surface: SessionSurfaceKind.VsCode,
                IsCliBacking: false,
                DataState: SessionDataState.SqliteExact,
                AgentName: null,
                ParentConversationId: null,
                GroupId: null,
                StepCount: 4,
                CreatedAtMs: nowMs - 10_000,
                LastModifiedAtMs: nowMs - 5_000,
                Buckets: new[]
                {
                    new GenerationTurnBucket(nowMs - 5_000, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 1, 100_000, 1_000, 2_000, 2_000_000, 0),
                },
                Provider: TokenProviderKind.Antigravity),
            new(
                ConversationId: "cx-1",
                Title: "Codex Session",
                WorkspaceName: "RepoB",
                WorkspacePath: @"D:\RepoB",
                Surface: SessionSurfaceKind.Cli,
                IsCliBacking: true,
                DataState: SessionDataState.SqliteExact,
                AgentName: null,
                ParentConversationId: null,
                GroupId: null,
                StepCount: 2,
                CreatedAtMs: nowMs - 8_000,
                LastModifiedAtMs: nowMs - 2_000,
                Buckets: new[]
                {
                    new GenerationTurnBucket(nowMs - 2_000, "GPT-5", "GPT-5", "OpenAI", 1, 50_000, 0, 1_000, 1_000_000, 0),
                },
                Provider: TokenProviderKind.Codex),
        };

        var report = new TokenScanReport("ide", "cli", true, false, 2, 0, 2, 1, now, sessions);

        var allSnap = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 30, Provider = null }, nowOverride: now);
        AssertEqual(allSnap.MatchingSessionCount, 2, "Provider=null includes both sessions");
        // Gemini Neon 2M cache = $5.70 savings + OpenAI GPT-5 1M cache = $1.125 savings => $6.825
        Assert(Math.Abs(allSnap.CacheSavingsUsd - 6.825) < 0.005, $"Combined CacheSavingsUsd expected 6.825, got {allSnap.CacheSavingsUsd}");

        var agSnap = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 30, Provider = TokenProviderKind.Antigravity }, nowOverride: now);
        AssertEqual(agSnap.MatchingSessionCount, 1, "Provider=Antigravity filters to 1 session");
        AssertEqual(agSnap.AvailableModels.Count, 1, "Dropdown models filtered by provider");
        AssertEqual(agSnap.AvailableModels[0], "Gemini 4 Neon (Medium)", "Antigravity model kept");
        Assert(Math.Abs(agSnap.CacheSavingsUsd - 5.70) < 0.005, $"Antigravity CacheSavingsUsd expected 5.70, got {agSnap.CacheSavingsUsd}");

        var cxSnap = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 30, Provider = TokenProviderKind.Codex }, nowOverride: now);
        AssertEqual(cxSnap.MatchingSessionCount, 1, "Provider=Codex filters to 1 session");
        AssertEqual(cxSnap.Sessions[0].Provider, TokenProviderKind.Codex, "SessionUsageRow carries Provider");
        Assert(Math.Abs(cxSnap.CacheSavingsUsd - 1.125) < 0.005, $"Codex CacheSavingsUsd expected 1.125, got {cxSnap.CacheSavingsUsd}");

        // Model & Workspace CacheHitPercent, FormatWorkspaceDisplay, SliceHeatmap
        double expectedAgHit = 2_000_000 * 100.0 / 2_100_000;
        AssertEqual(agSnap.Models.Count, 1, "Antigravity model row count");
        Assert(Math.Abs(agSnap.Models[0].CacheHitPercent - expectedAgHit) < 0.01, $"Model CacheHitPercent mismatch: {agSnap.Models[0].CacheHitPercent}");
        AssertEqual(agSnap.Workspaces.Count, 1, "Antigravity workspace row count");
        Assert(Math.Abs(agSnap.Workspaces[0].CacheHitPercent - expectedAgHit) < 0.01, $"Workspace CacheHitPercent mismatch: {agSnap.Workspaces[0].CacheHitPercent}");

        var (wtName, isWt) = TokenUsageAggregator.FormatWorkspaceDisplay("t3-abc123", @"C:\Users\User\.t3\worktrees\CockpitOverlay\t3-abc123");
        AssertEqual(wtName, "CockpitOverlay", "T3 worktree resolves repo display name");
        AssertEqual(isWt, true, "T3 worktree sets IsWorktree=true");

        var (normName, isNormWt) = TokenUsageAggregator.FormatWorkspaceDisplay("CockpitOverlay", @"D:\Work\CockpitOverlay");
        AssertEqual(normName, "CockpitOverlay", "Normal workspace keeps name");
        AssertEqual(isNormWt, false, "Normal workspace sets IsWorktree=false");

        var slicedHm = TokenUsageAggregator.SliceHeatmap(agSnap.Heatmap, 26);
        AssertEqual(slicedHm.TotalWeeks, 26, "SliceHeatmap narrows to 26 weeks");
        Assert(slicedHm.Cells.Count == 26 * 7 && slicedHm.Cells.All(c => c.WeekIndex is >= 0 and < 26), "Sliced heatmap week indices normalized to 0..25");
        AssertEqual(slicedHm.ActiveDaysCount, 1, "Sliced heatmap preserves recent active day");
        Assert(slicedHm.PeakDayTokens > 0, "Sliced heatmap keeps peak day tokens");

        // Nice Y-axis chart ceiling + compact formatting + relative timestamp formatting
        double tokenCeil = TokenUsageWindow.ComputeNiceChartCeiling(196_050_000, ChartMetricKind.TotalTokens);
        AssertEqual(tokenCeil, 250_000_000.0, "Nice chart ceiling for 196.05M is 250M");
        AssertEqual(TokenUsageWindow.FormatMetricAxisValue(tokenCeil, ChartMetricKind.TotalTokens), "250M", "Axis value 250M drops trailing decimals");
        AssertEqual(TokenUsageWindow.FormatMetricAxisValue(tokenCeil / 2.0, ChartMetricKind.TotalTokens), "125M", "Axis half value 125M drops trailing decimals");

        double costCeil = TokenUsageWindow.ComputeNiceChartCeiling(87.0, ChartMetricKind.CostUsd);
        AssertEqual(costCeil, 100.0, "Nice chart ceiling for $87 is $100");
        AssertEqual(TokenUsageWindow.FormatMetricAxisValue(costCeil, ChartMetricKind.CostUsd), "$100", "Axis cost $100 drops .00");

        double speedCeil = TokenUsageWindow.ComputeNiceChartCeiling(178.0, ChartMetricKind.TokensPerSecond);
        AssertEqual(speedCeil, 200.0, "Nice chart ceiling for 178 t/s is 200 t/s");
        AssertEqual(TokenUsageWindow.FormatMetricAxisValue(speedCeil, ChartMetricKind.TokensPerSecond), "200 t/s", "Axis speed formats cleanly");

        var relBase = new DateTimeOffset(2026, 12, 9, 14, 0, 0, TimeSpan.FromHours(3));
        AssertEqual(TokenUsageWindow.FormatRelativeUpdatedAt(relBase.AddSeconds(-30).ToUnixTimeMilliseconds(), relBase), "сейчас", "30s ago -> сейчас");
        AssertEqual(TokenUsageWindow.FormatRelativeUpdatedAt(relBase.AddMinutes(-8).ToUnixTimeMilliseconds(), relBase), "8 мин", "8m ago -> 8 мин");
        AssertEqual(TokenUsageWindow.FormatRelativeUpdatedAt(relBase.AddHours(-2).ToUnixTimeMilliseconds(), relBase), "2 ч", "2h ago -> 2 ч");
        AssertEqual(TokenUsageWindow.FormatRelativeUpdatedAt(relBase.AddDays(-1).AddHours(2).ToUnixTimeMilliseconds(), relBase), "Вчера", "Previous day -> Вчера");
        AssertEqual(TokenUsageWindow.FormatRelativeUpdatedAt(relBase.AddDays(-2).ToUnixTimeMilliseconds(), relBase), "07.12", "2 days ago -> dd.MM");

        var hm6m = TokenUsageWindow.ComputeHeatmapLayout(560.0, 26);
        double hm6mWidth = 22.0 + 26 * hm6m.CellSize + 25 * hm6m.Gap;
        Assert(hm6m.CellSize > 16.0, $"6m heatmap cell size should expand to fill width, got {hm6m.CellSize}");
        Assert(hm6mWidth >= 550.0, $"6m heatmap spans full card width ({hm6mWidth})");
        Assert(hm6m.HostHeight >= 145.0, $"6m heatmap expands host height ({hm6m.HostHeight})");

        var hm1y = TokenUsageWindow.ComputeHeatmapLayout(560.0, 53);
        double hm1yWidth = 22.0 + 53 * hm1y.CellSize + 52 * hm1y.Gap;
        Assert(hm1y.CellSize >= 7.0 && hm1y.CellSize <= 10.0, $"1y heatmap cell size balanced, got {hm1y.CellSize}");
        Assert(hm1yWidth >= 550.0, $"1y heatmap spans full card width ({hm1yWidth})");
        Assert(hm1y.HostHeight >= 92.0, $"1y heatmap keeps minimum height ({hm1y.HostHeight})");
    }

    private static void TestTokenUsageWindowLifecycle()
    {
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                long nowMs = now.ToUnixTimeMilliseconds();
                var stubScan = new TokenScanReport(
                    IdeDataDir: "ide",
                    CliDataDir: "cli",
                    IdeDirExists: true,
                    CliDirExists: false,
                    DbFilesChecked: 1,
                    CacheHits: 1,
                    CacheMisses: 0,
                    DurationMs: 2,
                    SyncedAt: now,
                    Sessions: new[]
                    {
                        new SessionUsageEntry(
                            ConversationId: "test-conv-1",
                            Title: "UI Redesign Audit",
                            WorkspaceName: "CockpitOverlay",
                            WorkspacePath: @"D:\Work\CockpitOverlay",
                            Surface: SessionSurfaceKind.VsCode,
                            IsCliBacking: false,
                            DataState: SessionDataState.SqliteExact,
                            AgentName: null,
                            ParentConversationId: null,
                            GroupId: null,
                            StepCount: 4,
                            CreatedAtMs: nowMs - 60_000,
                            LastModifiedAtMs: nowMs - 10_000,
                            Buckets: new[]
                            {
                                new GenerationTurnBucket(nowMs - 10_000, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 2, 12_000, 400, 1_200, 80_000, 0, 1_500, 6_000, 2, 1_600),
                            },
                            Provider: TokenProviderKind.Antigravity),
                        new SessionUsageEntry(
                            ConversationId: "test-sub-1",
                            Title: "Worker Check",
                            WorkspaceName: "CockpitOverlay",
                            WorkspacePath: @"D:\Work\CockpitOverlay",
                            Surface: SessionSurfaceKind.Subagent,
                            IsCliBacking: false,
                            DataState: SessionDataState.SqliteExact,
                            AgentName: "research",
                            ParentConversationId: "test-conv-1",
                            GroupId: null,
                            StepCount: 2,
                            CreatedAtMs: nowMs - 40_000,
                            LastModifiedAtMs: nowMs - 5_000,
                            Buckets: new[]
                            {
                                new GenerationTurnBucket(nowMs - 5_000, "Gemini 4 Carbon (Medium)", "Gemini 4 Carbon (Medium)", "Google Gemini", 1, 3_000, 100, 500, 10_000, 0, 800, 2_000, 1, 600),
                            },
                            Provider: TokenProviderKind.Antigravity),
                    });

                var providers = new ITokenUsageProvider[]
                {
                    new StubReadyProvider(stubScan),
                    new PlannedTokenUsageProvider(TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Codex)),
                    new PlannedTokenUsageProvider(TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Claude)),
                };

                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                var win = new TokenUsageWindow(providers, initialZoom: 1.0)
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = -20_000,
                    Top = -20_000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                };
                double? lastZoom = null;
                win.ZoomChanged += z => lastZoom = z;

                win.Show();
                var scanTask = win.RunScanAsync(forceRescan: false);
                var frame = new DispatcherFrame();
                _ = scanTask.ContinueWith(
                    _ => win.Dispatcher.BeginInvoke(() => frame.Continue = false),
                    TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                scanTask.GetAwaiter().GetResult();
                win.UpdateLayout();

                AssertEqual(win.SelectedProvider, TokenProviderKind.Antigravity, "Initial selected provider is Antigravity");
                AssertEqual(win.ActiveDetailTab, "Sessions", "Initial detail tab is Sessions");
                AssertEqual(win.IsFilterBarOpen, false, "Filter bar collapsed by default");
                AssertEqual(win.IsHeatmapHalfYear, true, "Heatmap defaults to 6m (half-year)");

                win.SetHeatmapHalfYear(false);
                AssertEqual(win.IsHeatmapHalfYear, false, "Switched heatmap to 1y");
                win.UpdateLayout();
                win.SetHeatmapHalfYear(true);
                AssertEqual(win.IsHeatmapHalfYear, true, "Switched heatmap back to 6m");
                win.UpdateLayout();

                win.ToggleFilterBar();
                AssertEqual(win.IsFilterBarOpen, true, "Filter bar opened");
                win.UpdateLayout();
                win.ToggleFilterBar();
                AssertEqual(win.IsFilterBarOpen, false, "Filter bar closed");

                win.SelectDetailTab("Models");
                AssertEqual(win.ActiveDetailTab, "Models", "Switched detail tab to Models");
                win.UpdateLayout();
                AssertEqual(win.VisibleModelsRowCount, 2, "Models tab shows 2 models initially");
                win.SetSearchQuery("Carbon");
                win.UpdateLayout();
                AssertEqual(win.VisibleModelsRowCount, 1, "Global search filters Models tab");
                win.SetSearchQuery(string.Empty);
                win.UpdateLayout();
                AssertEqual(win.VisibleModelsRowCount, 2, "Clearing search restores Models rows");

                win.SelectDetailTab("Workspaces");
                AssertEqual(win.ActiveDetailTab, "Workspaces", "Switched detail tab to Workspaces");
                win.UpdateLayout();
                AssertEqual(win.VisibleWorkspacesRowCount, 1, "Workspaces tab shows 1 workspace");
                win.SetSearchQuery("NonExistentRepoXYZ");
                win.UpdateLayout();
                AssertEqual(win.VisibleWorkspacesRowCount, 0, "Global search filters Workspaces tab");
                win.SetSearchQuery("Cockpit");
                win.UpdateLayout();
                AssertEqual(win.VisibleWorkspacesRowCount, 1, "Global search matches CockpitOverlay workspace");
                win.SetSearchQuery(string.Empty);
                win.UpdateLayout();

                win.SelectDetailTab("Sessions");
                AssertEqual(win.ActiveDetailTab, "Sessions", "Switched detail tab back to Sessions");
                win.UpdateLayout();

                win.SelectProvider(TokenProviderKind.Codex);
                AssertEqual(win.SelectedProvider, TokenProviderKind.Codex, "Switched provider to Codex placeholder");
                win.UpdateLayout();
                win.SelectProvider(TokenProviderKind.Claude);
                AssertEqual(win.SelectedProvider, TokenProviderKind.Claude, "Switched provider to Claude placeholder");
                win.UpdateLayout();
                win.SelectProvider(TokenProviderKind.Antigravity);
                AssertEqual(win.SelectedProvider, TokenProviderKind.Antigravity, "Switched provider back to Antigravity");
                win.UpdateLayout();

                win.ApplyZoom(1.15, notify: true);
                AssertEqual(lastZoom, 1.15, "ApplyZoom notifies ZoomChanged");

                win.Close();
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadError is not null)
            throw new InvalidOperationException($"STA test failed: {threadError}", threadError);
    }

    private static void TestParallelScannerWithWalAndCache()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "CockpitOverlayParallelScanTest_" + Guid.NewGuid().ToString("N"));
        var ideDir = Path.Combine(tempRoot, "antigravity");
        var cliDir = Path.Combine(tempRoot, "antigravity-cli");
        var convDir = Path.Combine(ideDir, "conversations");
        var cacheFile = Path.Combine(tempRoot, "token-cache.json");
        Directory.CreateDirectory(convDir);
        Directory.CreateDirectory(cliDir);

        var openWalHolders = new List<WinSqlite3.Database>();
        try
        {
            var now = DateTimeOffset.UtcNow;
            long nowSec = now.ToUnixTimeSeconds();
            var summaryRows = new List<(string Id, string Title, string Preview, int Steps, string ModTime, string WsUris, string Source, string Agent, string ParentId, int Depth, string GroupId)>();

            long expectedTotalTokens = 0;
            const int dbCount = 16;

            for (int i = 0; i < dbCount; i++)
            {
                string cid = $"aaaa0000-0000-0000-0000-{i:D12}";
                string dbPath = Path.Combine(convDir, cid + ".db");
                long input = 1_000 + i * 100;
                long thinking = 200 + i * 10;
                long output = 300 + i * 20;
                long cacheRead = 5_000 + i * 500;
                expectedTotalTokens += input + thinking + output + cacheRead;

                CreateConversationDb(
                    dbPath,
                    cid,
                    sourceCode: 0,
                    workspaceUri: $"file:///D:/Work/Repo{i}",
                    stepSec: nowSec - 600 + i,
                    new[] { (1532L, "Gemini 4 Neon (High)", input, thinking, output, cacheRead) });

                // Leave active -wal files on disk for 4 databases while keeping committed WAL rows readable
                if (i < 4)
                {
                    var holder = WinSqlite3.Database.OpenReadWriteCreate(dbPath);
                    holder.Execute("PRAGMA journal_mode=WAL;");
                    using (var ins = holder.Prepare("INSERT INTO steps (idx, step_type, metadata) VALUES (99, 15, ?1)"))
                    {
                        ins.BindBlob(1, ProtoBytes(1, ProtoVarint(1, nowSec - 10)));
                        ins.StepDone();
                    }
                    openWalHolders.Add(holder);
                    Assert(File.Exists(dbPath + "-wal"), $"Active -wal file must exist for DB {i}");
                }

                summaryRows.Add((cid, $"Session {i}", "", 2, now.ToString("yyyy-MM-dd HH:mm:ss+00:00"), $"[\"file:///D:/Work/Repo{i}\"]", "IDE", "", "", 0, ""));
            }

            CreateSummariesDb(Path.Combine(ideDir, "conversation_summaries.db"), summaryRows);

            var scanner = new TokenUsageScanner(cacheFile);
            var cold = scanner.Scan(ideDir, cliDir, forceRescan: true, customT3Dirs: Array.Empty<string>());

            AssertEqual(cold.DbFilesChecked, dbCount, "Cold parallel scan checked 16 DBs");
            AssertEqual(cold.CacheMisses, dbCount, "Cold parallel scan has 16 cache misses");
            AssertEqual(cold.CacheHits, 0, "Cold parallel scan has 0 cache hits");
            AssertEqual(cold.Sessions.Count, dbCount, "Cold parallel scan returns 16 sessions");

            long actualTokens = cold.Sessions.Sum(s => s.Buckets.Sum(b => b.TotalTokens));
            int actualTurns = cold.Sessions.Sum(s => s.Buckets.Sum(b => b.CallCount));
            AssertEqual(actualTokens, expectedTotalTokens, "Parallel scan total tokens match expected");
            AssertEqual(actualTurns, dbCount, "Parallel scan total turns match expected");

            Assert(File.Exists(cacheFile), "Source-generated JSON cache file must exist");
            string cacheJson = File.ReadAllText(cacheFile);
            Assert(!cacheJson.Contains("\"totalTokens\"", StringComparison.Ordinal), "Computed TotalTokens must not be serialized in cache JSON");
            Assert(!cacheJson.Contains("\"totalCacheTokens\"", StringComparison.Ordinal), "Computed TotalCacheTokens must not be serialized in cache JSON");

            // Release in-memory cache and verify disk cache reload yields 16 hits
            scanner.ReleaseMemoryCache();
            var warm = scanner.Scan(ideDir, cliDir, forceRescan: false, customT3Dirs: Array.Empty<string>());
            AssertEqual(warm.DbFilesChecked, dbCount, "Warm scan checked 16 DBs");
            AssertEqual(warm.CacheHits, dbCount, "Warm scan hits disk cache for all 16 DBs");
            AssertEqual(warm.CacheMisses, 0, "Warm scan has 0 cache misses");
            AssertEqual(warm.Sessions.Sum(s => s.Buckets.Sum(b => b.TotalTokens)), expectedTotalTokens, "Warm scan tokens match");
        }
        finally
        {
            foreach (var h in openWalHolders)
            {
                try { h.Dispose(); } catch { }
            }
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestTokenUsageWindowSkeletonLifecycle()
    {
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            using var gate = new ManualResetEventSlim(false);
            try
            {
                var now = DateTimeOffset.UtcNow;
                long nowMs = now.ToUnixTimeMilliseconds();
                var stubScan = new TokenScanReport(
                    IdeDataDir: "ide",
                    CliDataDir: "cli",
                    IdeDirExists: true,
                    CliDirExists: false,
                    DbFilesChecked: 1,
                    CacheHits: 1,
                    CacheMisses: 0,
                    DurationMs: 2,
                    SyncedAt: now,
                    Sessions: new[]
                    {
                        new SessionUsageEntry(
                            ConversationId: "skel-conv-1",
                            Title: "Skeleton Stability Check",
                            WorkspaceName: "CockpitOverlay",
                            WorkspacePath: @"D:\Work\CockpitOverlay",
                            Surface: SessionSurfaceKind.VsCode,
                            IsCliBacking: false,
                            DataState: SessionDataState.SqliteExact,
                            AgentName: null,
                            ParentConversationId: null,
                            GroupId: null,
                            StepCount: 4,
                            CreatedAtMs: nowMs - 60_000,
                            LastModifiedAtMs: nowMs - 10_000,
                            Buckets: new[]
                            {
                                new GenerationTurnBucket(nowMs - 10_000, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 2, 12_000, 400, 1_200, 80_000, 0, 1_500, 6_000, 2, 1_600),
                                new GenerationTurnBucket(nowMs - 8_000, "Gemini 4 Carbon (Medium)", "Gemini 4 Carbon (Medium)", "Google Gemini", 1, 3_000, 100, 500, 10_000, 0, 800, 2_000, 1, 600),
                            },
                            Provider: TokenProviderKind.Antigravity),
                    });

                var providers = new ITokenUsageProvider[]
                {
                    new StubBlockedProvider(gate, stubScan),
                    new PlannedTokenUsageProvider(TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Codex)),
                    new PlannedTokenUsageProvider(TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Claude)),
                };

                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                var win = new TokenUsageWindow(providers, initialZoom: 1.0)
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Width = 1280,
                    Height = 840,
                    Left = -20_000,
                    Top = -20_000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                };

                win.Show();
                win.UpdateLayout();

                AssertEqual(win.IsSkeletonVisible, true, "Skeletons visible while scan is blocked");
                Assert(win.HeatmapHostActualHeight >= 110.0, $"Skeleton heatmap height >= 110, got {win.HeatmapHostActualHeight}");
                Assert(win.SurfacesCardActualHeight >= 150.0, $"Skeleton surfaces card height >= 150, got {win.SurfacesCardActualHeight}");
                Assert(win.DetailCardActualHeight >= 350.0, $"Skeleton detail card height >= 350, got {win.DetailCardActualHeight}");

                win.SetHeatmapHalfYear(false);
                win.UpdateLayout();
                win.SetHeatmapHalfYear(true);
                win.UpdateLayout();

                win.SelectDetailTab("Models");
                win.UpdateLayout();
                win.SelectDetailTab("Sessions");
                win.UpdateLayout();

                double hmHeightBefore = win.HeatmapHostActualHeight;

                gate.Set();
                var scanTask = win.RunScanAsync(forceRescan: false);
                var frame = new DispatcherFrame();
                _ = scanTask.ContinueWith(
                    _ => win.Dispatcher.BeginInvoke(() => frame.Continue = false),
                    TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                scanTask.GetAwaiter().GetResult();
                win.UpdateLayout();

                if (win.IsCloakedForInitialRender)
                {
                    var uncloakFrame = new DispatcherFrame();
                    using var watchdog = new System.Threading.Timer(
                        _ => win.Dispatcher.BeginInvoke(() => uncloakFrame.Continue = false),
                        null,
                        1000,
                        Timeout.Infinite);
                    EventHandler? onRender = null;
                    onRender = (_, _) =>
                    {
                        if (!win.IsCloakedForInitialRender)
                        {
                            CompositionTarget.Rendering -= onRender;
                            uncloakFrame.Continue = false;
                        }
                    };
                    CompositionTarget.Rendering += onRender;
                    Dispatcher.PushFrame(uncloakFrame);
                    CompositionTarget.Rendering -= onRender;
                }

                AssertEqual(win.IsCloakedForInitialRender, false, "Window must uncloak automatically after initial render");
                var hwnd = new System.Windows.Interop.WindowInteropHelper(win).Handle;
                Assert(hwnd != IntPtr.Zero && Win32.SetWindowCloaked(hwnd, false), "Win32.SetWindowCloaked must succeed on valid HWND");

                AssertEqual(win.IsSkeletonVisible, false, "Skeletons hidden after scan completes");
                double hmHeightAfter = win.HeatmapHostActualHeight;
                Assert(Math.Abs(hmHeightAfter - hmHeightBefore) < 2.0, $"Heatmap height stayed stable ({hmHeightBefore} -> {hmHeightAfter})");

                win.SelectDetailTab("Models");
                win.UpdateLayout();
                AssertEqual(win.VisibleModelsRowCount, 2, "Lazy Models tab populates synchronously on switch");

                win.SelectDetailTab("Workspaces");
                win.UpdateLayout();
                AssertEqual(win.VisibleWorkspacesRowCount, 1, "Lazy Workspaces tab populates synchronously on switch");

                win.Close();
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                gate.Set();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadError is not null)
            throw new InvalidOperationException($"STA skeleton test failed: {threadError}", threadError);
    }

    private sealed class StubBlockedProvider : ITokenUsageProvider
    {
        private readonly ManualResetEventSlim gate;
        private readonly TokenScanReport report;
        public StubBlockedProvider(ManualResetEventSlim gate, TokenScanReport report)
        {
            this.gate = gate;
            this.report = report;
        }
        public TokenProviderDescriptor Descriptor { get; } = TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Antigravity);
        public TokenScanReport Scan(bool forceRescan)
        {
            gate.Wait();
            return report;
        }
        public void ReleaseMemoryCache() { }
    }

    private sealed class StubReadyProvider : ITokenUsageProvider
    {
        private readonly TokenScanReport report;
        public StubReadyProvider(TokenScanReport report, TokenProviderKind kind = TokenProviderKind.Antigravity)
        {
            this.report = report;
            Descriptor = TokenUsageProviderCatalog.GetDescriptor(kind) with { Availability = TokenProviderAvailability.Ready };
        }
        public TokenProviderDescriptor Descriptor { get; }
        public TokenScanReport Scan(bool forceRescan) => report;
        public void ReleaseMemoryCache() { }
    }

    private static void TestCodexTokenUsageScanner()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "CockpitOverlayCodexTest_" + Guid.NewGuid().ToString("N"));
        var codexDir = Path.Combine(tempRoot, ".codex");
        var sessDir = Path.Combine(codexDir, "sessions", "2026", "12", "09");
        var archDir = Path.Combine(codexDir, "archived_sessions");
        var cacheFile = Path.Combine(tempRoot, "codex-cache.json");
        Directory.CreateDirectory(sessDir);
        Directory.CreateDirectory(archDir);

        try
        {
            const string mainId = "01a2579b-2e12-7930-8e12-16105feddc2d";
            const string subId = "01a2389c-3d40-7d61-b0d0-38aef6e449ca";
            const string legacyId = "019cd289-cc17-7971-bd0b-db2e78d4a37e";

            string mainPath = Path.Combine(sessDir, $"rollout-2026-12-09T10-00-00-{mainId}.jsonl");
            string subPath = Path.Combine(sessDir, $"rollout-2026-12-09T10-01-00-{subId}.jsonl");
            string legacyPath = Path.Combine(archDir, $"rollout-2026-03-09T15-19-32-{legacyId}.jsonl");

            // 1. Modern rollout with token_usage_record + duplicate response_id + redundant token_count + T3 Code originator
            File.WriteAllLines(mainPath, new[]
            {
                """{"timestamp":"2026-12-09T10:00:00.000Z","type":"session_meta","payload":{"id":"__MAIN__","cwd":"/mnt/d/Work/RepoCodex","originator":"T3 Code","source":"vscode","timestamp":"2026-12-09T10:00:00.000Z"}}""".Replace("__MAIN__", mainId),
                """{"timestamp":"2026-12-09T10:00:01.000Z","type":"turn_context","payload":{"model":"gpt-6.2-sol","cwd":"/mnt/d/Work/RepoCodex"}}""",
                """{"timestamp":"2026-12-09T10:00:02.000Z","type":"response_item","payload":{"type":"message","role":"user","content":"ignored"}}""",
                """{"timestamp":"2026-12-09T10:00:05.000Z","type":"token_usage_record","payload":{"thread_id":"__MAIN__","response_id":"resp_1","model":"gpt-6.2-sol","usage":{"input_tokens":1000,"cached_input_tokens":600,"cache_write_input_tokens":100,"output_tokens":120,"reasoning_output_tokens":20,"total_tokens":1120}}}""".Replace("__MAIN__", mainId),
                """{"timestamp":"2026-12-09T10:00:05.100Z","type":"token_usage_record","payload":{"thread_id":"__MAIN__","response_id":"resp_1","model":"gpt-6.2-sol","usage":{"input_tokens":1000,"cached_input_tokens":600,"cache_write_input_tokens":100,"output_tokens":120,"reasoning_output_tokens":20,"total_tokens":1120}}}""".Replace("__MAIN__", mainId),
                """{"timestamp":"2026-12-09T10:00:05.200Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":1000,"cached_input_tokens":600,"cache_write_input_tokens":100,"output_tokens":120,"reasoning_output_tokens":20,"total_tokens":1120},"last_token_usage":{"input_tokens":1000,"cached_input_tokens":600,"cache_write_input_tokens":100,"output_tokens":120,"reasoning_output_tokens":20,"total_tokens":1120},"last_usage_includes_reasoning":true}}}""",
            });

            // 2. Subagent rollout linked via parent_thread_id & guardian role
            File.WriteAllLines(subPath, new[]
            {
                """{"timestamp":"2026-12-09T10:01:00.000Z","type":"session_meta","payload":{"id":"__SUB__","cwd":"D:\\Work\\RepoCodex","originator":"codex_vscode","source":{"subagent":{"other":"guardian"}},"parent_thread_id":"__MAIN__","timestamp":"2026-12-09T10:01:00.000Z"}}""".Replace("__SUB__", subId).Replace("__MAIN__", mainId),
                """{"timestamp":"2026-12-09T10:01:03.000Z","type":"token_usage_record","payload":{"response_id":"resp_sub_1","model":"codex-auto-review","usage":{"input_tokens":500,"cached_input_tokens":300,"cache_write_input_tokens":0,"output_tokens":50,"reasoning_output_tokens":10,"total_tokens":550}}}""",
            });

            // 3. Legacy rollout with duplicate token_count emissions, no token_usage_record, and model resolved from state_5.sqlite
            File.WriteAllLines(legacyPath, new[]
            {
                """{"timestamp":"2026-03-09T15:19:32.000Z","type":"session_meta","payload":{"id":"__LEG__","cwd":"\\\\?\\D:\\Work\\RepoCodex","originator":"codex-tui","source":"cli"}}""".Replace("__LEG__", legacyId),
                """{"timestamp":"2026-03-09T15:19:40.000Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":200,"cached_input_tokens":50,"cache_write_input_tokens":0,"output_tokens":30,"reasoning_output_tokens":5,"total_tokens":230},"last_token_usage":{"input_tokens":200,"cached_input_tokens":50,"cache_write_input_tokens":0,"output_tokens":30,"reasoning_output_tokens":5,"total_tokens":230}}}}""",
                """{"timestamp":"2026-03-09T15:19:40.050Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":200,"cached_input_tokens":50,"cache_write_input_tokens":0,"output_tokens":30,"reasoning_output_tokens":5,"total_tokens":230},"last_token_usage":{"input_tokens":200,"cached_input_tokens":50,"cache_write_input_tokens":0,"output_tokens":30,"reasoning_output_tokens":5,"total_tokens":230}}}}""",
                """{"timestamp":"2026-03-09T15:21:00.000Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":500,"cached_input_tokens":250,"cache_write_input_tokens":0,"output_tokens":80,"reasoning_output_tokens":15,"total_tokens":580},"last_token_usage":{"input_tokens":300,"cached_input_tokens":200,"cache_write_input_tokens":0,"output_tokens":50,"reasoning_output_tokens":10,"total_tokens":350}}}}""",
            });

            // Create state_5.sqlite
            string stateDbPath = Path.Combine(codexDir, "state_5.sqlite");
            using (var db = WinSqlite3.Database.OpenReadWriteCreate(stateDbPath))
            {
                db.Execute("""
                    CREATE TABLE threads (
                        id TEXT PRIMARY KEY,
                        rollout_path TEXT NOT NULL,
                        created_at INTEGER NOT NULL,
                        updated_at INTEGER NOT NULL,
                        source TEXT NOT NULL,
                        model_provider TEXT NOT NULL,
                        cwd TEXT NOT NULL,
                        title TEXT NOT NULL,
                        originator TEXT,
                        model TEXT,
                        name TEXT,
                        preview TEXT NOT NULL DEFAULT '',
                        created_at_ms INTEGER,
                        updated_at_ms INTEGER
                    );
                    CREATE TABLE thread_spawn_edges (
                        parent_thread_id TEXT NOT NULL,
                        child_thread_id TEXT NOT NULL PRIMARY KEY,
                        status TEXT NOT NULL
                    );
                    """);

                long tsMain = new DateTimeOffset(2026, 12, 9, 10, 0, 5, TimeSpan.Zero).ToUnixTimeMilliseconds();
                long tsSub = new DateTimeOffset(2026, 12, 9, 10, 1, 3, TimeSpan.Zero).ToUnixTimeMilliseconds();
                long tsLegacy = new DateTimeOffset(2026, 3, 9, 15, 21, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

                using var ins = db.Prepare(
                    "INSERT INTO threads (id, rollout_path, created_at, updated_at, source, model_provider, cwd, title, originator, model, name, preview, created_at_ms, updated_at_ms) VALUES (?1, ?2, ?3, ?4, ?5, 'openai', ?6, ?7, ?8, ?9, ?10, '', ?11, ?12)");

                void AddThread(string id, string rp, long ms, string src, string cwd, string title, string orig, string model, string name)
                {
                    ins.Reset();
                    ins.BindText(1, id);
                    ins.BindText(2, rp);
                    ins.BindInt64(3, ms / 1000);
                    ins.BindInt64(4, ms / 1000);
                    ins.BindText(5, src);
                    ins.BindText(6, cwd);
                    ins.BindText(7, title);
                    ins.BindText(8, orig);
                    ins.BindText(9, model);
                    ins.BindText(10, name);
                    ins.BindInt64(11, ms);
                    ins.BindInt64(12, ms);
                    ins.StepDone();
                }

                AddThread(mainId, mainPath, tsMain, "vscode", "/mnt/d/Work/RepoCodex", "Codex T3 Task", "T3 Code", "gpt-6.2-sol", "Codex T3 Task");
                AddThread(subId, subPath, tsSub, """{"subagent":{"other":"guardian"}}""", @"D:\Work\RepoCodex", "Guardian review", "codex_vscode", "codex-auto-review", "Guardian review");
                AddThread(legacyId, legacyPath, tsLegacy, "cli", @"\\?\D:\Work\RepoCodex", "Контекст: игра BUNKR — рефакторинг " + new string('x', 80) + "\n\nЗадача:\n- пункт 1\n- пункт 2", "codex-tui", "o4-mini", "");
            }

            var scanner = new CodexTokenUsageScanner(cacheFile);
            var cold = scanner.Scan(codexDir, forceRescan: true);

            AssertEqual(cold.DbFilesChecked, 3, "Codex cold checked 3 files");
            AssertEqual(cold.CacheMisses, 3, "Codex cold has 3 cache misses");
            AssertEqual(cold.CacheHits, 0, "Codex cold has 0 cache hits");
            AssertEqual(cold.Sessions.Count, 3, "Codex returns 3 sessions");

            var mainSess = cold.Sessions.Single(s => s.ConversationId == mainId);
            AssertEqual(mainSess.Provider, TokenProviderKind.Codex, "Main Codex Provider");
            AssertEqual(mainSess.Surface, SessionSurfaceKind.T3, "T3 Code originator maps to Surface.T3");
            AssertEqual(mainSess.WorkspacePath, @"D:\Work\RepoCodex", "WSL /mnt/d path normalized");
            AssertEqual(mainSess.Title, "Codex T3 Task", "Main Codex title from SQLite");
            AssertEqual(mainSess.Buckets.Count, 1, "Main Codex 1 bucket (deduped response_id + ignored redundant token_count)");
            var mb = mainSess.Buckets[0];
            AssertEqual(mb.ModelDisplayName, "GPT-6.2 Sol", "Formatted GPT-6.2 Sol");
            AssertEqual(mb.InputTokens, 300L, "PureInput = 1000 - 600 - 100 = 300");
            AssertEqual(mb.CacheReadTokens, 600L, "CacheRead = 600");
            AssertEqual(mb.CacheWriteTokens, 100L, "CacheWrite = 100");
            AssertEqual(mb.ThinkingTokens, 20L, "Thinking = 20");
            AssertEqual(mb.OutputTokens, 100L, "PureOutput = 120 - 20 = 100");
            AssertEqual(mb.TotalTokens, 1120L, "TotalTokens matches original 1120");

            var subSess = cold.Sessions.Single(s => s.ConversationId == subId);
            AssertEqual(subSess.Surface, SessionSurfaceKind.Subagent, "Guardian subagent surface");
            AssertEqual(subSess.ParentConversationId, mainId, "Guardian linked to parent session");
            AssertEqual(subSess.AgentName, "guardian", "Guardian agent name");
            AssertEqual(subSess.Buckets[0].ModelDisplayName, "Codex Auto Review", "Formatted codex-auto-review");

            var legSess = cold.Sessions.Single(s => s.ConversationId == legacyId);
            AssertEqual(legSess.Surface, SessionSurfaceKind.Cli, "Legacy codex-tui surface");
            Assert(!legSess.Title.Contains('\n') && !legSess.Title.Contains('\r'), "Multiline threads.title sanitized to single line");
            Assert(legSess.Title.StartsWith("игра BUNKR", StringComparison.Ordinal) && legSess.Title.EndsWith('…') && legSess.Title.Length <= 68, $"Raw prompt title compacted cleanly, got '{legSess.Title}'");
            AssertEqual(legSess.WorkspacePath, @"D:\Work\RepoCodex", "UNC path normalized to match WSL");
            AssertEqual(legSess.Buckets.Sum(b => b.CallCount), 2, "Duplicate token_count skipped, 2 real turns counted");
            AssertEqual(legSess.Buckets.Sum(b => b.TotalTokens), 580L, "Legacy delta total == 580");
            AssertEqual(legSess.Buckets.Sum(b => b.CacheReadTokens), 250L, "Legacy cache read == 250");
            AssertEqual(legSess.Buckets.Sum(b => b.ThinkingTokens), 15L, "Legacy thinking == 15");
            AssertEqual(legSess.Buckets.Sum(b => b.OutputTokens), 65L, "Legacy pure output == 65");
            AssertEqual(legSess.Buckets[0].ModelDisplayName, "o4 Mini", "Model fallback resolved from state_5.sqlite");

            // Disk cache test
            Assert(File.Exists(cacheFile), "Codex JSON cache file created");
            string cacheJson = File.ReadAllText(cacheFile);
            Assert(!cacheJson.Contains("\"totalTokens\"", StringComparison.Ordinal), "Computed TotalTokens omitted in Codex cache");

            scanner.ReleaseMemoryCache();
            AssertEqual(scanner.HasMemoryCache, false, "Codex memory cache released");
            var warm = scanner.Scan(codexDir, forceRescan: false);
            AssertEqual(warm.CacheHits, 3, "Codex warm scan hits disk cache for all 3 files");
            AssertEqual(warm.CacheMisses, 0, "Codex warm scan has 0 cache misses");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestClaudeTokenUsageScanner()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "CockpitOverlayClaudeTest_" + Guid.NewGuid().ToString("N"));
        var claudeDir = Path.Combine(tempRoot, ".claude");
        var projDir = Path.Combine(claudeDir, "projects", "d--Work-RepoClaude");
        const string mainId = "87e7f1b6-de14-46f7-b2d5-a713f84896d8";
        var subDir = Path.Combine(projDir, mainId, "subagents");
        var cacheFile = Path.Combine(tempRoot, "claude-cache.json");
        Directory.CreateDirectory(subDir);

        try
        {
            string mainPath = Path.Combine(projDir, $"{mainId}.jsonl");
            string subPath = Path.Combine(subDir, "agent-abc123.jsonl");
            string subMetaPath = Path.Combine(subDir, "agent-abc123.meta.json");

            string bigFiller = new string('x', 3500);
            File.WriteAllLines(mainPath, new[]
            {
                """{"type":"user","sessionId":"__MAIN__","cwd":"d:\\Work\\RepoClaude","entrypoint":"t3-code","timestamp":"2026-12-09T11:00:00.000Z","message":{"role":"user","content":[{"type":"text","text":"Первый запрос пользователя"}]}}""".Replace("__MAIN__", mainId),
                // Assistant message where "message" appears BEFORE "type":"assistant" (>3.5KB offset) + duplicate message.id
                """{"parentUuid":"u1","isSidechain":false,"message":{"id":"msg_1","model":"claude-opus-5-5","content":[{"type":"thinking","thinking":"__FILL__"}],"usage":{"input_tokens":10,"cache_creation_input_tokens":500,"cache_read_input_tokens":2000,"output_tokens":50,"output_tokens_details":{"thinking_tokens":30}}},"requestId":"req_1","sessionId":"__MAIN__","cwd":"d:\\Work\\RepoClaude","entrypoint":"t3-code","timestamp":"2026-12-09T11:00:05.000Z","type":"assistant"}""".Replace("__FILL__", bigFiller).Replace("__MAIN__", mainId),
                """{"parentUuid":"u1","isSidechain":false,"message":{"id":"msg_1","model":"claude-opus-5-5","content":[{"type":"text","text":"done"}],"usage":{"input_tokens":10,"cache_creation_input_tokens":500,"cache_read_input_tokens":2000,"output_tokens":150,"output_tokens_details":{"thinking_tokens":30}}},"requestId":"req_1","sessionId":"__MAIN__","cwd":"d:\\Work\\RepoClaude","entrypoint":"t3-code","timestamp":"2026-12-09T11:00:06.000Z","type":"assistant"}""".Replace("__MAIN__", mainId),
                // Synthetic model must be skipped
                """{"type":"assistant","sessionId":"__MAIN__","cwd":"d:\\Work\\RepoClaude","entrypoint":"t3-code","timestamp":"2026-12-09T11:00:07.000Z","message":{"id":"msg_syn","model":"<synthetic>","usage":{"input_tokens":999,"output_tokens":999}}}""".Replace("__MAIN__", mainId),
                """{"type":"ai-title","sessionId":"__MAIN__","aiTitle":"Автозаголовок"}""".Replace("__MAIN__", mainId),
                """{"type":"custom-title","sessionId":"__MAIN__","customTitle":"Проектный разбор Claude"}""".Replace("__MAIN__", mainId),
            });

            File.WriteAllText(subMetaPath, """{"agentType":"web-fetch","description":"Fetch API docs","model":"claude-haiku-5-5"}""");
            File.WriteAllLines(subPath, new[]
            {
                // Subagent JSONL carries parent sessionId in sessionId field!
                """{"type":"assistant","isSidechain":true,"agentId":"abc123","sessionId":"__MAIN__","cwd":"d:\\Work\\RepoClaude","entrypoint":"claude-vscode","timestamp":"2026-12-09T11:00:10.000Z","message":{"id":"msg_sub_1","model":"claude-haiku-4-5-20251001","usage":{"input_tokens":20,"cache_creation_input_tokens":100,"cache_read_input_tokens":400,"output_tokens":80,"output_tokens_details":{"thinking_tokens":15}}}}""".Replace("__MAIN__", mainId),
            });

            var scanner = new ClaudeTokenUsageScanner(cacheFile);
            var cold = scanner.Scan(claudeDir, forceRescan: true);

            AssertEqual(cold.DbFilesChecked, 2, "Claude cold checked 2 transcripts");
            AssertEqual(cold.CacheMisses, 2, "Claude cold has 2 misses");
            AssertEqual(cold.Sessions.Count, 2, "Claude returns 2 distinct sessions (main + subagent)");

            var mainSess = cold.Sessions.Single(s => s.ConversationId == mainId);
            AssertEqual(mainSess.Provider, TokenProviderKind.Claude, "Main Claude Provider");
            AssertEqual(mainSess.Surface, SessionSurfaceKind.T3, "t3-code entrypoint -> Surface.T3");
            AssertEqual(mainSess.Title, "Проектный разбор Claude", "custom-title overrides ai-title");
            AssertEqual(mainSess.WorkspacePath, @"D:\Work\RepoClaude", "Workspace drive letter uppercased");
            AssertEqual(mainSess.Buckets.Count, 1, "Deduplicated message.id into 1 bucket, <synthetic> ignored");
            var mb = mainSess.Buckets[0];
            AssertEqual(mb.CallCount, 1, "Deduplicated 2 streaming lines into 1 call");
            AssertEqual(mb.ModelDisplayName, "Claude Opus 5.5", "Formatted Claude Opus 5.5");
            AssertEqual(mb.InputTokens, 10L, "Claude InputTokens == 10");
            AssertEqual(mb.CacheReadTokens, 2000L, "Claude CacheRead == 2000");
            AssertEqual(mb.CacheWriteTokens, 500L, "Claude CacheWrite == 500");
            AssertEqual(mb.ThinkingTokens, 30L, "Claude Thinking == 30");
            AssertEqual(mb.OutputTokens, 120L, "Claude PureOutput = 150 - 30 = 120");
            AssertEqual(mb.TotalTokens, 2660L, "TotalTokens == 10+2000+500+30+120");

            var subSess = cold.Sessions.Single(s => s.ConversationId == "agent-abc123");
            AssertEqual(subSess.Surface, SessionSurfaceKind.Subagent, "Subagent surface");
            AssertEqual(subSess.ParentConversationId, mainId, "Subagent parent linked without ID collision");
            AssertEqual(subSess.AgentName, "web-fetch", "Subagent AgentName from meta.json");
            AssertEqual(subSess.Title, "Fetch API docs", "Subagent Title from meta.json description");
            AssertEqual(subSess.Buckets[0].ModelDisplayName, "Claude Haiku 4.5", "Stripped date suffix on Claude Haiku 4.5");

            scanner.ReleaseMemoryCache();
            var warm = scanner.Scan(claudeDir, forceRescan: false);
            AssertEqual(warm.CacheHits, 2, "Claude warm scan hits disk cache");
            AssertEqual(warm.CacheMisses, 0, "Claude warm scan has 0 misses");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestPiTokenUsageScanner()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "CockpitOverlayPiTest_" + Guid.NewGuid().ToString("N"));
        var piRoot = Path.Combine(tempRoot, ".pi");
        var agentDir = Path.Combine(piRoot, "agent");
        var sessionsDir = Path.Combine(agentDir, "sessions", "--D--Work-RepoPi--");
        var cacheFile = Path.Combine(tempRoot, "pi-cache.json");
        var missingDir = Path.Combine(tempRoot, "missing-pi");
        var emptyBinDir = Path.Combine(tempRoot, "empty-bin");
        var fakeBinDir = Path.Combine(tempRoot, "fake-bin");
        var realBinDir = Path.Combine(tempRoot, "real-bin");
        var bunBinDir = Path.Combine(tempRoot, "bun-bin");
        Directory.CreateDirectory(emptyBinDir);
        Directory.CreateDirectory(fakeBinDir);
        Directory.CreateDirectory(realBinDir);
        Directory.CreateDirectory(bunBinDir);

        try
        {
            // 1. IsInstalled detection checks (negative and positive)
            AssertEqual(PiTokenUsageScanner.IsInstalled(missingDir, checkPath: true, pathEnvOverride: emptyBinDir), false, "Missing dir + empty PATH -> IsInstalled false");

            File.WriteAllText(Path.Combine(fakeBinDir, "pi.cmd"), "@echo off\r\necho unrelated tool\r\n");
            AssertEqual(PiTokenUsageScanner.IsInstalled(missingDir, checkPath: true, pathEnvOverride: fakeBinDir), false, "Unrelated pi.cmd without pi-coding-agent -> IsInstalled false");

            File.WriteAllText(Path.Combine(realBinDir, "pi.cmd"), "@echo off\r\nnode \"%~dp0\\node_modules\\@earendil-works\\pi-coding-agent\\dist\\bundle\\cli.js\" %*\r\n");
            AssertEqual(PiTokenUsageScanner.IsInstalled(missingDir, checkPath: true, pathEnvOverride: realBinDir), true, "pi.cmd referencing pi-coding-agent -> IsInstalled true");

            File.WriteAllBytes(Path.Combine(bunBinDir, "pi.exe"), [0x4D, 0x5A]);
            AssertEqual(PiTokenUsageScanner.IsInstalled(missingDir, checkPath: true, pathEnvOverride: bunBinDir), true, "pi.exe in PATH -> IsInstalled true");

            var cfgOnlyDir = Path.Combine(tempRoot, "cfg-only");
            Directory.CreateDirectory(cfgOnlyDir);
            AssertEqual(PiTokenUsageScanner.IsInstalled(cfgOnlyDir, checkPath: false), false, "Empty directory without sessions or config -> IsInstalled false");
            File.WriteAllText(Path.Combine(cfgOnlyDir, "settings.json"), """{"defaultProvider":"local"}""");
            AssertEqual(PiTokenUsageScanner.IsInstalled(cfgOnlyDir, checkPath: false), true, "settings.json in agentDir -> IsInstalled true");

            // 2. ResolveDataDirectories checks
            var (resRootAgent, resRootSess) = PiTokenUsageScanner.ResolveDataDirectories(piRoot);
            Directory.CreateDirectory(agentDir);
            var (resDirectAgent, resDirectSess) = PiTokenUsageScanner.ResolveDataDirectories(agentDir);
            AssertEqual(resDirectAgent, agentDir, "Direct agentDir kept");
            AssertEqual(resDirectSess, Path.Combine(agentDir, "sessions"), "Direct agentDir resolves child sessions");
            var (resRootAgent2, resRootSess2) = PiTokenUsageScanner.ResolveDataDirectories(piRoot);
            AssertEqual(resRootAgent2, agentDir, "Root .pi dir resolves nested agent");
            AssertEqual(resRootSess2, Path.Combine(agentDir, "sessions"), "Root .pi dir resolves nested agent/sessions");
            var sessOnlyPath = Path.Combine(agentDir, "sessions");
            var (resSessAgent, resSessDir) = PiTokenUsageScanner.ResolveDataDirectories(sessOnlyPath);
            AssertEqual(resSessAgent, agentDir, "Direct sessions dir resolves parent agent");
            AssertEqual(resSessDir, sessOnlyPath, "Direct sessions dir kept");
            var (envAgent, envSess) = PiTokenUsageScanner.ResolveDataDirectories(
                null,
                envAgentDirOverride: Path.Combine(tempRoot, "env-agent"),
                envSessionDirOverride: Path.Combine(tempRoot, "env-sessions"));
            AssertEqual(envAgent, Path.Combine(tempRoot, "env-agent"), "PI_CODING_AGENT_DIR respected");
            AssertEqual(envSess, Path.Combine(tempRoot, "env-sessions"), "PI_CODING_AGENT_SESSION_DIR respected");

            // 3. Full JSONL + models.json parsing, deduplication, reasoning separation, cost & speed
            Directory.CreateDirectory(sessionsDir);
            File.WriteAllText(Path.Combine(agentDir, "models.json"), """
                {
                  "providers": {
                    "local": {
                      "name": "Home",
                      "models": [
                        { "id": "qwen4-35b-a3b-256k", "name": "Home · Qwen4-35B-A3B · 256k" }
                      ]
                    },
                    "local-tiel": {
                      "name": "Home · PolyStrata",
                      "models": [
                        { "id": "cyber-tiel-coder", "name": "Home · Cyber-Tiel 35B · 128k" }
                      ]
                    }
                  }
                }
                """);

            const string sessUuid = "01a24d3d-6c87-77be-8976-1384899dbba3";
            var sessPath = Path.Combine(sessionsDir, $"2026-12-06T21-23-20-840Z_{sessUuid}.jsonl");
            File.WriteAllLines(sessPath, new[]
            {
                $$$"""{"type":"session","version":3,"id":"{{{sessUuid}}}","timestamp":"2026-12-06T12:00:00.000Z","cwd":"d:\\Work\\RepoPi"}""",
                """{"type":"session_info","id":"info1","parentId":null,"timestamp":"2026-12-06T12:00:00.500Z","name":"Тестовая сессия Pi"}""",
                """{"type":"model_change","id":"mc1","parentId":null,"timestamp":"2026-12-06T12:00:01.000Z","provider":"local","modelId":"qwen4-35b-a3b-256k"}""",
                """{"type":"message","id":"u1","parentId":"mc1","timestamp":"2026-12-06T12:00:02.000Z","message":{"role":"user","content":[{"type":"text","text":"Привет от пользователя"}]}}""",
                // Local assistant call: output=120 includes reasoning=20 -> Output=100, Thinking=20, cost=0, durationMs=2500
                """{"type":"message","id":"a1","parentId":"u1","timestamp":"2026-12-06T12:00:05.000Z","message":{"role":"assistant","provider":"local","model":"qwen4-35b-a3b-256k","usage":{"input":1000,"output":120,"cacheRead":2000,"cacheWrite":0,"reasoning":20,"totalTokens":3120,"cost":{"input":0,"output":0,"cacheRead":0,"cacheWrite":0,"total":0,"totalFromProvider":false}},"stopReason":"toolUse","responseId":"resp_1","durationMs":2500}}""",
                // Duplicate responseId must be deduplicated
                """{"type":"message","id":"a1_dup","parentId":"u1","timestamp":"2026-12-06T12:00:05.500Z","message":{"role":"assistant","provider":"local","model":"qwen4-35b-a3b-256k","usage":{"input":1000,"output":120,"cacheRead":2000,"cacheWrite":0,"reasoning":20,"totalTokens":3120,"cost":{"input":0,"output":0,"cacheRead":0,"cacheWrite":0,"total":0}},"stopReason":"toolUse","responseId":"resp_1","durationMs":2500}}""",
                // Zero-token error must be skipped
                """{"type":"message","id":"a_err","parentId":"a1","timestamp":"2026-12-06T12:00:06.000Z","message":{"role":"assistant","provider":"local","model":"qwen4-35b-a3b-256k","usage":{"input":0,"output":0,"cacheRead":0,"cacheWrite":0,"reasoning":0,"totalTokens":0,"cost":{"input":0,"output":0,"cacheRead":0,"cacheWrite":0,"total":0}},"stopReason":"error","errorMessage":"timeout","durationMs":1000}}""",
                // toolResult must be ignored
                """{"type":"message","id":"tr1","parentId":"a1","timestamp":"2026-12-06T12:00:06.500Z","message":{"role":"toolResult","toolCallId":"c1","toolName":"read","content":[{"type":"text","text":"assistant user tool output"}]}}""",
                // Model moved to another provider in models.json (fallback by modelId)
                """{"type":"message","id":"a2","parentId":"tr1","timestamp":"2026-12-06T12:00:10.000Z","message":{"role":"assistant","provider":"local","model":"cyber-tiel-coder","usage":{"input":500,"output":80,"cacheRead":0,"cacheWrite":0,"reasoning":0,"totalTokens":580,"cost":{"input":0,"output":0,"cacheRead":0,"cacheWrite":0,"total":0}},"stopReason":"stop","responseId":"resp_2","durationMs":2000}}""",
                // Cloud DeepSeek call with cost + cache savings + reasoning
                """{"type":"message","id":"a3","parentId":"a2","timestamp":"2026-12-06T12:00:15.000Z","message":{"role":"assistant","provider":"deepseek","model":"deepseek-flash","usage":{"input":1000,"output":100,"cacheRead":500,"cacheWrite":0,"reasoning":10,"totalTokens":1600,"cost":{"input":0.002,"output":0.0005,"cacheRead":0.0001,"cacheWrite":0,"total":0.0026}},"stopReason":"stop","responseId":"resp_3","durationMs":2000}}""",
                // Compaction with usage
                """{"type":"compaction","id":"cmp1","parentId":"a3","timestamp":"2026-12-06T12:00:20.000Z","summary":"summary","firstKeptEntryId":"u1","tokensBefore":4000,"usage":{"input":100,"output":50,"cacheRead":0,"cacheWrite":0,"reasoning":0,"totalTokens":150,"cost":{"input":0,"output":0,"cacheRead":0,"cacheWrite":0,"total":0}}}""",
                // Usage entry
                """{"type":"usage","id":"usg1","parentId":"cmp1","timestamp":"2026-12-06T12:00:25.000Z","kind":"cache_warm","provider":"deepseek","model":"deepseek-v4-pro","usage":{"input":200,"output":40,"cacheRead":0,"cacheWrite":0,"reasoning":0,"totalTokens":240,"cost":{"input":0.004,"output":0.001,"cacheRead":0,"cacheWrite":0,"total":0.005}}}""",
            });

            var scanner = new PiTokenUsageScanner(cacheFile);
            var cold = scanner.Scan(piRoot, forceRescan: true);

            AssertEqual(cold.IdeDirExists, true, "Pi sessions dir exists");
            AssertEqual(cold.CliDirExists, true, "Pi agent dir exists");
            AssertEqual(cold.DbFilesChecked, 1, "Pi cold checked 1 session file");
            AssertEqual(cold.CacheMisses, 1, "Pi cold has 1 cache miss");
            AssertEqual(cold.Sessions.Count, 1, "Pi returns 1 session");

            var sess = cold.Sessions[0];
            AssertEqual(sess.ConversationId, sessUuid, "Pi session ID parsed");
            AssertEqual(sess.Provider, TokenProviderKind.Pi, "Pi provider set");
            AssertEqual(sess.Surface, SessionSurfaceKind.Cli, "Pi surface is Cli");
            AssertEqual(sess.IsCliBacking, true, "Pi IsCliBacking is true");
            AssertEqual(sess.Title, "Тестовая сессия Pi", "Pi session_info name used as title");
            AssertEqual(sess.WorkspacePath, @"D:\Work\RepoPi", "Pi workspace path normalized");

            var qwenBucket = sess.Buckets.Single(b => b.ModelDisplayName == "Qwen4-35B-A3B · 256k");
            AssertEqual(qwenBucket.ProviderName, "Pi · Home", "Pi provider display name resolved from models.json");
            AssertEqual(qwenBucket.CallCount, 1, "Duplicate responseId deduplicated");
            AssertEqual(qwenBucket.InputTokens, 1000L, "Qwen InputTokens");
            AssertEqual(qwenBucket.ThinkingTokens, 20L, "Qwen ThinkingTokens extracted from reasoning");
            AssertEqual(qwenBucket.OutputTokens, 100L, "Qwen PureOutput = 120 - 20 = 100");
            AssertEqual(qwenBucket.CacheReadTokens, 2000L, "Qwen CacheReadTokens");
            AssertEqual(qwenBucket.StreamDurationMs, 2500L, "Qwen durationMs stored in StreamDurationMs");
            AssertEqual(qwenBucket.TtftMs, 0L, "Pi TtftMs remains 0");
            AssertEqual(qwenBucket.TimedCallCount, 0, "Pi TimedCallCount remains 0");
            AssertEqual(qwenBucket.TimedGeneratedTokens, 120L, "Qwen TimedGeneratedTokens == 120");
            AssertEqual(qwenBucket.RecordedCostUsd, (double?)0.0, "Local Pi model records exact $0.00 cost");

            var tielBucket = sess.Buckets.Single(b => b.ModelDisplayName == "Cyber-Tiel 35B · 128k");
            AssertEqual(tielBucket.ProviderName, "Pi · Home", "Moved model keeps call provider display name");
            AssertEqual(tielBucket.OutputTokens, 80L, "Cyber-Tiel OutputTokens");

            var dsFlashBucket = sess.Buckets.Single(b => b.ModelDisplayName == "DeepSeek Flash");
            AssertEqual(dsFlashBucket.ProviderName, "Pi · DeepSeek", "Formatted Pi · DeepSeek provider");
            AssertEqual(dsFlashBucket.CallCount, 2, "DeepSeek Flash merges assistant call + compaction in same minute");
            AssertEqual(dsFlashBucket.InputTokens, 1100L, "DeepSeek Flash InputTokens (1000 + 100 compaction)");
            AssertEqual(dsFlashBucket.ThinkingTokens, 10L, "DeepSeek Flash ThinkingTokens");
            AssertEqual(dsFlashBucket.OutputTokens, 140L, "DeepSeek Flash PureOutput (90 + 50 compaction)");
            Assert(Math.Abs((dsFlashBucket.RecordedCostUsd ?? 0.0) - 0.0026) < 1e-6, "DeepSeek Flash recorded cost preserved");
            // inputRate = 0.002 / 1000 = 2e-6; cacheReadRate = 0.0001 / 500 = 2e-7; savings = 500 * (2e-6 - 2e-7) = 0.0009
            Assert(Math.Abs((dsFlashBucket.RecordedCacheSavingsUsd ?? 0.0) - 0.0009) < 1e-6, "DeepSeek Flash recorded cache savings computed");

            var dsProBucket = sess.Buckets.Single(b => b.ModelDisplayName == "DeepSeek V4 Pro");
            AssertEqual(dsProBucket.InputTokens, 200L, "Usage entry InputTokens");
            Assert(Math.Abs((dsProBucket.RecordedCostUsd ?? 0.0) - 0.005) < 1e-6, "Usage entry recorded cost");

            // 4. Aggregator integration: local $0, cloud exact cost, speed works, AG TTFT not diluted
            var now = new DateTimeOffset(2026, 12, 6, 12, 5, 0, TimeSpan.Zero);
            long agTs = now.AddMinutes(-2).ToUnixTimeMilliseconds();
            var agSession = new SessionUsageEntry(
                ConversationId: "ag-pi-mix",
                Title: "AG Timed",
                WorkspaceName: "RepoPi",
                WorkspacePath: @"D:\Work\RepoPi",
                Surface: SessionSurfaceKind.VsCode,
                IsCliBacking: false,
                DataState: SessionDataState.SqliteExact,
                AgentName: null,
                ParentConversationId: null,
                GroupId: null,
                StepCount: 1,
                CreatedAtMs: agTs,
                LastModifiedAtMs: agTs,
                Buckets: new[]
                {
                    new GenerationTurnBucket(agTs, "Gemini 4 Neon", "Gemini 4 Neon", "Google Gemini", 1, 1000, 100, 100, 0, 0, TtftMs: 2_000, StreamDurationMs: 2_000, TimedCallCount: 1, TimedGeneratedTokens: 200),
                },
                Provider: TokenProviderKind.Antigravity);

            var piOnlySnap = TokenUsageAggregator.Build(cold, new TokenDashboardFilter { PeriodDays = 30, Provider = TokenProviderKind.Pi }, nowOverride: now);
            Assert(Math.Abs(piOnlySnap.TotalCostUsd - 0.0076) < 1e-6, $"Pi total cost must equal 0.0026 + 0.005 = 0.0076, got {piOnlySnap.TotalCostUsd}");
            AssertEqual(piOnlySnap.AvgTtftSeconds, 0.0, "Pi AvgTtftSeconds is 0");
            // TimedGeneratedTokens = 120 + 80 + 100 = 300; StreamDurationMs = 2500 + 2000 + 2000 = 6500 -> 300*1000/6500 = 46.1538...
            Assert(Math.Abs(piOnlySnap.AvgTokensPerSecond - (300_000.0 / 6500.0)) < 0.01, $"Pi E2E speed mismatch: {piOnlySnap.AvgTokensPerSecond}");
            AssertEqual(piOnlySnap.Sessions[0].SurfaceLabel, "CLI (pi)", "Pi session surface label");
            AssertEqual(piOnlySnap.Surfaces.Single(s => s.Surface == SessionSurfaceKind.Cli).Label, "CLI (pi)", "Pi surface label");

            var combinedReport = new TokenScanReport("ide", "cli", true, true, 2, 0, 2, 1, now, cold.Sessions.Concat(new[] { agSession }).ToList());
            var combinedSnap = TokenUsageAggregator.Build(combinedReport, new TokenDashboardFilter { PeriodDays = 30 }, nowOverride: now);
            Assert(Math.Abs(combinedSnap.AvgTtftSeconds - 2.0) < 1e-6, $"Combined AG + Pi AvgTtftSeconds must stay 2.0s (not diluted by Pi), got {combinedSnap.AvgTtftSeconds}");

            // 5. Warm cache hit + dynamic models.json refresh + ReleaseMemoryCache
            scanner.ReleaseMemoryCache();
            AssertEqual(scanner.HasMemoryCache, false, "Pi ReleaseMemoryCache clears memory cache");
            File.WriteAllText(Path.Combine(agentDir, "models.json"), """
                {
                  "providers": {
                    "local": {
                      "name": "Home Lab",
                      "models": [
                        { "id": "qwen4-35b-a3b-256k", "name": "Home Lab · Qwen4-35B-Renamed" }
                      ]
                    }
                  }
                }
                """);
            var warm = scanner.Scan(piRoot, forceRescan: false);
            AssertEqual(warm.CacheHits, 1, "Pi warm scan hits disk cache");
            AssertEqual(warm.CacheMisses, 0, "Pi warm scan has 0 misses");
            Assert(warm.Sessions[0].Buckets.Any(b => b.ModelDisplayName == "Qwen4-35B-Renamed" && b.ProviderName == "Pi · Home Lab"),
                "Warm cache re-resolves updated models.json display names without rescan");

            // 6. TokenPricing local zero rate guard
            AssertEqual(TokenPricing.GetRate("GPT OSS 120B", "Pi · Home").InputPerMillion, 0.0, "Local Pi provider prices at $0");
            AssertEqual(TokenPricing.GetRate("Unknown Model", "Pi · Custom").InputPerMillion, 0.0, "Unknown Pi model defaults to $0");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void TestTokenUsageWindowMultiProviderPersistence()
    {
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                long nowMs = now.ToUnixTimeMilliseconds();

                var agScan = new TokenScanReport("ide", "cli", true, false, 1, 1, 0, 1, now, new[]
                {
                    new SessionUsageEntry("ag-mp-1", "AG Session", "Repo", @"D:\Repo", SessionSurfaceKind.VsCode, false, SessionDataState.SqliteExact, null, null, null, 2, nowMs - 5_000, nowMs - 5_000,
                        new[] { new GenerationTurnBucket(nowMs - 5_000, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 1, 100, 10, 20, 500, 0) },
                        TokenProviderKind.Antigravity),
                });
                var cxScan = new TokenScanReport("sess", "codex", true, true, 1, 1, 0, 1, now, new[]
                {
                    new SessionUsageEntry("cx-mp-1", "Codex Session", "Repo", @"D:\Repo", SessionSurfaceKind.Cli, true, SessionDataState.SqliteExact, null, null, null, 1, nowMs - 3_000, nowMs - 3_000,
                        new[] { new GenerationTurnBucket(nowMs - 3_000, "gpt-6.2-sol", "GPT-6.2 Sol", "OpenAI", 1, 200, 20, 30, 800, 0) },
                        TokenProviderKind.Codex),
                });
                var clScan = new TokenScanReport("proj", "claude", true, true, 1, 1, 0, 1, now, new[]
                {
                    new SessionUsageEntry("cl-mp-1", "Claude Session", "Repo", @"D:\Repo", SessionSurfaceKind.T3, false, SessionDataState.SqliteExact, null, null, null, 1, nowMs - 1_000, nowMs - 1_000,
                        new[] { new GenerationTurnBucket(nowMs - 1_000, "claude-opus-5-5", "Claude Opus 5.5", "Anthropic Claude", 1, 50, 15, 40, 1_000, 100) },
                        TokenProviderKind.Claude),
                });

                var providers = new ITokenUsageProvider[]
                {
                    new StubReadyProvider(agScan, TokenProviderKind.Antigravity),
                    new StubReadyProvider(cxScan, TokenProviderKind.Codex),
                    new StubReadyProvider(clScan, TokenProviderKind.Claude),
                };

                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                var win = new TokenUsageWindow(providers, initialZoom: 1.0, initialProviderId: "codex")
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = -20_000,
                    Top = -20_000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                };

                var providerEvents = new List<TokenProviderKind?>();
                win.ProviderChanged += p => providerEvents.Add(p);

                win.Show();
                var scanTask = win.RunScanAsync(forceRescan: false);
                var frame = new DispatcherFrame();
                _ = scanTask.ContinueWith(
                    _ => win.Dispatcher.BeginInvoke(() => frame.Continue = false),
                    TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                scanTask.GetAwaiter().GetResult();
                win.UpdateLayout();

                AssertEqual(win.SelectedProvider, (TokenProviderKind?)TokenProviderKind.Codex, "Restores initialProviderId='codex'");
                AssertEqual(providerEvents.Count, 0, "No spurious ProviderChanged during initial load");
                AssertEqual(win.VisibleModelsRowCount >= 0, true, "Initial state rendered");
                AssertEqual(win.AreTablePagersCentered, true, "Table pagers are centered across all 3 tabs");
                AssertEqual(win.IsProviderStackOptionVisible, false, "Single-provider tab hides ProviderStack chart mode");
                AssertEqual(win.ActiveChartMode, TokenUsageWindow.ChartDisplayMode.Line, "Single-provider tab defaults to Line chart mode");
                AssertEqual(win.IsLineStackedAreaActive, false, "Single-provider Line chart uses single area curve");
                AssertEqual(win.IsProviderLegendVisible, false, "Single-provider Line chart hides multi-provider legend");
                AssertEqual(win.IsMixProvidersMode, false, "Single-provider tab keeps Mix bar in token-types mode");
                AssertEqual(win.IsRightBreakdownProvidersMode, false, "Single-provider tab keeps right card on Surfaces");

                win.SelectProvider(null);
                win.UpdateLayout();
                AssertEqual(win.SelectedProvider, (TokenProviderKind?)null, "Switched to All tab");
                AssertEqual(providerEvents.Count, 1, "ProviderChanged fired exactly once for All");
                AssertEqual(providerEvents[0], (TokenProviderKind?)null, "ProviderChanged reported null for All");
                AssertEqual(win.IsProviderStackOptionVisible, true, "All tab exposes ProviderStack chart mode alongside Line & TokenStack");
                AssertEqual(win.ActiveChartMode, TokenUsageWindow.ChartDisplayMode.ProviderStack, "All tab defaults to ProviderStack chart mode");
                AssertEqual(win.IsProviderLegendVisible, true, "All tab ProviderStack mode shows provider legend");
                AssertEqual(win.IsMixProvidersMode, true, "All tab defaults Mix bar to Providers mode");
                AssertEqual(win.IsRightBreakdownProvidersMode, true, "All tab defaults right breakdown card to Providers");
                AssertEqual(win.VisibleProvidersBreakdownRowCount, 3, "All tab populates 3 provider breakdown rows");

                // Verify all 3 chart modes (Line -> Stacked Area, TokenStack, ProviderStack) work cleanly in All mode
                win.SetChartDisplayMode(TokenUsageWindow.ChartDisplayMode.Line);
                win.UpdateLayout();
                AssertEqual(win.ActiveChartMode, TokenUsageWindow.ChartDisplayMode.Line, "All tab supports Line mode");
                AssertEqual(win.IsLineStackedAreaActive, true, "All tab Line mode renders multi-provider Stacked Area");
                AssertEqual(win.IsProviderLegendVisible, true, "All tab Line Stacked Area keeps provider legend visible");

                win.SetChartDisplayMode(TokenUsageWindow.ChartDisplayMode.TokenStack);
                win.UpdateLayout();
                AssertEqual(win.ActiveChartMode, TokenUsageWindow.ChartDisplayMode.TokenStack, "All tab preserves TokenStack mode");
                AssertEqual(win.IsLineStackedAreaActive, false, "TokenStack disables Stacked Area flag");
                AssertEqual(win.IsProviderLegendVisible, false, "TokenStack hides provider legend");

                // Verify Mix bar and Right breakdown toggles work cleanly in All mode
                win.SetMixBarProviders(false);
                win.UpdateLayout();
                AssertEqual(win.IsMixProvidersMode, false, "Mix bar switches to token Types in All mode");
                win.SetMixBarProviders(true);
                win.UpdateLayout();
                AssertEqual(win.IsMixProvidersMode, true, "Mix bar switches back to Providers in All mode");

                win.SetRightBreakdownProviders(false);
                win.UpdateLayout();
                AssertEqual(win.IsRightBreakdownProvidersMode, false, "Right card switches to Surfaces in All mode");
                win.SetRightBreakdownProviders(true);
                win.UpdateLayout();
                AssertEqual(win.IsRightBreakdownProvidersMode, true, "Right card switches back to Providers in All mode");

                // Exercise Sessions, Models, and Workspaces tabs in All mode (provider badges + stacked workspace bars)
                win.SelectDetailTab("Sessions");
                win.UpdateLayout();
                win.SelectDetailTab("Workspaces");
                win.UpdateLayout();
                AssertEqual(win.VisibleWorkspacesRowCount, 1, "All tab merges shared workspace across all 3 providers");
                win.SelectDetailTab("Models");
                win.UpdateLayout();
                AssertEqual(win.VisibleModelsRowCount, 3, "All tab aggregates models across Antigravity, Codex, and Claude");

                // Switching to single-provider tab hides ProviderStack and restores single preference;
                // returning to All restores user's remembered All chart mode (TokenStack).
                win.SelectProvider(TokenProviderKind.Claude);
                win.UpdateLayout();
                AssertEqual(win.SelectedProvider, (TokenProviderKind?)TokenProviderKind.Claude, "Switched to Claude tab");
                AssertEqual(providerEvents.Count, 2, "ProviderChanged fired once for Claude");
                AssertEqual(providerEvents[1], (TokenProviderKind?)TokenProviderKind.Claude, "ProviderChanged reported Claude");
                AssertEqual(win.VisibleModelsRowCount, 1, "Claude tab shows only Claude model");
                AssertEqual(win.IsProviderStackOptionVisible, false, "Claude tab hides ProviderStack option");
                AssertEqual(win.ActiveChartMode, TokenUsageWindow.ChartDisplayMode.Line, "Claude tab restores single-provider Line preference");
                AssertEqual(win.IsLineStackedAreaActive, false, "Claude tab Line mode does not use Stacked Area");
                AssertEqual(win.IsProviderLegendVisible, false, "Claude tab hides provider legend");

                win.SelectProvider(null);
                win.UpdateLayout();
                AssertEqual(win.ActiveChartMode, TokenUsageWindow.ChartDisplayMode.TokenStack, "Returning to All restores remembered All chart mode");
                win.SetChartDisplayMode(TokenUsageWindow.ChartDisplayMode.ProviderStack);
                win.UpdateLayout();
                AssertEqual(win.ActiveChartMode, TokenUsageWindow.ChartDisplayMode.ProviderStack, "Switching back to ProviderStack succeeds");

                win.Close();
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadError is not null)
            throw new InvalidOperationException($"STA multi-provider test failed: {threadError}", threadError);
    }

    private static void TestTokenUsageWindowPreferencesPersistence()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "cockpit_dash_prefs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                long nowMs = now.ToUnixTimeMilliseconds();

                var agScan = new TokenScanReport("ide", "cli", true, false, 1, 1, 0, 1, now, new[]
                {
                    new SessionUsageEntry("ag-p-1", "AG Session", "Repo", @"D:\Repo", SessionSurfaceKind.VsCode, false, SessionDataState.SqliteExact, null, null, null, 2, nowMs - 5_000, nowMs - 5_000,
                        new[] { new GenerationTurnBucket(nowMs - 5_000, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 1, 100, 10, 20, 500, 0) },
                        TokenProviderKind.Antigravity),
                });
                var cxScan = new TokenScanReport("sess", "codex", true, true, 1, 1, 0, 1, now, new[]
                {
                    new SessionUsageEntry("cx-p-1", "Codex Session", "Repo", @"D:\Repo", SessionSurfaceKind.Cli, true, SessionDataState.SqliteExact, null, null, null, 1, nowMs - 3_000, nowMs - 3_000,
                        new[] { new GenerationTurnBucket(nowMs - 3_000, "gpt-6.2-sol", "GPT-6.2 Sol", "OpenAI", 1, 200, 20, 30, 800, 0) },
                        TokenProviderKind.Codex),
                });
                var clScan = new TokenScanReport("proj", "claude", true, true, 1, 1, 0, 1, now, new[]
                {
                    new SessionUsageEntry("cl-p-1", "Claude Session", "Repo", @"D:\Repo", SessionSurfaceKind.T3, false, SessionDataState.SqliteExact, null, null, null, 1, nowMs - 1_000, nowMs - 1_000,
                        new[] { new GenerationTurnBucket(nowMs - 1_000, "claude-opus-5-5", "Claude Opus 5.5", "Anthropic Claude", 1, 50, 15, 40, 1_000, 100) },
                        TokenProviderKind.Claude),
                });

                var providers = new ITokenUsageProvider[]
                {
                    new StubReadyProvider(agScan, TokenProviderKind.Antigravity),
                    new StubReadyProvider(cxScan, TokenProviderKind.Codex),
                    new StubReadyProvider(clScan, TokenProviderKind.Claude),
                };

                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                static void WaitScan(TokenUsageWindow w)
                {
                    var task = w.RunScanAsync(forceRescan: false);
                    var f = new DispatcherFrame();
                    _ = task.ContinueWith(
                        _ => w.Dispatcher.BeginInvoke(() => f.Continue = false),
                        TaskScheduler.Default);
                    Dispatcher.PushFrame(f);
                    task.GetAwaiter().GetResult();
                    w.UpdateLayout();
                }

                // 1. Open window #1 with defaults and change every setting
                var win1 = new TokenUsageWindow(providers, initialZoom: 1.0, initialProviderId: "antigravity")
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = -20_000,
                    Top = -20_000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                };

                DashboardPreferences? savedPrefs = null;
                TokenProviderKind? savedProvider = TokenProviderKind.Antigravity;
                int prefNotifications = 0;
                win1.PreferencesChanged += p =>
                {
                    savedPrefs = p;
                    prefNotifications++;
                };
                win1.ProviderChanged += p => savedProvider = p;

                win1.Show();
                WaitScan(win1);
                AssertEqual(prefNotifications, 0, "Initial open emits zero spurious PreferencesChanged events");

                win1.SelectProvider(null);
                win1.SetChartDisplayMode(TokenUsageWindow.ChartDisplayMode.Line);
                win1.SetChartMetric(ChartMetricKind.CostUsd);
                win1.SetPeriod(90);
                win1.SetGranularity(ChartGranularity.ByHour);
                win1.SetMixBarProviders(false);
                win1.SetHeatmapHalfYear(false);
                win1.SetRightBreakdownProviders(false);
                win1.SelectDetailTab("Workspaces");
                win1.SortWorkspacesBy("Cost");
                win1.SetHideEmptySessions(false);
                win1.SetGroupSubagents(false);

                // Also customize single-provider chart mode separately from All mode
                win1.SelectProvider(TokenProviderKind.Claude);
                win1.SetChartDisplayMode(TokenUsageWindow.ChartDisplayMode.TokenStack);
                win1.SelectProvider(null);
                win1.UpdateLayout();
                win1.Close();

                Assert(savedPrefs is not null, "PreferencesChanged fired when modifying dashboard settings");
                string cfgPath = Path.Combine(tempDir, "cockpit-overlay.json");
                var cfg = new OverlayConfig
                {
                    DashboardProvider = OverlayConfig.FormatDashboardProvider(savedProvider),
                    DashboardZoom = 1.15,
                    Dashboard = savedPrefs!.Clone(),
                };
                cfg.Save(cfgPath);

                // 2. Open window #2 from reloaded OverlayConfig (simulating full process restart)
                var reloaded = OverlayConfig.Load(cfgPath);
                var win2 = new TokenUsageWindow(
                    providers,
                    reloaded.DashboardZoom,
                    reloaded.DashboardProvider,
                    reloaded.Dashboard)
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = -20_000,
                    Top = -20_000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                };

                int win2PrefEvents = 0;
                win2.PreferencesChanged += _ => win2PrefEvents++;

                win2.Show();
                WaitScan(win2);

                AssertEqual(win2PrefEvents, 0, "Restored window emits zero spurious PreferencesChanged events during load");
                AssertEqual(win2.SelectedProvider, (TokenProviderKind?)null, "Restores All provider tab");
                AssertEqual(win2.ActiveChartMode, TokenUsageWindow.ChartDisplayMode.Line, "Restores Line chart mode in All tab");
                AssertEqual(win2.SelectedChartMetric, ChartMetricKind.CostUsd, "Restores CostUsd chart metric");
                AssertEqual(win2.SelectedPeriodDays, (int?)90, "Restores 90d period");
                AssertEqual(win2.SelectedGranularity, ChartGranularity.ByHour, "Restores ByHour granularity");
                AssertEqual(win2.IsMixProvidersMode, false, "Restores Mix bar to Types");
                AssertEqual(win2.IsHeatmapHalfYear, false, "Restores 1y heatmap span");
                AssertEqual(win2.IsRightBreakdownProvidersMode, false, "Restores right card to Surfaces");
                AssertEqual(win2.ActiveDetailTab, "Workspaces", "Restores Workspaces detail tab");
                AssertEqual(win2.IsHideEmptySessions, false, "Restores HideEmptySessions=false");
                AssertEqual(win2.IsGroupSubagents, false, "Restores GroupSubagents=false");
                AssertEqual(win2.WorkspacesSortState.Col, "Cost", "Restores Workspaces sort column");
                AssertEqual(win2.WorkspacesSortState.Desc, true, "Restores Workspaces sort direction");

                // Verify single-provider chart mode was remembered separately as TokenStack
                win2.SelectProvider(TokenProviderKind.Claude);
                win2.UpdateLayout();
                AssertEqual(win2.ActiveChartMode, TokenUsageWindow.ChartDisplayMode.TokenStack, "Restores remembered single-provider TokenStack mode");

                win2.Close();
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        try { Directory.Delete(tempDir, recursive: true); } catch { }

        if (threadError is not null)
            throw new InvalidOperationException($"STA preferences persistence test failed: {threadError}", threadError);
    }

    private static void TestMultiProviderAggregationBreakdowns()
    {
        var now = new DateTimeOffset(2026, 12, 9, 15, 0, 0, TimeSpan.FromHours(3));
        long day0Ms = now.AddHours(-2).ToUnixTimeMilliseconds();          // today: Claude > Antigravity > Codex
        long day1Ms = now.AddDays(-2).ToUnixTimeMilliseconds();           // 2 days ago: Codex only

        var report = new TokenScanReport(
            IdeDataDir: "ide",
            CliDataDir: "cli",
            IdeDirExists: true,
            CliDirExists: true,
            DbFilesChecked: 4,
            CacheHits: 4,
            CacheMisses: 0,
            DurationMs: 4,
            SyncedAt: now,
            Sessions: new[]
            {
                // Antigravity: 600K tokens total (with speed timing data), shared workspace
                new SessionUsageEntry(
                    ConversationId: "ag-bd-1",
                    Title: "AG Task",
                    WorkspaceName: "SharedRepo",
                    WorkspacePath: @"D:\Work\SharedRepo",
                    Surface: SessionSurfaceKind.VsCode,
                    IsCliBacking: false,
                    DataState: SessionDataState.SqliteExact,
                    AgentName: null,
                    ParentConversationId: null,
                    GroupId: null,
                    StepCount: 6,
                    CreatedAtMs: day0Ms,
                    LastModifiedAtMs: day0Ms,
                    Buckets: new[]
                    {
                        new GenerationTurnBucket(day0Ms, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 4, 100_000, 10_000, 40_000, 450_000, 0, 1_200, 4_000, 4, 50_000),
                    },
                    Provider: TokenProviderKind.Antigravity),

                // Claude: 1.5M tokens total (no speed timing), higher cost, shared workspace
                new SessionUsageEntry(
                    ConversationId: "cl-bd-1",
                    Title: "Claude Task",
                    WorkspaceName: "SharedRepo",
                    WorkspacePath: @"D:\Work\SharedRepo",
                    Surface: SessionSurfaceKind.T3,
                    IsCliBacking: false,
                    DataState: SessionDataState.SqliteExact,
                    AgentName: null,
                    ParentConversationId: null,
                    GroupId: null,
                    StepCount: 3,
                    CreatedAtMs: day0Ms,
                    LastModifiedAtMs: day0Ms,
                    Buckets: new[]
                    {
                        new GenerationTurnBucket(day0Ms, "claude-opus-5-5", "Claude Opus 5.5", "Anthropic Claude", 3, 200_000, 50_000, 150_000, 1_000_000, 100_000),
                    },
                    Provider: TokenProviderKind.Claude),

                // Codex today: 200K tokens in shared workspace
                new SessionUsageEntry(
                    ConversationId: "cx-bd-1",
                    Title: "Codex Today",
                    WorkspaceName: "SharedRepo",
                    WorkspacePath: @"D:\Work\SharedRepo",
                    Surface: SessionSurfaceKind.Cli,
                    IsCliBacking: true,
                    DataState: SessionDataState.SqliteExact,
                    AgentName: null,
                    ParentConversationId: null,
                    GroupId: null,
                    StepCount: 2,
                    CreatedAtMs: day0Ms,
                    LastModifiedAtMs: day0Ms,
                    Buckets: new[]
                    {
                        new GenerationTurnBucket(day0Ms, "gpt-6.2-sol", "GPT-6.2 Sol", "OpenAI", 2, 50_000, 5_000, 15_000, 130_000, 0),
                    },
                    Provider: TokenProviderKind.Codex),

                // Codex 2 days ago: 100K tokens in second workspace
                new SessionUsageEntry(
                    ConversationId: "cx-bd-2",
                    Title: "Codex Earlier",
                    WorkspaceName: "CodexOnlyRepo",
                    WorkspacePath: @"D:\Work\CodexOnlyRepo",
                    Surface: SessionSurfaceKind.Cli,
                    IsCliBacking: true,
                    DataState: SessionDataState.SqliteExact,
                    AgentName: null,
                    ParentConversationId: null,
                    GroupId: null,
                    StepCount: 5,
                    CreatedAtMs: day1Ms,
                    LastModifiedAtMs: day1Ms,
                    Buckets: new[]
                    {
                        new GenerationTurnBucket(day1Ms, "gpt-6.2-sol", "GPT-6.2 Sol", "OpenAI", 5, 20_000, 5_000, 15_000, 60_000, 0),
                    },
                    Provider: TokenProviderKind.Codex),
            });

        var snap = TokenUsageAggregator.Build(report, new TokenDashboardFilter { PeriodDays = 30, Provider = null }, nowOverride: now);

        // 1. Snapshot.Providers sorted descending by TotalTokens: Claude (1.5M) > Antigravity (600K) > Codex (300K)
        AssertEqual(snap.Providers.Count, 3, "Snapshot has 3 provider rows");
        AssertEqual(snap.Providers[0].Provider, TokenProviderKind.Claude, "Top provider by tokens is Claude");
        AssertEqual(snap.Providers[1].Provider, TokenProviderKind.Antigravity, "2nd provider by tokens is Antigravity");
        AssertEqual(snap.Providers[2].Provider, TokenProviderKind.Codex, "3rd provider by tokens is Codex");
        AssertEqual(snap.Providers[0].TotalTokens, 1_500_000L, "Claude total tokens");
        AssertEqual(snap.Providers[1].TotalTokens, 600_000L, "Antigravity total tokens");
        AssertEqual(snap.Providers[2].TotalTokens, 300_000L, "Codex total tokens");
        Assert(Math.Abs(snap.Providers.Sum(p => p.SharePercent) - 100.0) < 0.05, "Provider SharePercent sums to ~100%");
        Assert(Math.Abs(snap.Providers.Sum(p => p.CostSharePercent) - 100.0) < 0.05, "Provider CostSharePercent sums to ~100%");
        AssertEqual(snap.Providers[0].HasSpeedData, false, "Claude HasSpeedData=false");
        AssertEqual(snap.Providers[1].HasSpeedData, true, "Antigravity HasSpeedData=true");
        AssertEqual(snap.Providers[2].HasSpeedData, false, "Codex HasSpeedData=false");

        // 2. ChartBucketPoint.Providers for today contains all 3 providers sorted descending
        var todayDate = now.ToLocalTime().Date;
        var todayBucket = snap.ChartPoints.Single(c => c.BucketStartLocal.Date == todayDate);
        AssertEqual(todayBucket.Providers.Count, 3, "Today chart bucket has 3 provider slices");
        AssertEqual(todayBucket.Providers[0].Provider, TokenProviderKind.Claude, "Today chart bucket top slice is Claude");
        AssertEqual(todayBucket.Providers[1].Provider, TokenProviderKind.Antigravity, "Today chart bucket 2nd slice is Antigravity");
        AssertEqual(todayBucket.Providers[2].Provider, TokenProviderKind.Codex, "Today chart bucket 3rd slice is Codex");
        AssertEqual(todayBucket.Providers.Sum(p => p.TotalTokens), todayBucket.TotalTokens, "Chart bucket slices sum to TotalTokens");

        // Verify OrderProviderSlicesDescending sorts strictly descending by requested metric & falls back to TotalTokens for speed
        var byTurns = TokenUsageAggregator.OrderProviderSlicesDescending(todayBucket.Providers, ChartMetricKind.TurnCount);
        AssertEqual(byTurns[0].Provider, TokenProviderKind.Antigravity, "Ordered by TurnCount puts AG (4 turns) first");
        AssertEqual(byTurns[1].Provider, TokenProviderKind.Claude, "Ordered by TurnCount puts Claude (3 turns) second");
        AssertEqual(byTurns[2].Provider, TokenProviderKind.Codex, "Ordered by TurnCount puts Codex (2 turns) third");

        var bySpeedFallback = TokenUsageAggregator.OrderProviderSlicesDescending(todayBucket.Providers, ChartMetricKind.TokensPerSecond);
        AssertEqual(bySpeedFallback[0].Provider, TokenProviderKind.Claude, "Non-summable metric falls back to TotalTokens descending");

        // 3. HeatmapDayCell.DominantProvider & ProviderBreakdown + SliceHeatmap preservation
        var hmToday = snap.Heatmap.Cells.Single(c => !c.IsOutOfRange && c.DateLocal.Date == todayDate);
        AssertEqual(hmToday.DominantProvider, (TokenProviderKind?)TokenProviderKind.Claude, "Heatmap today dominant provider is Claude");
        AssertEqual(hmToday.Providers.Count, 3, "Heatmap today carries 3 provider slices");
        AssertEqual(hmToday.Providers[0].Provider, TokenProviderKind.Claude, "Heatmap today tooltip order starts with Claude");
        AssertEqual(hmToday.Providers[1].Provider, TokenProviderKind.Antigravity, "Heatmap today tooltip order 2nd is AG");
        AssertEqual(hmToday.Providers[2].Provider, TokenProviderKind.Codex, "Heatmap today tooltip order 3rd is Codex");

        var earlierDate = now.AddDays(-2).ToLocalTime().Date;
        var hmEarlier = snap.Heatmap.Cells.Single(c => !c.IsOutOfRange && c.DateLocal.Date == earlierDate);
        AssertEqual(hmEarlier.DominantProvider, (TokenProviderKind?)TokenProviderKind.Codex, "Heatmap earlier day dominant provider is Codex");
        AssertEqual(hmEarlier.Providers.Count, 1, "Heatmap earlier day has 1 provider slice");

        var slicedHm = TokenUsageAggregator.SliceHeatmap(snap.Heatmap, 26);
        var slicedToday = slicedHm.Cells.Single(c => !c.IsOutOfRange && c.DateLocal.Date == todayDate);
        AssertEqual(slicedToday.DominantProvider, (TokenProviderKind?)TokenProviderKind.Claude, "SliceHeatmap preserves DominantProvider");
        AssertEqual(slicedToday.Providers.Count, 3, "SliceHeatmap preserves ProviderBreakdown");

        // 4. WorkspaceUsageRow.Providers sorted descending by TotalTokens
        var sharedWs = snap.Workspaces.Single(w => w.Name == "SharedRepo");
        AssertEqual(sharedWs.Providers.Count, 3, "SharedRepo workspace tracks all 3 providers");
        AssertEqual(sharedWs.Providers[0].Provider, TokenProviderKind.Claude, "SharedRepo top provider is Claude");
        AssertEqual(sharedWs.Providers[1].Provider, TokenProviderKind.Antigravity, "SharedRepo 2nd provider is Antigravity");
        AssertEqual(sharedWs.Providers[2].Provider, TokenProviderKind.Codex, "SharedRepo 3rd provider is Codex");
        AssertEqual(sharedWs.Providers.Sum(p => p.TotalTokens), sharedWs.TotalTokens, "SharedRepo provider slices sum to TotalTokens");

        // 5. Stacked Area visibility threshold & non-overlapping hover rings
        // Scenario 1: Tiny Codex slice (0.366M vs 300M ceiling, ~0.22px) on top of Claude (49.24M) & AG (221.3M)
        var screenshotHeights = new[] { 132.78, 29.54, 0.22 };
        var screenshotSlices = new[] { 221_300_000.0, 49_240_000.0, 366_000.0 };
        var screenshotYs = new[] { 71.22, 41.68, 41.46 };
        AssertEqual(
            TokenUsageWindow.ResolveVisibleTopLayerIndex(screenshotHeights, screenshotSlices),
            1,
            "Tiny <2.5px Codex layer does not steal top visible outline/dot from Claude");
        var screenshotRings = TokenUsageWindow.SelectNonOverlappingHoverLayerIndices(screenshotSlices, screenshotYs);
        AssertEqual(screenshotRings.Count, 2, "Hover rings keep AG and Claude while suppressing overlapping 0.22px Codex");
        AssertEqual(screenshotRings[0], 0, "1st ring is AG");
        AssertEqual(screenshotRings[1], 1, "2nd ring is Claude");

        // Scenario 2: Significant Codex contribution (55M, 33px) shows all 3 rings and Codex on top
        var multiHeights = new[] { 12.0, 51.0, 33.0 };
        var multiSlices = new[] { 20_000_000.0, 85_000_000.0, 55_000_000.0 };
        var multiYs = new[] { 192.0, 141.0, 108.0 };
        AssertEqual(
            TokenUsageWindow.ResolveVisibleTopLayerIndex(multiHeights, multiSlices),
            2,
            "Visible Codex layer (>2.5px) owns top outline/dot");
        var multiRings = TokenUsageWindow.SelectNonOverlappingHoverLayerIndices(multiSlices, multiYs);
        AssertEqual(multiRings.Count, 3, "Well-separated layers show all 3 hover rings");

        // Scenario 3: Very small day where every layer is <2.5px picks dominant provider
        var tinyHeights = new[] { 0.9, 0.18, 0.06 };
        var tinySlices = new[] { 1_500_000.0, 300_000.0, 100_000.0 };
        AssertEqual(
            TokenUsageWindow.ResolveVisibleTopLayerIndex(tinyHeights, tinySlices),
            0,
            "Sub-threshold day falls back to largest contributor (AG)");
    }

    private static void CreateSummariesDb(
        string dbPath,
        IEnumerable<(string Id, string Title, string Preview, int Steps, string ModTime, string WsUris, string Source, string Agent, string ParentId, int Depth, string GroupId)> rows)
    {
        using var db = WinSqlite3.Database.OpenReadWriteCreate(dbPath);
        db.Execute("""
            CREATE TABLE conversation_summaries (
                conversation_id TEXT PRIMARY KEY,
                title TEXT NOT NULL DEFAULT '',
                preview TEXT NOT NULL DEFAULT '',
                step_count INTEGER NOT NULL DEFAULT 0,
                last_modified_time DATETIME NOT NULL,
                workspace_uris TEXT NOT NULL,
                status TEXT NOT NULL DEFAULT '',
                source TEXT NOT NULL DEFAULT '',
                project_id TEXT NOT NULL DEFAULT '',
                agent_name TEXT NOT NULL DEFAULT '',
                parent_conversation_id TEXT NOT NULL DEFAULT '',
                nesting_depth INTEGER NOT NULL DEFAULT 0,
                group_id TEXT NOT NULL DEFAULT ''
            );
            """);

        using var ins = db.Prepare("""
            INSERT INTO conversation_summaries
            (conversation_id, title, preview, step_count, last_modified_time, workspace_uris, source, agent_name, parent_conversation_id, nesting_depth, group_id)
            VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11);
            """);

        foreach (var r in rows)
        {
            ins.Reset();
            ins.BindText(1, r.Id);
            ins.BindText(2, r.Title);
            ins.BindText(3, r.Preview);
            ins.BindInt64(4, r.Steps);
            ins.BindText(5, r.ModTime);
            ins.BindText(6, r.WsUris);
            ins.BindText(7, r.Source);
            ins.BindText(8, r.Agent);
            ins.BindText(9, r.ParentId);
            ins.BindInt64(10, r.Depth);
            ins.BindText(11, r.GroupId);
            ins.StepDone();
        }
    }

    private static void CreateConversationDb(
        string dbPath,
        string cascadeId,
        int sourceCode,
        string workspaceUri,
        long stepSec,
        IReadOnlyList<(long ModelEnum, string DisplayName, long Input, long Thinking, long Output, long CacheRead)> calls)
    {
        var withMsgIds = calls
            .Select(c => (c.ModelEnum, c.DisplayName, c.Input, c.Thinking, c.Output, c.CacheRead, (string?)null))
            .ToArray();
        CreateConversationDb(dbPath, cascadeId, sourceCode, workspaceUri, stepSec, withMsgIds);
    }

    private static void CreateConversationDb(
        string dbPath,
        string cascadeId,
        int sourceCode,
        string workspaceUri,
        long stepSec,
        IReadOnlyList<(long ModelEnum, string DisplayName, long Input, long Thinking, long Output, long CacheRead, string? MessageId)> calls)
    {
        using var db = WinSqlite3.Database.OpenReadWriteCreate(dbPath);
        db.Execute("""
            CREATE TABLE trajectory_meta (trajectory_id TEXT PRIMARY KEY, cascade_id TEXT, trajectory_type INTEGER, source INTEGER);
            CREATE TABLE steps (idx INTEGER PRIMARY KEY, step_type INTEGER NOT NULL DEFAULT 0, metadata BLOB);
            CREATE TABLE gen_metadata (idx INTEGER PRIMARY KEY, data BLOB);
            CREATE TABLE trajectory_metadata_blob (id TEXT PRIMARY KEY, data BLOB);
            """);

        using (var stMeta = db.Prepare("INSERT INTO trajectory_meta (trajectory_id, cascade_id, trajectory_type, source) VALUES (?1, ?2, 4, ?3)"))
        {
            stMeta.BindText(1, Guid.NewGuid().ToString());
            stMeta.BindText(2, cascadeId);
            stMeta.BindInt64(3, sourceCode);
            stMeta.StepDone();
        }

        var trajBlob = ProtoConcat(
            ProtoBytes(1, ProtoString(1, workspaceUri)),
            ProtoBytes(2, ProtoVarint(1, stepSec)),
            ProtoString(6, cascadeId));
        using (var stTraj = db.Prepare("INSERT INTO trajectory_metadata_blob (id, data) VALUES ('main', ?1)"))
        {
            stTraj.BindBlob(1, trajBlob);
            stTraj.StepDone();
        }

        using var stStep = db.Prepare("INSERT INTO steps (idx, step_type, metadata) VALUES (?1, 15, ?2)");
        using var stGen = db.Prepare("INSERT INTO gen_metadata (idx, data) VALUES (?1, ?2)");

        for (int i = 0; i < calls.Count; i++)
        {
            var c = calls[i];
            int stepIdx = i + 1;
            var stepMeta = ProtoBytes(1, ProtoVarint(1, stepSec + i * 10));
            stStep.Reset();
            stStep.BindInt64(1, stepIdx);
            stStep.BindBlob(2, stepMeta);
            stStep.StepDone();

            var uMsg = string.IsNullOrEmpty(c.MessageId)
                ? ProtoConcat(
                    ProtoVarint(1, c.ModelEnum),
                    ProtoVarint(2, c.Input),
                    ProtoVarint(3, c.Thinking + c.Output),
                    ProtoVarint(5, c.CacheRead),
                    ProtoVarint(6, 24),
                    ProtoVarint(9, c.Output),
                    ProtoVarint(10, c.Thinking))
                : ProtoConcat(
                    ProtoVarint(1, c.ModelEnum),
                    ProtoVarint(2, c.Input),
                    ProtoVarint(3, c.Thinking + c.Output),
                    ProtoVarint(5, c.CacheRead),
                    ProtoVarint(6, 24),
                    ProtoString(7, c.MessageId),
                    ProtoVarint(9, c.Output),
                    ProtoVarint(10, c.Thinking));
            var gMsg = ProtoConcat(
                ProtoVarint(3, c.ModelEnum),
                ProtoBytes(4, uMsg),
                ProtoString(21, c.DisplayName));
            var top = ProtoConcat(
                ProtoBytes(2, new[] { (byte)stepIdx }),
                ProtoBytes(1, gMsg));

            stGen.Reset();
            stGen.BindInt64(1, i);
            stGen.BindBlob(2, top);
            stGen.StepDone();
        }
    }

    private static byte[] ProtoVarint(int fieldNumber, long value)
    {
        var list = new List<byte>(12);
        WriteRawVarint(list, (ulong)((fieldNumber << 3) | ProtobufReader.WireVarint));
        WriteRawVarint(list, unchecked((ulong)value));
        return list.ToArray();
    }

    private static byte[] ProtoBytes(int fieldNumber, byte[] payload)
    {
        var list = new List<byte>(8 + payload.Length);
        WriteRawVarint(list, (ulong)((fieldNumber << 3) | ProtobufReader.WireLengthDelimited));
        WriteRawVarint(list, (ulong)payload.Length);
        list.AddRange(payload);
        return list.ToArray();
    }

    private static byte[] ProtoString(int fieldNumber, string text) =>
        ProtoBytes(fieldNumber, Encoding.UTF8.GetBytes(text));

    private static byte[] ProtoKv(string key, string value) =>
        ProtoConcat(ProtoString(1, key), ProtoString(2, value));

    private static byte[] ProtoConcat(params byte[][] parts)
    {
        int len = 0;
        foreach (var p in parts) len += p.Length;
        var res = new byte[len];
        int pos = 0;
        foreach (var p in parts)
        {
            Buffer.BlockCopy(p, 0, res, pos, p.Length);
            pos += p.Length;
        }
        return res;
    }

    private static void WriteRawVarint(List<byte> target, ulong value)
    {
        while (value >= 0x80)
        {
            target.Add((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        target.Add((byte)value);
    }

    private static void TestWidgetAppearanceWindowLifecycle()
    {
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var win = new WidgetAppearanceWindow();
                int changeEvents = 0;
                int autostartEvents = 0;
                win.SettingsChanged += () => changeEvents++;
                win.AutostartToggled += _ => autostartEvents++;

                var input = new OverlayConfig
                {
                    WidgetStyle = OverlayConfig.WidgetStyleBars,
                    WidgetFont = "Custom Test Font",
                    ColorLevels = false,
                    ContextBar = false,
                    WidgetShowIcon = true,
                    WidgetShowBarLabels = false,
                    WidgetShowBarPercent = true,
                    WidgetBarTimeAlign = OverlayConfig.BarTimeAlignCenter,
                    WidgetPinned = true,
                    WidgetFixedPosition = true,
                    WidgetFontScale = 1.20,
                    WidgetPaddingX = 16,
                    WidgetGap = 14,
                    WidgetBarWidth = 72,
                    WidgetBarHeight = 7.5,
                    WidgetIconSize = 21,
                    PopupBlurMode = OverlayConfig.PopupBlurSimple,
                    PopupOpacity = 40,
                    UpdateMode = OverlayConfig.UpdateModeNotify,
                };

                win.LoadFromConfig(input);
                win.SetAutostartState(true);
                AssertEqual(changeEvents, 0, "LoadFromConfig/SetAutostartState must not fire SettingsChanged");
                AssertEqual(autostartEvents, 0, "SetAutostartState must not fire AutostartToggled");
                AssertEqual(win.ActiveTab, WidgetAppearanceWindow.TabWidget, "Default active tab is widget");
                Assert(win.AreBarsOptionsVisible, "Bars options should be visible in bars style");
                Assert(win.IsIconSizeVisible, "Icon size should be visible when icon is enabled");

                win.SelectTab(WidgetAppearanceWindow.TabLayout);
                AssertEqual(win.ActiveTab, WidgetAppearanceWindow.TabLayout, "ActiveTab switched to layout");
                win.SelectTab(WidgetAppearanceWindow.TabGlass);
                AssertEqual(win.ActiveTab, WidgetAppearanceWindow.TabGlass, "ActiveTab switched to glass");
                win.SelectTab(WidgetAppearanceWindow.TabApp);
                AssertEqual(win.ActiveTab, WidgetAppearanceWindow.TabApp, "ActiveTab switched to app");
                win.SetBackdrop(OverlayConfig.PopupBlurAcrylic, 70);
                win.SelectTab(WidgetAppearanceWindow.TabWidget);
                AssertEqual(win.ActiveTab, WidgetAppearanceWindow.TabWidget, "ActiveTab switched back to widget");

                var output = new OverlayConfig
                {
                    AntigravityEnabled = false,
                    CodexEnabled = false,
                    ClaudeEnabled = false,
                    CodexPollIntervalSeconds = 180,
                    ClaudePollIntervalSeconds = 420,
                    CodexCliPath = @"C:\bin\codex.exe",
                    ClaudeCliPath = @"C:\bin\claude.exe",
                };
                win.ApplyToConfig(output);
                AssertEqual(output.WidgetStyle, OverlayConfig.WidgetStyleBars, "Round-trip WidgetStyle");
                AssertEqual(output.WidgetFont, "Custom Test Font", "Round-trip custom WidgetFont");
                AssertEqual(output.ColorLevels, false, "Round-trip ColorLevels");
                AssertEqual(output.ContextBar, false, "Round-trip ContextBar");
                AssertEqual(output.WidgetShowIcon, true, "Round-trip WidgetShowIcon");
                AssertEqual(output.WidgetShowBarLabels, false, "Round-trip WidgetShowBarLabels");
                AssertEqual(output.WidgetShowBarPercent, true, "Round-trip WidgetShowBarPercent");
                AssertEqual(output.WidgetBarTimeAlign, OverlayConfig.BarTimeAlignCenter, "Round-trip WidgetBarTimeAlign");
                AssertEqual(output.WidgetPinned, true, "Round-trip WidgetPinned");
                AssertEqual(output.WidgetFixedPosition, true, "Round-trip WidgetFixedPosition");
                AssertEqual(output.WidgetFontScale, 1.20, "Round-trip WidgetFontScale");
                AssertEqual(output.WidgetPaddingX, 16, "Round-trip WidgetPaddingX");
                AssertEqual(output.WidgetGap, 14, "Round-trip WidgetGap");
                AssertEqual(output.WidgetBarWidth, 72, "Round-trip WidgetBarWidth");
                AssertEqual(output.WidgetBarHeight, 7.5, "Round-trip WidgetBarHeight");
                AssertEqual(output.WidgetIconSize, 21, "Round-trip WidgetIconSize");
                AssertEqual(output.PopupBlurMode, OverlayConfig.PopupBlurSimple, "Round-trip PopupBlurMode");
                AssertEqual(output.PopupOpacity, 40, "Round-trip PopupOpacity");
                AssertEqual(output.UpdateMode, OverlayConfig.UpdateModeNotify, "Round-trip UpdateMode");
                AssertEqual(output.AntigravityEnabled, false, "ApplyToConfig preserves AntigravityEnabled");
                AssertEqual(output.CodexEnabled, false, "ApplyToConfig preserves CodexEnabled");
                AssertEqual(output.ClaudeEnabled, false, "ApplyToConfig preserves ClaudeEnabled");
                AssertEqual(output.CodexPollIntervalSeconds, 180, "ApplyToConfig preserves CodexPollIntervalSeconds");
                AssertEqual(output.ClaudePollIntervalSeconds, 420, "ApplyToConfig preserves ClaudePollIntervalSeconds");
                AssertEqual(output.CodexCliPath, @"C:\bin\codex.exe", "ApplyToConfig preserves CodexCliPath");
                AssertEqual(output.ClaudeCliPath, @"C:\bin\claude.exe", "ApplyToConfig preserves ClaudeCliPath");

                var classicConfig = new OverlayConfig
                {
                    WidgetStyle = OverlayConfig.WidgetStyleClassic,
                    WidgetShowIcon = false,
                };
                win.LoadFromConfig(classicConfig);
                AssertEqual(changeEvents, 0, "Second LoadFromConfig must not fire SettingsChanged");
                Assert(!win.AreBarsOptionsVisible, "Bars options should hide in classic style");
                Assert(!win.IsIconSizeVisible, "Icon size should hide when icon is disabled");

                win.Close();
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadError is not null)
            throw new InvalidOperationException($"STA test failed: {threadError}", threadError);
    }

    private static void TestUiHostIpc()
    {
        Assert(!UiHostOptions.TryParse(Array.Empty<string>(), out _), "Пустые args не должны включать --ui-host");

        Assert(
            UiHostOptions.TryParse(
                new[] { "--ui-host", "--mode", "APPEARANCE", "--pipe", "TestPipe", "--anchor", "10,20,170,60,1.25", "--idle-exit-seconds", "15" },
                out var opts),
            "Должен распарситься --ui-host");
        AssertEqual(opts.Mode, "appearance", "UiHostOptions.Mode");
        AssertEqual(opts.PipeName, "TestPipe", "UiHostOptions.PipeName");
        AssertEqual(opts.IdleExitSeconds, 15, "UiHostOptions.IdleExitSeconds");
        Assert(opts.InitialAnchor is not null, "InitialAnchor не должен быть null");
        AssertEqual(opts.InitialAnchor!.Left, 10, "Anchor.Left");
        AssertEqual(opts.InitialAnchor.Bottom, 60, "Anchor.Bottom");
        AssertEqual(opts.InitialAnchor.Scale, 1.25, "Anchor.Scale");

        var now = DateTimeOffset.Parse("2026-12-08T12:00:00Z");
        var snap = new OverlaySnapshot(
            ConnectionState.Connected,
            "0.5.3",
            null,
            now,
            new AccountQuotaState(
                "acc-1",
                "user@example.com",
                "Main",
                true,
                false,
                "PRO",
                "ok",
                now,
                false,
                false,
                new QuotaWindow("gemini-5h", "5h", 85, now.AddHours(3), false),
                null,
                Array.Empty<QuotaWindow>()),
            Array.Empty<AccountQuotaState>());
        var ctx = new ActiveSessionContext("conv-1", "Session", "Gemini", "Google", SessionSurfaceKind.VsCode, 12000, 1000000, 1.2, now);

        var stateMsg = new HostToUiMessage
        {
            Type = "state",
            Snapshot = snap,
            IsRefreshing = false,
            ColorLevels = true,
            ShowContextBar = true,
            SessionContext = ctx,
            AutostartEnabled = true,
        };
        var stateJson = UiHostIpcProtocol.Serialize(stateMsg);
        Assert(stateJson.Contains("\"state\":\"Connected\"", StringComparison.Ordinal), "Enum ConnectionState должен быть строкой PascalCase");
        Assert(stateJson.Contains("\"surface\":\"VsCode\"", StringComparison.Ordinal), "Enum SessionSurfaceKind должен быть строкой PascalCase");
        Assert(stateJson.Contains("\"autostartEnabled\":true", StringComparison.Ordinal), "state должен сериализовать autostartEnabled");
        var roundState = UiHostIpcProtocol.DeserializeHostMessage(stateJson);
        Assert(roundState is not null && roundState.Type == "state", "Round-trip HostToUiMessage.state");
        AssertEqual(roundState!.Snapshot?.ActiveAccount?.Email, "user@example.com", "Round-trip Email");
        AssertEqual(roundState.SessionContext?.Surface, SessionSurfaceKind.VsCode, "Round-trip Surface");
        AssertEqual(roundState.AutostartEnabled, true, "Round-trip AutostartEnabled");

        var appearanceJson = UiHostIpcProtocol.Serialize(new HostToUiMessage
        {
            Type = "show_appearance",
            Anchor = new AnchorRectDto(1, 2, 3, 4, 1.25),
            AutostartEnabled = true,
        });
        var roundAppearance = UiHostIpcProtocol.DeserializeHostMessage(appearanceJson);
        AssertEqual(roundAppearance?.Type, "show_appearance", "Round-trip show_appearance");
        AssertEqual(roundAppearance?.AutostartEnabled, true, "Round-trip show_appearance AutostartEnabled");

        var popupJson = UiHostIpcProtocol.Serialize(new HostToUiMessage
        {
            Type = "show_popup",
            Anchor = new AnchorRectDto(1, 2, 3, 4, 1.5),
        });
        var roundPopup = UiHostIpcProtocol.DeserializeHostMessage(popupJson);
        AssertEqual(roundPopup?.Type, "show_popup", "Round-trip show_popup");
        AssertEqual(roundPopup?.Anchor?.Scale ?? 0, 1.5, "Round-trip popup anchor scale");

        var shutdownJson = UiHostIpcProtocol.Serialize(new HostToUiMessage { Type = "shutdown" });
        AssertEqual(UiHostIpcProtocol.DeserializeHostMessage(shutdownJson)?.Type, "shutdown", "Round-trip shutdown");

        foreach (var uiMsg in new[]
        {
            new UiToHostMessage { Type = "refresh" },
            new UiToHostMessage { Type = "center_widget" },
            new UiToHostMessage { Type = "switch_account", AccountId = "acc-42" },
            new UiToHostMessage { Type = "popup_hover", Inside = true },
            new UiToHostMessage { Type = "set_autostart", Enabled = true },
        })
        {
            var raw = UiHostIpcProtocol.Serialize(uiMsg);
            var back = UiHostIpcProtocol.DeserializeUiMessage(raw);
            AssertEqual(back?.Type, uiMsg.Type, "Round-trip UiToHostMessage.Type");
            AssertEqual(back?.AccountId, uiMsg.AccountId, "Round-trip UiToHostMessage.AccountId");
            AssertEqual(back?.Inside, uiMsg.Inside, "Round-trip UiToHostMessage.Inside");
            AssertEqual(back?.Enabled, uiMsg.Enabled, "Round-trip UiToHostMessage.Enabled");
        }

        // Loopback Named Pipe test
        var pipeName = "CockpitOverlay.Test." + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
        using var client = new UiHostPipeClient(pipeName);

        var received = new List<HostToUiMessage>();
        using var bothReceived = new ManualResetEventSlim(false);
        client.MessageReceived += m =>
        {
            lock (received)
            {
                received.Add(m);
                if (received.Count >= 2)
                    bothReceived.Set();
            }
        };

        var serverTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync().ConfigureAwait(false);
            using var reader = new StreamReader(server, new UTF8Encoding(false), false, 1024, leaveOpen: true);
            using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };

            var helloLine = await reader.ReadLineAsync().ConfigureAwait(false);
            var hello = UiHostIpcProtocol.DeserializeUiMessage(helloLine ?? string.Empty);
            AssertEqual(hello?.Type, "hello", "Server получил hello");
            AssertEqual(hello?.Mode, "popup", "Server получил mode");

            await writer.WriteLineAsync(stateJson).ConfigureAwait(false);
            await writer.WriteLineAsync(popupJson).ConfigureAwait(false);
        });

        Assert(client.ConnectAsync(3000, CancellationToken.None).GetAwaiter().GetResult(), "Pipe client connect");
        client.SendAsync(new UiToHostMessage { Type = "hello", Mode = "popup" }).GetAwaiter().GetResult();

        Assert(bothReceived.Wait(3000), "Клиент должен получить state и show_popup по Named Pipe");
        serverTask.GetAwaiter().GetResult();
        lock (received)
        {
            AssertEqual(received[0].Type, "state", "Первое сообщение от сервера");
            AssertEqual(received[1].Type, "show_popup", "Второе сообщение от сервера");
        }
    }

    private static void TestQuotaPopupFormattingAndLifecycle()
    {
        var ultra = QuotaPopupWindow.FormatTierBadge("g1-ultra-tier");
        Assert(ultra.HasValue, "ultra должен форматироваться");
        AssertEqual(ultra!.Value.Label, "ULTRA", "Ultra label");
        AssertEqual(ultra.Value.Tooltip, "g1-ultra-tier", "Ultra tooltip");

        var pro = QuotaPopupWindow.FormatTierBadge("g1-pro-tier");
        Assert(pro.HasValue && pro.Value.Label == "PRO", "Pro label");

        var free = QuotaPopupWindow.FormatTierBadge("free");
        Assert(free.HasValue && free.Value.Label == "FREE", "Free label");

        var custom = QuotaPopupWindow.FormatTierBadge("g1-enterprise-tier");
        Assert(custom.HasValue && custom.Value.Label == "ENTERP", "Custom tier label");
        Assert(!QuotaPopupWindow.FormatTierBadge("  ").HasValue, "Пустой tier должен давать null");

        var (l1, d1) = QuotaPopupWindow.SplitEmailForDisplay("bellarichards625183@gmail.com");
        AssertEqual(l1, "bellarichards625183", "SplitEmail local");
        AssertEqual(d1, "@gmail", "SplitEmail short domain");

        var (l2, d2) = QuotaPopupWindow.SplitEmailForDisplay("user@corp.io");
        AssertEqual(l2, "user", "SplitEmail corp local");
        AssertEqual(d2, "@corp", "SplitEmail corp domain");

        var (l3, d3) = QuotaPopupWindow.SplitEmailForDisplay("plain-account");
        AssertEqual(l3, "plain-account", "SplitEmail fallback local");
        AssertEqual(d3, "", "SplitEmail fallback domain");

        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var popup = new QuotaPopupWindow();
                Assert(!popup.IsOthersExpanded, "Список других аккаунтов по умолчанию должен быть свёрнут");

                var now = DateTimeOffset.UtcNow;
                var snap = new OverlaySnapshot(
                    ConnectionState.Connected,
                    "1.5.9",
                    null,
                    now,
                    new AccountQuotaState(
                        "a1",
                        "bellarichards625183@gmail.com",
                        "Bella",
                        true,
                        false,
                        "g1-ultra-tier",
                        "ok",
                        now,
                        false,
                        false,
                        new QuotaWindow("gemini-5h", "5h", 99, now.AddHours(1), false),
                        new QuotaWindow("gemini-weekly", "Week", 99, now.AddDays(6), false),
                        Array.Empty<QuotaWindow>()),
                    new[]
                    {
                        new AccountQuotaState(
                            "a2",
                            "aimee989powers296@gmail.com",
                            "Aimee",
                            false,
                            false,
                            "g1-ultra-tier",
                            "ok",
                            now,
                            false,
                            false,
                            new QuotaWindow("gemini-5h", "5h", 67, now.AddHours(1), false),
                            new QuotaWindow("gemini-weekly", "Week", 7, now.AddDays(4), false),
                            Array.Empty<QuotaWindow>()),
                        new AccountQuotaState(
                            "a3",
                            "gioiha942@gmail.com",
                            "Gio",
                            false,
                            false,
                            "g1-pro-tier",
                            "ok",
                            now,
                            false,
                            false,
                            new QuotaWindow("gemini-5h", "5h", 100, now.AddHours(5), false),
                            new QuotaWindow("gemini-weekly", "Week", 99, now.AddDays(4), false),
                            Array.Empty<QuotaWindow>()),
                    });

                popup.UpdateView(snap, isRefreshing: false);
                Assert(!popup.IsOthersExpanded, "UpdateView не должен самопроизвольно раскрывать аккордеон");

                popup.UpdateView(snap, isRefreshing: false, switchingAccountId: "a2");
                popup.UpdateView(snap, isRefreshing: false, switchError: "Switch failed");
                popup.Close();
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadError is not null)
            throw new InvalidOperationException($"STA test failed: {threadError}", threadError);
    }

    private static void TestDashboardRenderModeAndSmoothScroll()
    {
        AssertEqual(App.ResolveProcessRenderMode(isUiHost: true), RenderMode.Default, "--ui-host должен использовать аппаратный рендеринг RenderMode.Default");
        AssertEqual(App.ResolveProcessRenderMode(isUiHost: false), RenderMode.SoftwareOnly, "Standalone-режим должен сохранять SoftwareOnly");

        bool timerStarted = Win32.TryBeginHighResolutionTimer(1);
        Assert(timerStarted, "Win32.TryBeginHighResolutionTimer(1) должен успешно активироваться на Windows");
        Win32.EndHighResolutionTimer(1);

        double startTarget = TokenUsageWindow.ComputeSmoothScrollTarget(0.0, 0.0, isScrolling: false, wheelDelta: -120, scrollableHeight: 2000.0);
        Assert(Math.Abs(startTarget - 114.0) < 1e-6, $"Ожидалось смещение 114 DIP, получено {startTarget}");

        double accumTarget = TokenUsageWindow.ComputeSmoothScrollTarget(40.0, startTarget, isScrolling: true, wheelDelta: -120, scrollableHeight: 2000.0);
        Assert(Math.Abs(accumTarget - 228.0) < 1e-6, $"Накопление в том же направлении должно давать 228 DIP, получено {accumTarget}");

        double clampedTarget = TokenUsageWindow.ComputeSmoothScrollTarget(40.0, startTarget, isScrolling: true, wheelDelta: -120, scrollableHeight: 150.0);
        Assert(Math.Abs(clampedTarget - 150.0) < 1e-6, $"Смещение должно ограничиваться scrollableHeight=150, получено {clampedTarget}");

        double reversedTarget = TokenUsageWindow.ComputeSmoothScrollTarget(80.0, 400.0, isScrolling: true, wheelDelta: 120, scrollableHeight: 2000.0);
        Assert(Math.Abs(reversedTarget - 0.0) < 1e-6, $"При смене направления прокрутка должна отталкиваться от currentOffset (80 -> 0), а не от 400, получено {reversedTarget}");

        var nearStop = TokenUsageWindow.ComputeSmoothScrollStep(113.8, 114.0, 2000.0, 1.0 / 144.0);
        Assert(nearStop.Finished && Math.Abs(nearStop.NextOffset - 114.0) < 1e-6, "Шаг в пределах StopEpsilon должен мгновенно завершать скролл на целевом значении");

        static (double OffsetAt150Ms, double TotalSeconds, double FinalOffset, bool Finished, int Frames) Simulate(double hz)
        {
            double dt = 1.0 / hz;
            double offset = 0.0;
            double elapsed = 0.0;
            double? at150 = null;
            int frames = 0;
            bool done = false;

            for (int i = 0; i < 600; i++)
            {
                double prev = offset;
                var step = TokenUsageWindow.ComputeSmoothScrollStep(offset, 114.0, 2000.0, dt);
                offset = step.NextOffset;
                elapsed += dt;
                frames++;
                Assert(offset > prev, $"На кадре {frames} ({hz} Hz) позиция должна строго расти ({prev} -> {offset})");

                if (at150 is null && elapsed >= 0.1499)
                    at150 = offset;

                if (step.Finished)
                {
                    done = true;
                    break;
                }
            }

            return (at150 ?? offset, elapsed, offset, done, frames);
        }

        var sim144 = Simulate(144.0);
        var sim60 = Simulate(60.0);
        Assert(sim144.Finished && Math.Abs(sim144.FinalOffset - 114.0) < 1e-6, "Симуляция 144 Hz должна завершаться точно на 114.0");
        Assert(sim60.Finished && Math.Abs(sim60.FinalOffset - 114.0) < 1e-6, "Симуляция 60 Hz должна завершаться точно на 114.0");
        Assert(Math.Abs(sim144.OffsetAt150Ms - sim60.OffsetAt150Ms) < 1.5, $"Пройденное расстояние за 150 мс не должно зависеть от Гц: 144Hz={sim144.OffsetAt150Ms:F2}, 60Hz={sim60.OffsetAt150Ms:F2}");
        Assert(sim144.TotalSeconds >= 0.25 && sim144.TotalSeconds <= 0.45, $"Длительность плавного скролла на 144 Hz должна укладываться в 0.25..0.45 с, получено {sim144.TotalSeconds:F3} с за {sim144.Frames} кадров");
        Assert(sim144.Frames > sim60.Frames * 2, $"На 144 Hz должно быть пропорционально больше кадров анимации: 144Hz={sim144.Frames}, 60Hz={sim60.Frames}");

        Assert(TokenUsageWindow.ShouldCancelSmoothScrollOnScrollChanged(true, false, 12.0, 40.0, 28.0), "Внешний сдвиг без ожидаемого шага должен останавливать инерционный скролл");
        Assert(TokenUsageWindow.ShouldCancelSmoothScrollOnScrollChanged(true, true, 12.0, 200.0, 188.0), "Внешний сдвиг в другое место во время ожидаемого шага должен останавливать скролл");
        Assert(!TokenUsageWindow.ShouldCancelSmoothScrollOnScrollChanged(true, true, 12.0, 12.0, 12.0), "Отложенный ScrollChanged от собственного шага не должен сбрасывать скролл");
        Assert(!TokenUsageWindow.ShouldCancelSmoothScrollOnScrollChanged(true, false, 12.0, 12.0, 0.0), "Изменение без вертикального сдвига не должно сбрасывать скролл");
        Assert(!TokenUsageWindow.ShouldCancelSmoothScrollOnScrollChanged(false, false, 0.0, 50.0, 50.0), "Неактивный скролл нечего сбрасывать");

        Exception? staError = null;
        var staThread = new Thread(() =>
        {
            TokenUsageWindow? win = null;
            try
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                var stubReport = new TokenScanReport(
                    IdeDataDir: "ide",
                    CliDataDir: "cli",
                    IdeDirExists: true,
                    CliDirExists: false,
                    DbFilesChecked: 0,
                    CacheHits: 0,
                    CacheMisses: 0,
                    DurationMs: 1,
                    SyncedAt: DateTimeOffset.UtcNow,
                    Sessions: Array.Empty<SessionUsageEntry>());

                var providers = new ITokenUsageProvider[]
                {
                    new StubReadyProvider(stubReport),
                };

                win = new TokenUsageWindow(providers, initialZoom: 1.0)
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Width = 1280,
                    Height = 620,
                    Left = -20_000,
                    Top = -20_000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                };

                win.Show();
                win.UpdateLayout();

                Assert(win.ScrollableHeight > 220.0, $"Ожидалась прокручиваемая высота > 220 DIP, получено {win.ScrollableHeight:F1}");

                win.HandleWheelScrollDelta(-120);
                Assert(win.IsSmoothScrolling, "После HandleWheelScrollDelta скролл должен стать активным");

                win.ApplySmoothScrollStep(1.0 / 144.0);
                win.UpdateLayout();
                Assert(win.IsSmoothScrolling, "Отложенный ScrollChanged от первого кадра не должен обрывать плавную прокрутку");
                Assert(win.CurrentVerticalOffset > 5.0 && win.CurrentVerticalOffset < 30.0, $"Первый шаг 144 Гц должен сдвинуть на 5..30 DIP, получено {win.CurrentVerticalOffset:F2}");

                for (int i = 0; i < 100 && win.IsSmoothScrolling; i++)
                {
                    win.ApplySmoothScrollStep(1.0 / 144.0);
                    win.UpdateLayout();
                }

                Assert(!win.IsSmoothScrolling, "Плавная прокрутка должна корректно завершиться в пределах 100 кадров");
                Assert(Math.Abs(win.CurrentVerticalOffset - 114.0) < 1.0, $"После прокрутки на 1 щелчок смещение должно быть ~114 DIP, получено {win.CurrentVerticalOffset:F2}");

                win.HandleWheelScrollDelta(-120);
                Assert(win.IsSmoothScrolling, "Повторный щелчок должен запускать прокрутку");
                win.ApplySmoothScrollStep(1.0 / 144.0);
                win.UpdateLayout();
                Assert(win.IsSmoothScrolling, "Плавная прокрутка должна продолжаться до внешнего вмешательства");

                win.ScrollExternallyForTest(Math.Min(win.ScrollableHeight, win.CurrentVerticalOffset + 150.0));
                win.UpdateLayout();
                Assert(!win.IsSmoothScrolling, "Внешний сдвиг ScrollViewer должен останавливать инерционную прокрутку");
            }
            catch (Exception ex)
            {
                staError = ex;
            }
            finally
            {
                try { win?.Close(); } catch { }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join();

        if (staError is not null)
            throw new InvalidOperationException($"STA smooth scroll test failed: {staError}", staError);
    }

    private static void TestServerDiscoveryResolveDataDirectory()
    {
        var tempHome = Path.Combine(Path.GetTempPath(), "CockpitOverlayResolveDirTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var primary = Path.Combine(tempHome, ".cockpit_tools");
            var legacy = Path.Combine(tempHome, ".antigravity_cockpit");
            var custom = Path.Combine(tempHome, "CustomCockpitRoot");
            Directory.CreateDirectory(primary);
            Directory.CreateDirectory(legacy);
            Directory.CreateDirectory(custom);

            // 1. Explicit override & env take top priority
            AssertEqual(ServerDiscovery.ResolveDataDirectory(tempHome, @"D:\EnvDir", @"D:\OverrideDir"), @"D:\OverrideDir", "overrideDataDir wins");
            AssertEqual(ServerDiscovery.ResolveDataDirectory(tempHome, @"D:\EnvDir", null), @"D:\EnvDir", "envDataDir wins over home");

            // 2. .cockpit_tools-data-root.json wins when directory exists
            var prefFile = Path.Combine(tempHome, ".cockpit_tools-data-root.json");
            File.WriteAllText(prefFile, JsonSerializer.Serialize(custom));
            AssertEqual(ServerDiscovery.ResolveDataDirectory(tempHome, null, null), custom, ".cockpit_tools-data-root.json resolved");
            File.Delete(prefFile);

            // 3. Only legacy has platform-quota-history-v1.sqlite -> picks legacy even when primary dir exists
            var legacyHist = Path.Combine(legacy, ServerDiscovery.QuotaHistoryDbFile);
            File.WriteAllBytes(legacyHist, Array.Empty<byte>());
            AssertEqual(ServerDiscovery.ResolveDataDirectory(tempHome, null, null), legacy, "Picks dir with quota history DB");

            // 4. Both have history DB -> picks newer mtime
            var primaryHist = Path.Combine(primary, ServerDiscovery.QuotaHistoryDbFile);
            File.WriteAllBytes(primaryHist, Array.Empty<byte>());
            File.SetLastWriteTimeUtc(legacyHist, DateTime.UtcNow.AddMinutes(-10));
            File.SetLastWriteTimeUtc(primaryHist, DateTime.UtcNow);
            AssertEqual(ServerDiscovery.ResolveDataDirectory(tempHome, null, null), primary, "Picks fresher quota history DB");
        }
        finally
        {
            try { Directory.Delete(tempHome, recursive: true); } catch { }
        }
    }

    private static void TestAntigravityQuotaCapacityCalibration()
    {
        // 1. Spike filter drops interior 100% glitch, preserves real reset
        var baseMs = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        long reset1 = baseMs + 48L * 3_600_000;
        long reset2 = reset1 + 24L * 3_600_000;

        var glitchSeries = new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs, 80, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 60_000, 75, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 120_000, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 180_000, 70, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 240_000, 65, reset1),
        };
        var cleanedGlitch = AntigravityQuotaCapacityCalibrator.CleanSpikePoints(glitchSeries);
        AssertEqual(cleanedGlitch.Count, 4, "CleanSpikePoints drops interior 100% glitch");

        var resetSeries = new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs, 80, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 60_000, 75, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 120_000, 100, reset2),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 180_000, 90, reset2),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 240_000, 85, reset2),
        };
        AssertEqual(AntigravityQuotaCapacityCalibrator.CleanSpikePoints(resetSeries).Count, 5, "CleanSpikePoints keeps real reset jump");

        // 2. Monotonic drop ignores ±1% bounces
        var bouncePts = new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs, 80, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 60_000, 79, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 120_000, 80, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 180_000, 60, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 240_000, 61, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(baseMs + 300_000, 50, reset1),
        };
        AssertEqual(
            AntigravityQuotaCapacityCalibrator.CalcSeriesDrop(bouncePts, AntigravityQuotaCapacityCalibrator.WeeklyBucketSec, 4, false),
            30L,
            "CalcSeriesDrop sums monotonic floor drops (80 -> 50 = 30)");

        // 3. Multi-account same tier (3 Pro accounts): acc1 -60% (40% rem, active), acc2 -40% (60% rem), acc3 0% (100% rem)
        long t0 = baseMs;
        long t1 = baseMs + 3_600_000;
        var proAccounts = new List<AntigravityQuotaCapacityCalibrator.CalibrationAccountMeta>
        {
            new("pro-1", "p1@test.com", 100, "pro", IsActive: true, LiveWeeklyRemaining: 40, LiveFiveHourRemaining: 50),
            new("pro-2", "p2@test.com", 100, "pro", IsActive: false, LiveWeeklyRemaining: 60, LiveFiveHourRemaining: 70),
            new("pro-3", "p3@test.com", 100, "pro", IsActive: false, LiveWeeklyRemaining: 100, LiveFiveHourRemaining: 100),
        };
        var obs = new Dictionary<string, AntigravityQuotaCapacityCalibrator.AccountObservationSeries>(StringComparer.OrdinalIgnoreCase);
        var s1 = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        s1.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 600_000, 80, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 1_200_000, 60, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t1, 40, reset1),
        });
        s1.FiveHour.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0, 100, baseMs + 5L * 3_600_000),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 600_000, 80, baseMs + 5L * 3_600_000),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t1, 50, baseMs + 5L * 3_600_000),
        });
        var s2 = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        s2.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 600_000, 85, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 1_200_000, 75, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t1, 60, reset1),
        });
        var s3 = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        s3.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t1, 100, reset1),
        });
        obs["pro-1"] = s1;
        obs["pro-2"] = s2;
        obs["pro-3"] = s3;

        // 200M Hydrogen tokens (9% in = 18M, 1% out = 2M, 90% cacheRead = 180M) => exact spend $55.50
        var ideRoot = @"D:\TestGemini\ide";
        var cliRoot = @"D:\TestGemini\cli";
        var proSession = new SessionUsageEntry(
            "s-pro", "Pro work", "Repo", @"D:\Repo",
            SessionSurfaceKind.VsCode, false, SessionDataState.SqliteExact, null, null, null, 2, t0 + 100_000, t0 + 300_000,
            new[]
            {
                new GenerationTurnBucket(t0 + 200_000, "Gemini 4 Hydrogen (High)", "Gemini 4 Hydrogen (High)", "Google Gemini", 2, 18_000_000, 500_000, 1_500_000, 180_000_000, 0),
            },
            Provider: TokenProviderKind.Antigravity,
            SourceRootDir: ideRoot);

        var multiProCap = AntigravityQuotaCapacityCalibrator.Compute(
            proAccounts, obs, new[] { proSession }, attributionSpans: null, requestedTier: "auto", nowOverrideMs: t1);

        AssertEqual(multiProCap.ResolvedTier, "pro", "Auto-selected Pro tier");
        AssertEqual(multiProCap.WeeklyDropPercent, 100L, "Combined 3-account drop = 60 + 40 = 100%");
        AssertEqual(multiProCap.Confidence, QuotaCalibrationConfidence.High, "100% drop yields High confidence");
        Assert(multiProCap.MixIsObserved, "200M tokens sets MixIsObserved=true");
        Assert(Math.Abs((multiProCap.EstimatedWeeklyPoolUsd ?? 0) - 55.50) < 0.02, $"100% Week expected $55.50, got {multiProCap.EstimatedWeeklyPoolUsd}");
        Assert(Math.Abs(multiProCap.PoolWeeklyRemainingFactor - 2.00) < 0.001, $"Pool factor = 0.4 + 0.6 + 1.0 = 2.00, got {multiProCap.PoolWeeklyRemainingFactor}");

        var hydro = multiProCap.Models.First(m => m.ModelId == "gemini-4-hydrogen");
        Assert(Math.Abs((hydro.WeeklyTokens ?? 0) - 200_000_000.0) < 100_000.0, $"Full Week Hydrogen ~200M, got {hydro.WeeklyTokens}");
        Assert(Math.Abs((hydro.ActiveRemainingWeeklyTokens ?? 0) - 80_000_000.0) < 100_000.0, $"Active 40% Hydrogen ~80M, got {hydro.ActiveRemainingWeeklyTokens}");
        Assert(Math.Abs((hydro.PoolRemainingWeeklyTokens ?? 0) - 400_000_000.0) < 100_000.0, $"Pool 200% Hydrogen ~400M, got {hydro.PoolRemainingWeeklyTokens}");

        // 4. Mixed tiers (Pro + Free): unattributed -> contaminated; attributed (with \\?\ prefix) -> isolated & accurate
        var mixedAccounts = new List<AntigravityQuotaCapacityCalibrator.CalibrationAccountMeta>(proAccounts)
        {
            new("free-1", "f1@test.com", 100, "free", IsActive: false, LiveWeeklyRemaining: 80, LiveFiveHourRemaining: 80),
        };
        var sFree = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        sFree.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 600_000, 90, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t1, 80, reset1),
        });
        obs["free-1"] = sFree;

        var freeSession = new SessionUsageEntry(
            "s-free", "Free work", "Repo", @"D:\Repo",
            SessionSurfaceKind.Cli, true, SessionDataState.SqliteExact, null, null, null, 1, t0 + 400_000, t0 + 500_000,
            new[]
            {
                new GenerationTurnBucket(t0 + 400_000, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 1, 2_000_000, 0, 200_000, 10_000_000, 0),
            },
            Provider: TokenProviderKind.Antigravity,
            SourceRootDir: cliRoot);

        var contaminatedCap = AntigravityQuotaCapacityCalibrator.Compute(
            mixedAccounts, obs, new[] { proSession, freeSession }, attributionSpans: null, requestedTier: "pro", nowOverrideMs: t1);
        Assert(contaminatedCap.IsCrossAccountContaminated, "Mixed tier drops without attribution must mark contaminated");
        AssertEqual(contaminatedCap.EstimatedWeeklyPoolUsd, (double?)null, "Contaminated pool suppresses USD estimate");
        AssertEqual(contaminatedCap.Confidence, QuotaCalibrationConfidence.Low, "Contaminated pool forces Low confidence");

        var spans = new Dictionary<string, List<AntigravityQuotaCapacityCalibrator.AttributionSpan>>(StringComparer.OrdinalIgnoreCase)
        {
            [AntigravityQuotaCapacityCalibrator.NormalizeAttributionRootPath(@"\\?\" + ideRoot)] =
                new List<AntigravityQuotaCapacityCalibrator.AttributionSpan> { new("pro-1", t0 - 60_000, t1 + 60_000) },
            [AntigravityQuotaCapacityCalibrator.NormalizeAttributionRootPath(cliRoot)] =
                new List<AntigravityQuotaCapacityCalibrator.AttributionSpan> { new("free-1", t0 - 60_000, t1 + 60_000) },
        };
        var attributedCap = AntigravityQuotaCapacityCalibrator.Compute(
            mixedAccounts, obs, new[] { proSession, freeSession }, spans, requestedTier: "pro", nowOverrideMs: t1);
        AssertEqual(attributedCap.AttributionMode, "attributed", "Uses attributed mode when spans cover window");
        Assert(!attributedCap.IsCrossAccountContaminated, "Attributed mode clears cross-account contamination");
        Assert(Math.Abs((attributedCap.EstimatedWeeklyPoolUsd ?? 0) - 55.50) < 0.02, $"Attributed Pro ignores Free spend, got {attributedCap.EstimatedWeeklyPoolUsd}");

        // 4b. Tier-aware negligible drop filter without attribution
        var ultraAccounts = new List<AntigravityQuotaCapacityCalibrator.CalibrationAccountMeta>
        {
            new("u-1", "u1@test.com", 100, "ultra", IsActive: true, LiveWeeklyRemaining: 0, LiveFiveHourRemaining: 100),
            new("u-2", "u2@test.com", 100, "ultra", IsActive: false, LiveWeeklyRemaining: 0, LiveFiveHourRemaining: 100),
            new("p-tiny", "ptiny@test.com", 100, "pro", IsActive: false, LiveWeeklyRemaining: 99, LiveFiveHourRemaining: 100),
        };
        var su1 = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        su1.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 600_000, 60, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 1_200_000, 20, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t1, 0, reset1),
        });
        var su2 = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        su2.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 600_000, 50, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 1_200_000, 25, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t1, 0, reset1),
        });
        var spTiny = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        spTiny.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 600_000, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 1_200_000, 99, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t1, 99, reset1),
        });
        var ultraObs = new Dictionary<string, AntigravityQuotaCapacityCalibrator.AccountObservationSeries>(StringComparer.OrdinalIgnoreCase)
        {
            ["u-1"] = su1,
            ["u-2"] = su2,
            ["p-tiny"] = spTiny,
        };
        var ultraOk = AntigravityQuotaCapacityCalibrator.Compute(
            ultraAccounts, ultraObs, new[] { proSession }, attributionSpans: null, requestedTier: "auto", nowOverrideMs: t1);
        AssertEqual(ultraOk.ResolvedTier, "ultra", "Auto-selected Ultra tier");
        Assert(!ultraOk.IsCrossAccountContaminated, "1% lower-tier noise must not contaminate Ultra 200% pool");
        Assert(ultraOk.EstimatedWeeklyPoolUsd.HasValue, "EstimatedWeeklyPoolUsd stays populated despite 1% lower-tier noise");
        AssertEqual(ultraOk.Confidence, QuotaCalibrationConfidence.High, "Ultra 200% drop yields High confidence");

        var proBlockedByUltra = AntigravityQuotaCapacityCalibrator.Compute(
            ultraAccounts, ultraObs, new[] { proSession }, attributionSpans: null, requestedTier: "pro", nowOverrideMs: t1);
        AssertEqual(proBlockedByUltra.ResolvedTier, "pro", "Requested Pro tier respected");
        Assert(proBlockedByUltra.IsCrossAccountContaminated, "Selecting Pro while Ultra dropped 200% must mark contaminated");
        AssertEqual(proBlockedByUltra.EstimatedWeeklyPoolUsd, (double?)null, "Contaminated Pro suppresses USD estimate");

        var pro80VsUltra2Accounts = new List<AntigravityQuotaCapacityCalibrator.CalibrationAccountMeta>
        {
            new("p-main", "pm@test.com", 100, "pro", IsActive: true, LiveWeeklyRemaining: 20, LiveFiveHourRemaining: 100),
            new("u-small", "us@test.com", 100, "ultra", IsActive: false, LiveWeeklyRemaining: 98, LiveFiveHourRemaining: 100),
        };
        var spMain = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        spMain.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 600_000, 70, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 1_200_000, 40, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t1, 20, reset1),
        });
        var suSmall = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        suSmall.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0, 100, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 600_000, 99, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t0 + 1_200_000, 98, reset1),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(t1, 98, reset1),
        });
        var smallHigherTierObs = new Dictionary<string, AntigravityQuotaCapacityCalibrator.AccountObservationSeries>(StringComparer.OrdinalIgnoreCase)
        {
            ["p-main"] = spMain,
            ["u-small"] = suSmall,
        };
        var proContamBySmallUltra = AntigravityQuotaCapacityCalibrator.Compute(
            pro80VsUltra2Accounts, smallHigherTierObs, new[] { proSession }, attributionSpans: null, requestedTier: "pro", nowOverrideMs: t1);
        Assert(proContamBySmallUltra.IsCrossAccountContaminated, "Even 2% drop on higher tier (Ultra) contaminates Pro");
        AssertEqual(proContamBySmallUltra.EstimatedWeeklyPoolUsd, (double?)null, "Higher-tier drop suppresses Pro USD estimate");

        // 5. End-to-end read-only SQLite + attribution JSON + Live OverlaySnapshot
        var tempCockpit = Path.Combine(Path.GetTempPath(), "CockpitOverlayCalibE2E_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempCockpit);
        try
        {
            using (var accDb = WinSqlite3.Database.OpenReadWriteCreate(Path.Combine(tempCockpit, "antigravity_accounts.sqlite")))
            {
                accDb.Execute("""
                    CREATE TABLE summaries (
                        source INTEGER NOT NULL, position INTEGER NOT NULL,
                        account_id TEXT NOT NULL, email TEXT NOT NULL, name TEXT,
                        created_at INTEGER NOT NULL, last_used INTEGER NOT NULL,
                        plan_type TEXT, PRIMARY KEY(source, position)
                    );
                    CREATE TABLE account_index_state (
                        singleton INTEGER PRIMARY KEY CHECK(singleton=1),
                        state TEXT NOT NULL
                    );
                    """);
                accDb.Execute("""
                    INSERT INTO account_index_state (singleton, state) VALUES (1, '{"source":0,"current_id":"pro-1"}');
                    INSERT INTO summaries (source, position, account_id, email, name, created_at, last_used, plan_type)
                    VALUES (0, 0, 'pro-1', 'p1@test.com', 'Pro 1', 111, 200, NULL),
                           (0, 1, 'pro-2', 'p2@test.com', 'Pro 2', 222, 150, NULL);
                    """);
            }

            using (var histDb = WinSqlite3.Database.OpenReadWriteCreate(Path.Combine(tempCockpit, ServerDiscovery.QuotaHistoryDbFile)))
            {
                histDb.Execute("""
                    CREATE TABLE quota_observations (
                        platform TEXT NOT NULL,
                        account_id TEXT NOT NULL,
                        account_created_at INTEGER NOT NULL,
                        metric TEXT NOT NULL,
                        label TEXT NOT NULL,
                        observed_at INTEGER NOT NULL,
                        remaining INTEGER NOT NULL,
                        reset_at INTEGER,
                        PRIMARY KEY(platform, account_id, account_created_at, metric, observed_at)
                    ) WITHOUT ROWID;
                    """);
                using var ins = histDb.Prepare(
                    "INSERT INTO quota_observations (platform, account_id, account_created_at, metric, label, observed_at, remaining, reset_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8)");

                void AddObs(string aid, long createdAt, string metric, long obsAt, int rem, long? rst)
                {
                    ins.Reset();
                    ins.BindText(1, "antigravity");
                    ins.BindText(2, aid);
                    ins.BindInt64(3, createdAt);
                    ins.BindText(4, metric);
                    ins.BindText(5, metric);
                    ins.BindInt64(6, obsAt);
                    ins.BindInt64(7, rem);
                    if (rst.HasValue) ins.BindInt64(8, rst.Value);
                    else ins.BindNull(8);
                    ins.StepDone();
                }

                // Include a nullable reset_at row to verify WinSqlite3.IsNull/GetNullableInt64
                AddObs("pro-1", 111, "gemini-weekly", t0, 100, null);
                AddObs("pro-1", 111, "gemini-weekly", t0 + 600_000, 80, reset1);
                AddObs("pro-1", 111, "gemini-weekly", t0 + 1_200_000, 60, reset1);
                AddObs("pro-1", 111, "gemini-weekly", t1, 50, reset1);
                AddObs("pro-2", 222, "gemini-weekly", t0, 100, reset1);
                AddObs("pro-2", 222, "gemini-weekly", t1, 50, reset1);
            }

            File.WriteAllText(
                Path.Combine(tempCockpit, "account_usage_attribution.json"),
                JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    [@"antigravity:\\?\" + ideRoot] = new[] { new { account_id = "pro-1", from = t0 - 60_000, to = t1 + 60_000 } },
                }));

            var liveOverlay = new OverlaySnapshot(
                ConnectionState.Connected, "1.5.10", null, DateTimeOffset.UtcNow,
                new AccountQuotaState("pro-1", "p1@test.com", "Pro 1", true, false, "PRO", "ok", DateTimeOffset.UtcNow, false, false,
                    new QuotaWindow("gemini-5h", "5h", 90, null, false),
                    new QuotaWindow("gemini-weekly", "Week", 40, null, false),
                    Array.Empty<QuotaWindow>()),
                new[]
                {
                    new AccountQuotaState("pro-2", "p2@test.com", "Pro 2", false, false, "PRO", "ok", DateTimeOffset.UtcNow, false, false,
                        new QuotaWindow("gemini-5h", "5h", 100, null, false),
                        new QuotaWindow("gemini-weekly", "Week", 60, null, false),
                        Array.Empty<QuotaWindow>()),
                });

            var agReport = new TokenScanReport(ideRoot, cliRoot, true, false, 1, 1, 0, 1, DateTimeOffset.UtcNow, new[] { proSession });
            var e2eCap = AntigravityQuotaCapacityCalibrator.Analyze(
                agReport,
                overrideCockpitDataDir: tempCockpit,
                liveOverlaySnapshot: liveOverlay,
                requestedTier: "auto",
                nowOverride: DateTimeOffset.FromUnixTimeMilliseconds(t1));

            Assert(e2eCap is not null && e2eCap.HasQuotaHistory, "E2E Analyze returns snapshot");
            AssertEqual(e2eCap!.ResolvedTier, "pro", "E2E resolves PRO tier from live OverlaySnapshot");
            AssertEqual(e2eCap.ActiveWeeklyRemainingPercent, (int?)40, "Live OverlaySnapshot overrides active weekly %");
            Assert(Math.Abs(e2eCap.PoolWeeklyRemainingFactor - 1.00) < 0.001, "Live pool factor 40% + 60% = 100%");
            AssertEqual(e2eCap.AttributionMode, "attributed", "E2E reads account_usage_attribution.json with \\\\?\\ prefix");
        }
        finally
        {
            try { Directory.Delete(tempCockpit, recursive: true); } catch { }
        }

        // 6. calibrationSinceMs: cuts off old shared-account history, keeps <=24h baseline, clears old tier contamination
        long sinceMs = t1 + 3_600_000;
        long afterNowMs = sinceMs + 1_200_000;
        long futureReset = reset1 + 5L * 86_400_000;

        var migratedAccounts = new List<AntigravityQuotaCapacityCalibrator.CalibrationAccountMeta>
        {
            new("u-shared", "shared@test.com", 100, "ultra", IsActive: false, LiveWeeklyRemaining: 5, LiveFiveHourRemaining: 40),
            new("u-personal", "personal@test.com", 200, "ultra", IsActive: true, LiveWeeklyRemaining: 83, LiveFiveHourRemaining: 100),
            new("p-old", "pro-old@test.com", 300, "pro", IsActive: false, LiveWeeklyRemaining: 70, LiveFiveHourRemaining: 100),
        };

        var sShared = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        sShared.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs - 7_200_000, 100, futureReset),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs - 3_600_000, 40, futureReset),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs - 600_000, 5, futureReset),
        });
        var sPersonal = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        sPersonal.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs - 600_000, 93, futureReset),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs + 600_000, 88, futureReset),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs + 1_200_000, 83, futureReset),
        });
        var sProOld = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        sProOld.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs - 5_400_000, 100, futureReset),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs - 3_600_000, 85, futureReset),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs - 1_200_000, 70, futureReset),
        });
        var migratedObs = new Dictionary<string, AntigravityQuotaCapacityCalibrator.AccountObservationSeries>(StringComparer.OrdinalIgnoreCase)
        {
            ["u-shared"] = sShared,
            ["u-personal"] = sPersonal,
            ["p-old"] = sProOld,
        };

        var oldHeavySession = new SessionUsageEntry(
            "s-old-heavy", "Old Shared Work", "Repo", @"D:\Repo",
            SessionSurfaceKind.VsCode, false, SessionDataState.SqliteExact, null, null, null, 2,
            sinceMs - 3_600_000, sinceMs - 1_200_000,
            new[]
            {
                new GenerationTurnBucket(sinceMs - 1_800_000, "Gemini 4 Hydrogen (High)", "Gemini 4 Hydrogen (High)", "Google Gemini", 2, 180_000_000, 5_000_000, 15_000_000, 1_800_000_000, 0),
            },
            Provider: TokenProviderKind.Antigravity,
            SourceRootDir: ideRoot);

        // 20M Hydrogen tokens (1.8M in, 0.2M out/think, 18M cacheRead) => $5.55 spend over 10% drop => $55.50 for 100% Week
        var newCleanSession = new SessionUsageEntry(
            "s-new-clean", "Personal Work", "Repo", @"D:\Repo",
            SessionSurfaceKind.VsCode, false, SessionDataState.SqliteExact, null, null, null, 1,
            sinceMs + 200_000, sinceMs + 900_000,
            new[]
            {
                new GenerationTurnBucket(sinceMs + 300_000, "Gemini 4 Hydrogen (High)", "Gemini 4 Hydrogen (High)", "Google Gemini", 1, 1_800_000, 50_000, 150_000, 18_000_000, 0),
            },
            Provider: TokenProviderKind.Antigravity,
            SourceRootDir: ideRoot);

        var resetCap = AntigravityQuotaCapacityCalibrator.Compute(
            migratedAccounts,
            migratedObs,
            new[] { oldHeavySession, newCleanSession },
            attributionSpans: null,
            requestedTier: "auto",
            nowOverrideMs: afterNowMs,
            calibrationSinceMs: sinceMs);

        AssertEqual(resetCap.CalibrationSinceMs, (long?)sinceMs, "CalibrationSinceMs echoed in snapshot");
        AssertEqual(resetCap.ResolvedTier, "ultra", "Auto-selected Ultra tier after sinceMs");
        Assert(!resetCap.IsCrossAccountContaminated, "Old Pro drop before sinceMs does not contaminate window after sinceMs");
        AssertEqual(resetCap.WeeklyDropPercent, 10L, "Only personal Ultra 93%->83% (10%) counted after sinceMs");
        AssertEqual(resetCap.Confidence, QuotaCalibrationConfidence.Medium, "10% drop yields Medium confidence");
        Assert(Math.Abs((resetCap.EstimatedWeeklyPoolUsd ?? 0) - 55.50) < 0.02, $"Reset window 100% Week expected $55.50, got {resetCap.EstimatedWeeklyPoolUsd}");

        // Immediately after reset with zero new observations after sinceMs -> 0% drop, null estimate, % preserved
        var emptyAfterResetPersonal = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        emptyAfterResetPersonal.Weekly.Add(new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs - 600_000, 93, futureReset));
        var immediateObs = new Dictionary<string, AntigravityQuotaCapacityCalibrator.AccountObservationSeries>(StringComparer.OrdinalIgnoreCase)
        {
            ["u-shared"] = sShared,
            ["u-personal"] = emptyAfterResetPersonal,
        };
        var justResetCap = AntigravityQuotaCapacityCalibrator.Compute(
            migratedAccounts,
            immediateObs,
            new[] { oldHeavySession },
            attributionSpans: null,
            requestedTier: "ultra",
            nowOverrideMs: sinceMs + 60_000,
            calibrationSinceMs: sinceMs);
        Assert(justResetCap.HasQuotaHistory, "HasQuotaHistory stays true immediately after reset");
        AssertEqual(justResetCap.CalibrationSinceMs, (long?)sinceMs, "Just-reset preserves CalibrationSinceMs");
        AssertEqual(justResetCap.WeeklyDropPercent, 0L, "Zero drops immediately after reset");
        AssertEqual(justResetCap.EstimatedWeeklyPoolUsd, (double?)null, "No USD estimate before new drops after reset");
        AssertEqual(justResetCap.ActiveWeeklyRemainingPercent, (int?)83, "Live/latest weekly remaining % preserved after reset");

        // Auto tier picks post-sinceMs active tier even when another tier had heavier pre-sinceMs drops
        var proAfterAccounts = new List<AntigravityQuotaCapacityCalibrator.CalibrationAccountMeta>
        {
            new("u-shared", "shared@test.com", 100, "ultra", IsActive: false, LiveWeeklyRemaining: 5, LiveFiveHourRemaining: 40),
            new("p-active", "pro-active@test.com", 400, "pro", IsActive: true, LiveWeeklyRemaining: 90, LiveFiveHourRemaining: 95),
        };
        var sProActive = new AntigravityQuotaCapacityCalibrator.AccountObservationSeries();
        sProActive.Weekly.AddRange(new[]
        {
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs + 100_000, 100, futureReset),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs + 200_000, 97, futureReset),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs + 300_000, 93, futureReset),
            new AntigravityQuotaCapacityCalibrator.QuotaObservationPoint(sinceMs + 400_000, 90, futureReset),
        });
        var postTierObs = new Dictionary<string, AntigravityQuotaCapacityCalibrator.AccountObservationSeries>(StringComparer.OrdinalIgnoreCase)
        {
            ["u-shared"] = sShared,
            ["p-active"] = sProActive,
        };
        var postTierCap = AntigravityQuotaCapacityCalibrator.Compute(
            proAfterAccounts,
            postTierObs,
            new[] { newCleanSession },
            attributionSpans: null,
            requestedTier: "auto",
            nowOverrideMs: afterNowMs,
            calibrationSinceMs: sinceMs);
        AssertEqual(postTierCap.ResolvedTier, "pro", "Auto tier selects Pro based on post-sinceMs drops");
    }

    private static void TestTokenUsageWindowQuotaCapacityCard()
    {
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            TokenUsageWindow? win = null;
            try
            {
                var now = DateTimeOffset.UtcNow;
                long nowMs = now.ToUnixTimeMilliseconds();
                var stubScan = new TokenScanReport(
                    "ide", "cli", true, false, 1, 1, 0, 1, now,
                    new[]
                    {
                        new SessionUsageEntry(
                            "ag-cap-1", "Cap Task", "CockpitOverlay", @"D:\Repo",
                            SessionSurfaceKind.VsCode, false, SessionDataState.SqliteExact, null, null, null, 2,
                            nowMs - 60_000, nowMs - 10_000,
                            new[]
                            {
                                new GenerationTurnBucket(nowMs - 10_000, "Gemini 4 Hydrogen (High)", "Gemini 4 Hydrogen (High)", "Google Gemini", 2, 100_000, 1_000, 5_000, 1_000_000, 0),
                            },
                            Provider: TokenProviderKind.Antigravity),
                    });

                var stubCap = new QuotaCapacitySnapshot(
                    HasQuotaHistory: true,
                    ResolvedTier: "pro",
                    AvailableTiers: new[] { "pro" },
                    AttributionMode: "attributed",
                    Confidence: QuotaCalibrationConfidence.High,
                    IsCrossAccountContaminated: false,
                    MixIsObserved: true,
                    CacheHitPercent: 90.0,
                    WeeklyDropPercent: 100,
                    FiveHourDropPercent: 50,
                    GeminiSpendUsd: 55.50,
                    EstimatedWeeklyPoolUsd: 55.50,
                    EstimatedFiveHourPoolUsd: 13.88,
                    ScopedAccountCount: 3,
                    ActiveAccountId: "pro-1",
                    ActiveAccountEmail: "p1@test.com",
                    ActiveWeeklyRemainingPercent: 40,
                    ActiveFiveHourRemainingPercent: 50,
                    PoolWeeklyRemainingFactor: 2.00,
                    PoolFiveHourRemainingFactor: 2.20,
                    HasPoolWeeklyRemaining: true,
                    HasPoolFiveHourRemaining: true,
                    CycleStartMs: nowMs - 86_400_000,
                    CycleEndMs: nowMs,
                    Models: new[]
                    {
                        new QuotaModelCapacityEstimate("gemini-4-hydrogen", "Gemini 4 Hydrogen", 0.2775, 200_000_000, 50_000_000, 80_000_000, 25_000_000, 400_000_000, 110_000_000),
                        new QuotaModelCapacityEstimate("gemini-4-neon", "Gemini 4 Neon", 0.555, 100_000_000, 25_000_000, 40_000_000, 12_500_000, 200_000_000, 55_000_000),
                        new QuotaModelCapacityEstimate("gemini-4-carbon", "Gemini 4 Carbon", 0.74, 75_000_000, 18_750_000, 30_000_000, 9_375_000, 150_000_000, 41_250_000),
                    },
                    Accounts: new[]
                    {
                        new QuotaCalibratedAccountSummary("pro-1", "p1@test.com", "pro", true, 40, 50, 60, 50, nowMs),
                        new QuotaCalibratedAccountSummary("pro-2", "p2@test.com", "pro", false, 60, 70, 40, 0, nowMs),
                        new QuotaCalibratedAccountSummary("pro-3", "p3@test.com", "pro", false, 100, 100, 0, 0, nowMs),
                    });

                var providers = new ITokenUsageProvider[]
                {
                    new StubReadyProvider(stubScan),
                    new PlannedTokenUsageProvider(TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Codex)),
                };

                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                long? lastLoadedSinceMs = -1;
                int loadCalls = 0;
                DashboardPreferences? latestPrefs = null;

                win = new TokenUsageWindow(
                    providers,
                    initialZoom: 1.0,
                    initialProviderId: "antigravity",
                    quotaCapacityLoader: (_, _, _, sinceMs) =>
                    {
                        lastLoadedSinceMs = sinceMs;
                        Interlocked.Increment(ref loadCalls);
                        return sinceMs.HasValue
                            ? stubCap with
                            {
                                CalibrationSinceMs = sinceMs,
                                WeeklyDropPercent = 0,
                                FiveHourDropPercent = 0,
                                GeminiSpendUsd = 0,
                                EstimatedWeeklyPoolUsd = null,
                                EstimatedFiveHourPoolUsd = null,
                                Confidence = QuotaCalibrationConfidence.Low,
                            }
                            : stubCap;
                    })
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = -20_000,
                    Top = -20_000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                };
                win.PreferencesChanged += p => latestPrefs = p;

                win.Show();
                var scanTask = win.RunScanAsync(forceRescan: false);
                var frame = new DispatcherFrame();
                _ = scanTask.ContinueWith(
                    _ => win.Dispatcher.BeginInvoke(() => frame.Continue = false),
                    TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                scanTask.GetAwaiter().GetResult();
                win.UpdateLayout();

                AssertEqual(win.IsQuotaCapacityCardVisible, true, "Quota capacity card visible on Antigravity tab");
                AssertEqual(win.HasQuotaCapacityCardWideTooltip, false, "Quota capacity tooltip must not cover entire card");
                AssertEqual(win.HasQuotaCapacityBadgeTooltip, true, "Quota capacity tooltip attached to confidence badge");
                AssertEqual(win.QuotaCapacitySelectedScopeIsPool, false, "Defaults to Active account scope");
                AssertEqual(win.QuotaCapacityHydrogenText, "≈ 80.00M", "Active Hydrogen remaining text");
                Assert(win.QuotaCapacitySummaryHeadline.Contains("$55.50", StringComparison.Ordinal), "Summary displays 100% Week USD");
                AssertEqual(win.IsQuotaCapClearResetVisible, false, "Clear-reset button hidden initially");

                win.SetQuotaCapacityScopePool(true);
                win.UpdateLayout();
                AssertEqual(win.QuotaCapacitySelectedScopeIsPool, true, "Switched to Pool scope");
                AssertEqual(win.QuotaCapacityHydrogenText, "≈ 400.00M", "Pool Hydrogen remaining text");

                // Click Reset -> sets QuotaCalibrationSinceMs, triggers recalculation & persists preference
                int callsBeforeReset = Volatile.Read(ref loadCalls);
                win.ClickQuotaCapResetForTest();
                var resetWaitDeadline = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < resetWaitDeadline
                       && (Volatile.Read(ref loadCalls) <= callsBeforeReset || !win.IsQuotaCapClearResetVisible))
                {
                    var stepFrame = new DispatcherFrame();
                    using var stepTimer = new Timer(_ => win.Dispatcher.BeginInvoke(() => stepFrame.Continue = false), null, 20, Timeout.Infinite);
                    Dispatcher.PushFrame(stepFrame);
                }
                win.UpdateLayout();
                Assert(win.QuotaCalibrationSinceMs is > 0, "Reset button sets positive QuotaCalibrationSinceMs");
                AssertEqual(lastLoadedSinceMs, win.QuotaCalibrationSinceMs, "Loader invoked with new calibrationSinceMs");
                AssertEqual(win.IsQuotaCapClearResetVisible, true, "Clear-reset button visible after reset");
                AssertEqual(latestPrefs?.QuotaCalibrationSinceMs, win.QuotaCalibrationSinceMs, "PreferencesChanged emits QuotaCalibrationSinceMs");
                Assert(win.QuotaCapacitySummaryHeadline.Contains("Накопление с ", StringComparison.Ordinal), "Headline shows accumulation start after reset");

                // Click "Вся история" -> clears QuotaCalibrationSinceMs and restores full history
                int callsBeforeClear = Volatile.Read(ref loadCalls);
                win.ClickQuotaCapClearResetForTest();
                var clearWaitDeadline = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < clearWaitDeadline
                       && (Volatile.Read(ref loadCalls) <= callsBeforeClear || win.IsQuotaCapClearResetVisible))
                {
                    var stepFrame = new DispatcherFrame();
                    using var stepTimer = new Timer(_ => win.Dispatcher.BeginInvoke(() => stepFrame.Continue = false), null, 20, Timeout.Infinite);
                    Dispatcher.PushFrame(stepFrame);
                }
                win.UpdateLayout();
                AssertEqual(win.QuotaCalibrationSinceMs, (long?)null, "Clear-reset clears QuotaCalibrationSinceMs");
                AssertEqual(lastLoadedSinceMs, (long?)null, "Loader invoked with null calibrationSinceMs after clear");
                AssertEqual(win.IsQuotaCapClearResetVisible, false, "Clear-reset button hidden again");
                AssertEqual(latestPrefs?.QuotaCalibrationSinceMs, (long?)null, "PreferencesChanged clears QuotaCalibrationSinceMs");

                win.SelectProvider(TokenProviderKind.Codex);
                win.UpdateLayout();
                AssertEqual(win.IsQuotaCapacityCardVisible, false, "Card hidden on Codex tab");

                win.SelectProvider(TokenProviderKind.Antigravity);
                win.UpdateLayout();
                AssertEqual(win.IsQuotaCapacityCardVisible, true, "Card visible again on Antigravity tab");
                win.Close();
                win = null;

                // Restore QuotaCalibrationSinceMs from initialPreferences
                long savedSince = nowMs - 120_000;
                long? restoredLoadedSince = null;
                win = new TokenUsageWindow(
                    providers,
                    initialZoom: 1.0,
                    initialProviderId: "antigravity",
                    initialPreferences: new DashboardPreferences { QuotaCalibrationSinceMs = savedSince },
                    quotaCapacityLoader: (_, _, _, sinceMs) =>
                    {
                        restoredLoadedSince = sinceMs;
                        return stubCap with { CalibrationSinceMs = sinceMs };
                    })
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = -20_000,
                    Top = -20_000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                };
                win.Show();
                var restoreScan = win.RunScanAsync(forceRescan: false);
                var restoreFrame = new DispatcherFrame();
                _ = restoreScan.ContinueWith(
                    _ => win.Dispatcher.BeginInvoke(() => restoreFrame.Continue = false),
                    TaskScheduler.Default);
                Dispatcher.PushFrame(restoreFrame);
                restoreScan.GetAwaiter().GetResult();
                win.UpdateLayout();
                AssertEqual(win.QuotaCalibrationSinceMs, (long?)savedSince, "Restores QuotaCalibrationSinceMs from initialPreferences");
                AssertEqual(restoredLoadedSince, (long?)savedSince, "Initial scan forwards restored QuotaCalibrationSinceMs");
                AssertEqual(win.IsQuotaCapClearResetVisible, true, "Clear-reset button visible on restored state");
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                try { win?.Close(); } catch { }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadError is not null)
            throw new InvalidOperationException($"STA quota capacity card test failed: {threadError}", threadError);
    }

    private static void TestTokenUsageWindowPiConditionalVisibility()
    {
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            TokenUsageWindow? win = null;
            try
            {
                var now = DateTimeOffset.UtcNow;
                long nowMs = now.ToUnixTimeMilliseconds();

                var agScan = new TokenScanReport("ide", "cli", true, false, 1, 1, 0, 1, now, new[]
                {
                    new SessionUsageEntry("ag-cond-1", "AG Session", "Repo", @"D:\Repo", SessionSurfaceKind.VsCode, false, SessionDataState.SqliteExact, null, null, null, 2, nowMs - 5_000, nowMs - 5_000,
                        new[] { new GenerationTurnBucket(nowMs - 5_000, "Gemini 4 Neon (Medium)", "Gemini 4 Neon (Medium)", "Google Gemini", 1, 100, 10, 20, 500, 0) },
                        TokenProviderKind.Antigravity),
                });
                var cxScan = new TokenScanReport("sess", "codex", true, true, 1, 1, 0, 1, now, new[]
                {
                    new SessionUsageEntry("cx-cond-1", "Codex Session", "Repo", @"D:\Repo", SessionSurfaceKind.Cli, true, SessionDataState.SqliteExact, null, null, null, 1, nowMs - 3_000, nowMs - 3_000,
                        new[] { new GenerationTurnBucket(nowMs - 3_000, "gpt-6.2-sol", "GPT-6.2 Sol", "OpenAI", 1, 200, 20, 30, 800, 0) },
                        TokenProviderKind.Codex),
                });
                var clScan = new TokenScanReport("proj", "claude", true, true, 1, 1, 0, 1, now, new[]
                {
                    new SessionUsageEntry("cl-cond-1", "Claude Session", "Repo", @"D:\Repo", SessionSurfaceKind.T3, false, SessionDataState.SqliteExact, null, null, null, 1, nowMs - 2_000, nowMs - 2_000,
                        new[] { new GenerationTurnBucket(nowMs - 2_000, "claude-opus-5-5", "Claude Opus 5.5", "Anthropic Claude", 1, 50, 15, 40, 1_000, 100) },
                        TokenProviderKind.Claude),
                });
                var piScan = new TokenScanReport("pi-sess", "pi-agent", true, true, 1, 1, 0, 1, now, new[]
                {
                    new SessionUsageEntry("pi-cond-1", "Pi Local Session", "Repo", @"D:\Repo", SessionSurfaceKind.Cli, true, SessionDataState.SqliteExact, null, null, null, 1, nowMs - 1_000, nowMs - 1_000,
                        new[] { new GenerationTurnBucket(nowMs - 1_000, "local/qwen4-35b-a3b-256k", "Qwen4-35B-A3B · 256k", "Pi · Home", 1, 500, 25, 100, 1_500, 0, StreamDurationMs: 2_000, TimedGeneratedTokens: 125, RecordedCostUsd: 0.0, RecordedCacheSavingsUsd: 0.0) },
                        TokenProviderKind.Pi),
                });

                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                void RunScanPump(TokenUsageWindow targetWin)
                {
                    targetWin.Show();
                    var scanTask = targetWin.RunScanAsync(forceRescan: false);
                    var frame = new DispatcherFrame();
                    _ = scanTask.ContinueWith(
                        _ => targetWin.Dispatcher.BeginInvoke(() => frame.Continue = false),
                        TaskScheduler.Default);
                    Dispatcher.PushFrame(frame);
                    scanTask.GetAwaiter().GetResult();
                    targetWin.UpdateLayout();
                }

                // Case A: Pi absent -> tab and legend hide PI; saved initialProviderId="pi" falls back to All
                var withoutPi = new ITokenUsageProvider[]
                {
                    new StubReadyProvider(agScan, TokenProviderKind.Antigravity),
                    new StubReadyProvider(cxScan, TokenProviderKind.Codex),
                    new StubReadyProvider(clScan, TokenProviderKind.Claude),
                };

                win = new TokenUsageWindow(withoutPi, initialZoom: 1.0, initialProviderId: "pi")
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = -20_000,
                    Top = -20_000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                };
                RunScanPump(win);

                AssertEqual(win.HasProviderTab(TokenProviderKind.Pi), false, "Without Pi: Pi provider tab must be hidden");
                AssertEqual(win.HeatmapAllLegendCodes.Contains("PI"), false, "Without Pi: HeatmapAllLegend must omit PI");
                AssertEqual(win.SelectedProvider, (TokenProviderKind?)null, "Without Pi: initialProviderId='pi' falls back to All");
                AssertEqual(win.VisibleProvidersBreakdownRowCount, 3, "Without Pi: 3 provider breakdown rows");

                win.Close();
                win = null;

                // Case B: Pi installed -> tab and legend show PI; initialProviderId="pi" opens Pi tab; 4-segment workspace bar works
                var withPi = new ITokenUsageProvider[]
                {
                    new StubReadyProvider(agScan, TokenProviderKind.Antigravity),
                    new StubReadyProvider(cxScan, TokenProviderKind.Codex),
                    new StubReadyProvider(clScan, TokenProviderKind.Claude),
                    new StubReadyProvider(piScan, TokenProviderKind.Pi),
                };

                win = new TokenUsageWindow(withPi, initialZoom: 1.0, initialProviderId: "pi")
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = -20_000,
                    Top = -20_000,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Opacity = 0,
                };
                RunScanPump(win);

                AssertEqual(win.HasProviderTab(TokenProviderKind.Pi), true, "With Pi: Pi provider tab must be visible");
                AssertEqual(win.HeatmapAllLegendCodes.Contains("PI"), true, "With Pi: HeatmapAllLegend must contain PI");
                AssertEqual(win.SelectedProvider, (TokenProviderKind?)TokenProviderKind.Pi, "With Pi: initialProviderId='pi' selects Pi tab");

                win.SelectProvider(null);
                win.UpdateLayout();
                AssertEqual(win.VisibleProvidersBreakdownRowCount, 4, "With Pi: All tab displays 4 provider breakdown rows");

                win.SelectDetailTab("Workspaces");
                win.UpdateLayout();
                AssertEqual(win.VisibleWorkspacesRowCount, 1, "All tab merges shared workspace across all 4 providers");

                win.SelectDetailTab("Models");
                win.UpdateLayout();
                AssertEqual(win.VisibleModelsRowCount, 4, "All tab renders models across all 4 providers");

                win.Close();
                win = null;
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                try { win?.Close(); } catch { }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadError is not null)
            throw new InvalidOperationException($"STA Pi conditional visibility test failed: {threadError}", threadError);
    }

    private static void RunLocalSmoke()
    {
        Console.OutputEncoding = Encoding.UTF8;
        var tmpAgCache = Path.Combine(Path.GetTempPath(), "cockpit-overlay-smoke-ag.json");
        var tmpCxCache = Path.Combine(Path.GetTempPath(), "cockpit-overlay-smoke-codex.json");
        var tmpClCache = Path.Combine(Path.GetTempPath(), "cockpit-overlay-smoke-claude.json");
        var tmpPiCache = Path.Combine(Path.GetTempPath(), "cockpit-overlay-smoke-pi.json");
        try
        {
            void PrintReport(string label, TokenScanReport cold, TokenScanReport warm)
            {
                var snap = TokenUsageAggregator.Build(warm, new TokenDashboardFilter { PeriodDays = 30, HideEmptySessions = true });
                Console.WriteLine($"=== {label} ===");
                Console.WriteLine($"ColdScan: files={cold.DbFilesChecked}, misses={cold.CacheMisses}, {cold.DurationMs} ms");
                Console.WriteLine($"WarmScan: files={warm.DbFilesChecked}, hits={warm.CacheHits}, {warm.DurationMs} ms");
                Console.WriteLine($"30d Totals: sessions={snap.MatchingSessionCount}, turns={snap.TotalTurnCount}, total={TokenPricing.FormatCompactTokens(snap.TotalTokens)} ({snap.TotalTokens:N0}), cacheHit={TokenPricing.FormatPercent(snap.CacheHitPercent)}, cost={TokenPricing.FormatApproxUsd(snap.TotalCostUsd)}");
                foreach (var m in snap.Models.Take(5))
                    Console.WriteLine($"  Model {m.ModelDisplayName,-28} | sess={m.SessionCount,3} | turns={m.TurnCount,5} | total={TokenPricing.FormatCompactTokens(m.TotalTokens),8} | hit={TokenPricing.FormatPercent(m.CacheHitPercent)} | {TokenPricing.FormatApproxUsd(m.CostUsd)}");
                foreach (var w in snap.Workspaces.Take(5))
                    Console.WriteLine($"  Proj  {w.Name,-28} | sess={w.SessionCount,3} | turns={w.TurnCount,5} | total={TokenPricing.FormatCompactTokens(w.TotalTokens),8} | hit={TokenPricing.FormatPercent(w.CacheHitPercent)} | {TokenPricing.FormatApproxUsd(w.CostUsd)}");
            }

            var ag = new TokenUsageScanner(tmpAgCache);
            PrintReport("Antigravity", ag.Scan(forceRescan: true), ag.Scan(forceRescan: false));

            var cx = new CodexTokenUsageScanner(tmpCxCache);
            PrintReport("Codex", cx.Scan(forceRescan: true), cx.Scan(forceRescan: false));

            var cl = new ClaudeTokenUsageScanner(tmpClCache);
            PrintReport("Claude", cl.Scan(forceRescan: true), cl.Scan(forceRescan: false));

            if (PiTokenUsageScanner.IsInstalled())
            {
                var pi = new PiTokenUsageScanner(tmpPiCache);
                PrintReport("Pi", pi.Scan(forceRescan: true), pi.Scan(forceRescan: false));
            }
        }
        finally
        {
            foreach (var p in new[] { tmpAgCache, tmpCxCache, tmpClCache, tmpPiCache })
                try { File.Delete(p); } catch { }
        }
    }
}
