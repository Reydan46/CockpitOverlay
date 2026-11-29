using System;
using System.Collections.Generic;
using System.Linq;

namespace CockpitOverlay.Core;

/// <summary>
/// Extracts 5h and Weekly Antigravity quota windows while strictly excluding Claude/3P and retired Argon buckets.
/// </summary>
public static class QuotaExtractor
{
    public static (QuotaWindow? FiveHour, QuotaWindow? Weekly, IReadOnlyList<QuotaWindow> ExtraWindows) Extract(
        IReadOnlyList<RawModelQuota>? rawModels)
    {
        if (rawModels is null || rawModels.Count == 0)
            return (null, null, Array.Empty<QuotaWindow>());

        var valid = rawModels
            .Where(m => !string.IsNullOrWhiteSpace(m.Name) && !IsExcluded(m.Name))
            .ToList();

        if (valid.Count == 0)
            return (null, null, Array.Empty<QuotaWindow>());

        var summaryBuckets = valid.Where(m => IsSummaryBucket(m.Name)).ToList();
        if (summaryBuckets.Count > 0)
            return ExtractFromSummaryBuckets(summaryBuckets);

        return ExtractLegacyFallback(valid);
    }

    private static (QuotaWindow? FiveHour, QuotaWindow? Weekly, IReadOnlyList<QuotaWindow> ExtraWindows) ExtractFromSummaryBuckets(
        List<RawModelQuota> buckets)
    {
        var fiveHourRaw = FindPreferred(buckets, "gemini-5h", "gemini:5h")
            ?? buckets.FirstOrDefault(m => EndsWithPeriod(m.Name, "5h"));

        var weeklyRaw = FindPreferred(buckets, "gemini-weekly", "gemini:weekly")
            ?? buckets.FirstOrDefault(m => EndsWithPeriod(m.Name, "weekly") && !IsCarbon(m.Name));

        var fiveHour = fiveHourRaw is not null ? ToWindow(fiveHourRaw, "5h") : null;
        var weekly = weeklyRaw is not null ? ToWindow(weeklyRaw, "Week") : null;

        var extras = new List<QuotaWindow>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (fiveHour is not null) seenIds.Add(fiveHour.Id);
        if (weekly is not null) seenIds.Add(weekly.Id);

        foreach (var bucket in buckets)
        {
            if (!seenIds.Add(bucket.Name))
                continue;

            extras.Add(ToWindow(bucket, FormatExtraLabel(bucket)));
        }

        return (fiveHour, weekly, extras);
    }

    private static (QuotaWindow? FiveHour, QuotaWindow? Weekly, IReadOnlyList<QuotaWindow> ExtraWindows) ExtractLegacyFallback(
        List<RawModelQuota> models)
    {
        // Legacy fallback only when no 5h/weekly summary buckets exist:
        // summarize Gemini-family models into the 5h slot using worst remaining % and earliest reset.
        var geminiModels = models
            .Where(m => m.Name.Contains("gemini", StringComparison.OrdinalIgnoreCase) && !IsCarbon(m.Name))
            .ToList();

        if (geminiModels.Count == 0)
            return (null, null, Array.Empty<QuotaWindow>());

        var minPct = geminiModels.Min(m => Math.Clamp(m.Percentage, 0, 100));
        DateTimeOffset? earliestReset = geminiModels
            .Select(m => ResetTimeFormatter.ParseResetTime(m.ResetTime))
            .Where(dt => dt.HasValue)
            .OrderBy(dt => dt!.Value)
            .FirstOrDefault();

        var fiveHour = new QuotaWindow(
            Id: "gemini:legacy",
            Label: "5h",
            Percentage: minPct,
            ResetAt: earliestReset,
            IsExhausted: minPct <= 0);

        return (fiveHour, null, Array.Empty<QuotaWindow>());
    }

    public static IReadOnlyList<AccountQuotaState> SortOtherAccounts(IEnumerable<AccountQuotaState> accounts)
    {
        return accounts
            .OrderBy(a => a.Disabled || a.IsForbidden ? 1 : 0)
            .ThenBy(a => a.Weekly?.ResetAt.HasValue == true ? 0 : 1)
            .ThenBy(a => a.Weekly?.ResetAt ?? DateTimeOffset.MaxValue)
            .ThenBy(a => a.FiveHour?.ResetAt ?? DateTimeOffset.MaxValue)
            .ThenByDescending(a => a.Weekly?.Percentage ?? -1)
            .ThenBy(a => a.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsExcluded(string name)
    {
        var lower = name.Trim().ToLowerInvariant();
        if (lower.Length == 0) return true;

        // Strictly exclude Claude / 3P / GPT buckets
        if (lower.StartsWith("3p-", StringComparison.Ordinal) ||
            lower.StartsWith("3p:", StringComparison.Ordinal) ||
            lower.StartsWith("claude", StringComparison.Ordinal) ||
            lower.StartsWith("gpt-", StringComparison.Ordinal) ||
            lower.Contains("claude", StringComparison.Ordinal) ||
            lower.Contains("gpt", StringComparison.Ordinal))
        {
            return true;
        }

        // Exclude retired Argon buckets (mirrors QuotaSummaryWindow::is_retired_argon in cockpit-core)
        if (lower is "argon:5h" or "argon:weekly" ||
            (lower.StartsWith("gemini-argon-", StringComparison.Ordinal) &&
             (lower.EndsWith("-5h", StringComparison.Ordinal) || lower.EndsWith("-weekly", StringComparison.Ordinal))))
        {
            return true;
        }

        return false;
    }

    private static bool IsSummaryBucket(string name) =>
        EndsWithPeriod(name, "5h") || EndsWithPeriod(name, "weekly");

    private static bool EndsWithPeriod(string name, string period) =>
        name.EndsWith("-" + period, StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(":" + period, StringComparison.OrdinalIgnoreCase);

    private static bool IsCarbon(string name) =>
        name.Contains("carbon", StringComparison.OrdinalIgnoreCase);

    private static RawModelQuota? FindPreferred(List<RawModelQuota> buckets, params string[] names)
    {
        foreach (var target in names)
        {
            var hit = buckets.FirstOrDefault(m => string.Equals(m.Name, target, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }
        return null;
    }

    private static QuotaWindow ToWindow(RawModelQuota raw, string label)
    {
        var pct = Math.Clamp(raw.Percentage, 0, 100);
        var exhausted = raw.SummaryExhausted ?? (pct <= 0);
        if (exhausted && pct > 0)
            pct = 0;

        return new QuotaWindow(
            Id: raw.Name,
            Label: label,
            Percentage: pct,
            ResetAt: ResetTimeFormatter.ParseResetTime(raw.ResetTime),
            IsExhausted: exhausted);
    }

    private static string FormatExtraLabel(RawModelQuota bucket)
    {
        if (IsCarbon(bucket.Name))
            return EndsWithPeriod(bucket.Name, "5h") ? "Carbon (5h)" : "Carbon (Week)";

        if (!string.IsNullOrWhiteSpace(bucket.DisplayName))
            return bucket.DisplayName.Trim();

        return bucket.Name;
    }
}
