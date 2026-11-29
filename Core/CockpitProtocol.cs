using System;
using System.Collections.Generic;
using System.Text.Json;

namespace CockpitOverlay.Core;

public enum WsEventKind
{
    Unknown,
    Ready,
    DataChanged,
    AccountSwitched,
    Pong,
    AccountsResponse,
    AutomationResponse,
    ErrorResponse,
}

public sealed record ParsedWsEnvelope(
    WsEventKind Kind,
    string? RequestId,
    string? Version,
    string? Source,
    string? AccountId,
    string? Email,
    string? Error,
    JsonElement Payload);

public sealed record AccountsResponseData(
    IReadOnlyList<AccountDescriptor> Accounts,
    string? CurrentAccountId);

public sealed record AutomationError(string Code, string Message);

public sealed record AutomationQuotaResult(
    bool IsOk,
    QuotaSnapshotPayload? Quota,
    AutomationError? Error);

public sealed record AutomationSwitchResult(
    bool IsOk,
    string? Effect,
    IReadOnlyList<string> Warnings,
    AutomationError? Error);

/// <summary>
/// Builds and parses Cockpit Tools WebSocket messages (WS API + Automation v1).
/// </summary>
public static class CockpitProtocol
{
    public const int AutomationVersion = 1;
    public const string AntigravityPlatform = "antigravity";
    public const string AntigravityIdePlatform = "antigravity_ide";

    public static string BuildPing() => """{"type":"ping"}""";

    public static string BuildGetAccountsRequest(string requestId)
    {
        return JsonSerializer.Serialize(new
        {
            type = "request.get_accounts",
            payload = new
            {
                request_id = requestId,
            },
        });
    }

    public static string BuildAutomationQuotaRequest(
        string requestId,
        string authToken,
        string accountId,
        bool refresh,
        string platform = AntigravityPlatform)
    {
        return JsonSerializer.Serialize(new
        {
            type = "request.automation",
            payload = new
            {
                version = AutomationVersion,
                requestId,
                authToken,
                command = new
                {
                    operation = "quota",
                    platform,
                    accountId,
                    refresh,
                },
            },
        });
    }

    public static string BuildAutomationSwitchRequest(
        string requestId,
        string authToken,
        string accountId,
        string platform = AntigravityIdePlatform)
    {
        return JsonSerializer.Serialize(new
        {
            type = "request.automation",
            payload = new
            {
                version = AutomationVersion,
                requestId,
                authToken,
                command = new
                {
                    operation = "switch",
                    platform,
                    accountId,
                },
            },
        });
    }

    public static ParsedWsEnvelope ParseEnvelope(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var type = TryGetString(root, "type") ?? string.Empty;
        var payload = root.TryGetProperty("payload", out var p) ? p.Clone() : default;

        return type switch
        {
            "pong" => new ParsedWsEnvelope(WsEventKind.Pong, null, null, null, null, null, null, payload),
            "event.ready" => new ParsedWsEnvelope(
                WsEventKind.Ready,
                null,
                TryGetString(payload, "version"),
                null,
                null,
                null,
                null,
                payload),
            "event.data_changed" => new ParsedWsEnvelope(
                WsEventKind.DataChanged,
                null,
                null,
                TryGetString(payload, "source"),
                null,
                null,
                null,
                payload),
            "event.account_switched" => new ParsedWsEnvelope(
                WsEventKind.AccountSwitched,
                null,
                null,
                null,
                TryGetString(payload, "account_id"),
                TryGetString(payload, "email"),
                null,
                payload),
            "response.accounts" => new ParsedWsEnvelope(
                WsEventKind.AccountsResponse,
                TryGetString(payload, "request_id"),
                null,
                null,
                null,
                null,
                null,
                payload),
            "response.automation" => new ParsedWsEnvelope(
                WsEventKind.AutomationResponse,
                TryGetString(payload, "requestId"),
                null,
                null,
                null,
                null,
                null,
                payload),
            "response.error" => new ParsedWsEnvelope(
                WsEventKind.ErrorResponse,
                TryGetString(payload, "request_id"),
                null,
                null,
                null,
                null,
                TryGetString(payload, "error"),
                payload),
            _ => new ParsedWsEnvelope(WsEventKind.Unknown, null, null, null, null, null, null, payload),
        };
    }

    public static AccountsResponseData ParseAccountsResponse(JsonElement payload)
    {
        var currentId = TryGetString(payload, "current_account_id");
        var list = new List<AccountDescriptor>();

        if (payload.ValueKind == JsonValueKind.Object &&
            payload.TryGetProperty("accounts", out var accountsEl) &&
            accountsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in accountsEl.EnumerateArray())
            {
                var id = TryGetString(item, "id");
                var email = TryGetString(item, "email") ?? id ?? string.Empty;
                if (string.IsNullOrWhiteSpace(id))
                    continue;

                list.Add(new AccountDescriptor(
                    Id: id,
                    Email: email,
                    Name: TryGetString(item, "name"),
                    IsCurrent: TryGetBool(item, "is_current") ?? (id == currentId),
                    Disabled: TryGetBool(item, "disabled") ?? false,
                    LastUsed: TryGetInt64(item, "last_used") ?? 0,
                    SubscriptionTier: TryGetString(item, "subscription_tier")));
            }
        }

        return new AccountsResponseData(list, currentId);
    }

    public static AutomationQuotaResult ParseAutomationQuotaResponse(JsonElement payload)
    {
        if (!TryValidateAutomationReply(payload, out var error))
            return new AutomationQuotaResult(false, null, error);

        if (!payload.TryGetProperty("data", out var outerData) ||
            outerData.ValueKind != JsonValueKind.Object)
        {
            return new AutomationQuotaResult(false, null, new AutomationError("invalid_response", "Missing data field"));
        }

        var accountId = TryGetString(outerData, "accountId") ?? string.Empty;
        if (!outerData.TryGetProperty("quota", out var quotaEl) ||
            quotaEl.ValueKind != JsonValueKind.Object)
        {
            return new AutomationQuotaResult(
                true,
                new QuotaSnapshotPayload(accountId, "unavailable", null, false, false, Array.Empty<RawModelQuota>()),
                null);
        }

        var quotaStatus = TryGetString(quotaEl, "status") ?? "unavailable";
        var updatedEpoch = TryGetInt64(quotaEl, "updatedAt");
        DateTimeOffset? updatedAt = updatedEpoch is > 0
            ? DateTimeOffset.FromUnixTimeSeconds(updatedEpoch.Value)
            : null;

        var isStale = string.Equals(quotaStatus, "stale", StringComparison.OrdinalIgnoreCase);
        var isForbidden = false;
        var models = new List<RawModelQuota>();

        if (quotaEl.TryGetProperty("data", out var innerData) && innerData.ValueKind == JsonValueKind.Object)
        {
            if (TryGetBool(innerData, "summaryStale") == true)
                isStale = true;
            if (TryGetBool(innerData, "forbidden") == true)
                isForbidden = true;

            if (innerData.TryGetProperty("models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in modelsEl.EnumerateArray())
                {
                    var name = TryGetString(m, "name");
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    models.Add(new RawModelQuota(
                        Name: name,
                        DisplayName: TryGetString(m, "display_name"),
                        Percentage: TryGetInt32(m, "percentage") ?? 0,
                        ResetTime: TryGetString(m, "reset_time"),
                        SummaryExhausted: TryGetBool(m, "summary_exhausted")));
                }
            }
        }

        return new AutomationQuotaResult(
            true,
            new QuotaSnapshotPayload(accountId, quotaStatus, updatedAt, isStale, isForbidden, models),
            null);
    }

    public static AutomationSwitchResult ParseAutomationSwitchResponse(JsonElement payload)
    {
        if (!TryValidateAutomationReply(payload, out var error))
            return new AutomationSwitchResult(false, null, Array.Empty<string>(), error);

        string? effect = null;
        var warnings = new List<string>();

        if (payload.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            effect = TryGetString(data, "effect");
            if (data.TryGetProperty("warnings", out var warningsEl) && warningsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var w in warningsEl.EnumerateArray())
                {
                    if (w.ValueKind == JsonValueKind.String && w.GetString() is { Length: > 0 } text)
                        warnings.Add(text);
                }
            }
        }

        return new AutomationSwitchResult(true, effect, warnings, null);
    }

    private static bool TryValidateAutomationReply(JsonElement payload, out AutomationError? error)
    {
        var version = TryGetInt32(payload, "version");
        if (version.HasValue && version.Value != AutomationVersion)
        {
            error = new AutomationError("version_mismatch", $"Incompatible protocol version: {version.Value}");
            return false;
        }

        var status = TryGetString(payload, "status");
        if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
        {
            var code = TryGetString(payload, "code") ?? "operation_failed";
            var msg = TryGetString(payload, "message") ?? code;
            error = new AutomationError(code, msg);
            return false;
        }

        if (!string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
        {
            error = new AutomationError("invalid_response", "Invalid automation response");
            return false;
        }

        error = null;
        return true;
    }

    private static string? TryGetString(JsonElement el, string prop)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var val))
            return null;
        return val.ValueKind == JsonValueKind.String ? val.GetString() : null;
    }

    private static bool? TryGetBool(JsonElement el, string prop)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var val))
            return null;
        return val.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    private static int? TryGetInt32(JsonElement el, string prop)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var val))
            return null;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var num))
            return num;
        return null;
    }

    private static long? TryGetInt64(JsonElement el, string prop)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var val))
            return null;
        if (val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out var num))
            return num;
        return null;
    }
}
