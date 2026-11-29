using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using CockpitOverlay.Core;

namespace CockpitOverlay.Tests;

internal static class Program
{
    private static int passed;
    private static int failed;

    private static void Main()
    {
        Run("QuotaExtractor: извлекает gemini-5h/weekly и исключает Claude/3P/Argon", TestQuotaExtractorSummaryAndExclusions);
        Run("QuotaExtractor: поддерживает формат gemini:5h и carbon:weekly", TestQuotaExtractorColonFormat);
        Run("QuotaExtractor: fallback для старого формата без 5h/weekly бакетов", TestQuotaExtractorLegacyFallback);
        Run("QuotaExtractor: сортировка остальных аккаунтов", TestSortOtherAccounts);
        Run("ResetTimeFormatter: парсинг RFC3339, naive UTC и epoch (сек/мс)", TestResetTimeParsing);
        Run("ResetTimeFormatter: компактное форматирование обратного отсчёта на английском", TestResetTimeFormatting);
        Run("ServerDiscovery: выбор свежего server.json, .data-root и переопределения", TestServerDiscovery);
        Run("CockpitProtocol: сериализация запросов и разбор ответов/событий (включая switch)", TestCockpitProtocol);
        Run("OverlayConfig: загрузка, комментарии, нормализация и switchPlatform", TestOverlayConfig);
        Run("OverlayConfig: проверка совпадения пути автозапуска", TestAutostartMatching);
        Run("Assets: загрузка многоразмерной иконки Assets/app.ico", TestAppIcon);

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
                  "pollIntervalSeconds": 2,
                  "cockpitDataDir": "  C:\\data  ",
                  "switchPlatform": "   ",
                }
                """);

            var cfg = OverlayConfig.Load(path);
            AssertEqual(cfg.WidgetEnabled, false, "WidgetEnabled");
            AssertEqual(cfg.WidgetOffset, 0, "WidgetOffset clamped to >= 0");
            AssertEqual(cfg.WidgetPinned, true, "WidgetPinned");
            AssertEqual(cfg.ColorLevels, true, "ColorLevels default");
            AssertEqual(cfg.PollIntervalSeconds, OverlayConfig.MinPollIntervalSeconds, "PollInterval clamped");
            AssertEqual(cfg.CockpitDataDir, @"C:\data", "CockpitDataDir trimmed");
            AssertEqual(cfg.SwitchPlatform, CockpitProtocol.AntigravityIdePlatform, "SwitchPlatform default");

            cfg.WidgetOffset = 120;
            cfg.PollIntervalSeconds = 45;
            cfg.ColorLevels = false;
            cfg.SwitchPlatform = "antigravity";
            cfg.Save(path);

            var reloaded = OverlayConfig.Load(path);
            AssertEqual(reloaded.WidgetOffset, 120, "Saved WidgetOffset");
            AssertEqual(reloaded.PollIntervalSeconds, 45, "Saved PollIntervalSeconds");
            AssertEqual(reloaded.ColorLevels, false, "Saved ColorLevels");
            AssertEqual(reloaded.SwitchPlatform, "antigravity", "Saved SwitchPlatform");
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
        foreach (int sz in new[] { 16, 24, 32 })
        {
            using var icon = new System.Drawing.Icon(icoPath!, sz, sz);
            AssertEqual(icon.Width, sz, $"Icon width {sz}");
            AssertEqual(icon.Height, sz, $"Icon height {sz}");
        }
    }
}
