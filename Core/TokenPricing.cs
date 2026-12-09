using System;
using System.Globalization;

namespace CockpitOverlay.Core;

/// <summary>
/// API-equivalent token pricing (USD per 1M tokens) and compact number formatters.
/// </summary>
public static class TokenPricing
{
    public readonly record struct ModelRate(
        double InputPerMillion,
        double OutputPerMillion,
        double CacheReadPerMillion,
        double CacheWritePerMillion);

    // Default Gemini 4 / Flash rate ($0.50 in, $3.00 out+thinking, $0.05 cache read) — matches Cockpit Tools API cost
    private static readonly ModelRate GeminiDefaultRate = new(0.50, 3.00, 0.05, 0.50);
    private static readonly ModelRate GeminiProRate = new(1.25, 10.00, 0.3125, 1.25);
    private static readonly ModelRate ClaudeSonnetRate = new(3.00, 15.00, 0.30, 3.75);
    private static readonly ModelRate ClaudeOpusRate = new(5.00, 25.00, 0.50, 6.25);
    private static readonly ModelRate ClaudeHaikuRate = new(1.00, 5.00, 0.10, 1.25);
    private static readonly ModelRate OpenAiDefaultRate = new(2.50, 10.00, 1.25, 2.50);
    private static readonly ModelRate OpenAiMiniRate = new(0.15, 0.60, 0.075, 0.15);
    private static readonly NumberFormatInfo SpaceGroupNumberFormat = CreateSpaceGroupNumberFormat();

    private static NumberFormatInfo CreateSpaceGroupNumberFormat()
    {
        var nfi = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        nfi.NumberGroupSeparator = " ";
        return NumberFormatInfo.ReadOnly(nfi);
    }

    private static bool ContainsIgnoreCase(string? a, string? b, string needle) =>
        (a is not null && a.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
        (b is not null && b.Contains(needle, StringComparison.OrdinalIgnoreCase));

    public static ModelRate GetRate(string? modelDisplayName, string? providerName = null)
    {
        if (ContainsIgnoreCase(modelDisplayName, providerName, "claude")
            || ContainsIgnoreCase(modelDisplayName, providerName, "anthropic"))
        {
            if (ContainsIgnoreCase(modelDisplayName, providerName, "opus"))
                return ClaudeOpusRate;
            if (ContainsIgnoreCase(modelDisplayName, providerName, "haiku"))
                return ClaudeHaikuRate;
            return ClaudeSonnetRate;
        }

        if (ContainsIgnoreCase(modelDisplayName, providerName, "gpt")
            || ContainsIgnoreCase(modelDisplayName, providerName, "openai")
            || ContainsIgnoreCase(modelDisplayName, providerName, "codex")
            || ContainsIgnoreCase(modelDisplayName, providerName, "o1")
            || ContainsIgnoreCase(modelDisplayName, providerName, "o3")
            || ContainsIgnoreCase(modelDisplayName, providerName, "o4"))
        {
            if (ContainsIgnoreCase(modelDisplayName, providerName, "mini")
                || ContainsIgnoreCase(modelDisplayName, providerName, "nano"))
                return OpenAiMiniRate;
            return OpenAiDefaultRate;
        }

        if (ContainsIgnoreCase(modelDisplayName, providerName, "gemini")
            && ContainsIgnoreCase(modelDisplayName, providerName, "pro"))
            return GeminiProRate;

        return GeminiDefaultRate;
    }

    public const long GeminiContextWindowTokens = 1_000_000;
    public const long ClaudeContextWindowTokens = 200_000;
    public const long OpenAiContextWindowTokens = 400_000;

    public static long GetContextWindowTokens(string? modelDisplayName, string? providerName = null)
    {
        if (ContainsIgnoreCase(modelDisplayName, providerName, "claude")
            || ContainsIgnoreCase(modelDisplayName, providerName, "anthropic"))
            return ClaudeContextWindowTokens;

        if (ContainsIgnoreCase(modelDisplayName, providerName, "gpt")
            || ContainsIgnoreCase(modelDisplayName, providerName, "openai")
            || ContainsIgnoreCase(modelDisplayName, providerName, "codex")
            || ContainsIgnoreCase(modelDisplayName, providerName, "o1")
            || ContainsIgnoreCase(modelDisplayName, providerName, "o3")
            || ContainsIgnoreCase(modelDisplayName, providerName, "o4"))
            return OpenAiContextWindowTokens;

        return GeminiContextWindowTokens;
    }

    public static double EstimateCostUsd(
        string? modelDisplayName,
        string? providerName,
        long inputTokens,
        long thinkingTokens,
        long outputTokens,
        long cacheReadTokens,
        long cacheWriteTokens = 0)
    {
        var rate = GetRate(modelDisplayName, providerName);
        double cost =
            inputTokens * rate.InputPerMillion +
            (thinkingTokens + outputTokens) * rate.OutputPerMillion +
            cacheReadTokens * rate.CacheReadPerMillion +
            cacheWriteTokens * rate.CacheWritePerMillion;
        return cost / 1_000_000.0;
    }

    public static double EstimateCacheSavingsUsd(
        string? modelDisplayName,
        string? providerName,
        long cacheReadTokens)
    {
        if (cacheReadTokens <= 0)
            return 0.0;

        var rate = GetRate(modelDisplayName, providerName);
        double deltaPerMillion = Math.Max(0.0, rate.InputPerMillion - rate.CacheReadPerMillion);
        return cacheReadTokens * deltaPerMillion / 1_000_000.0;
    }

    public static (double CostUsd, double CacheSavingsUsd) EstimateCostAndSavingsUsd(
        string? modelDisplayName,
        string? providerName,
        long inputTokens,
        long thinkingTokens,
        long outputTokens,
        long cacheReadTokens,
        long cacheWriteTokens = 0)
    {
        var rate = GetRate(modelDisplayName, providerName);
        double cost =
            inputTokens * rate.InputPerMillion +
            (thinkingTokens + outputTokens) * rate.OutputPerMillion +
            cacheReadTokens * rate.CacheReadPerMillion +
            cacheWriteTokens * rate.CacheWritePerMillion;
        double savings = cacheReadTokens > 0
            ? cacheReadTokens * Math.Max(0.0, rate.InputPerMillion - rate.CacheReadPerMillion) / 1_000_000.0
            : 0.0;
        return (cost / 1_000_000.0, savings);
    }

    public static string FormatCompactTokens(long value)
    {
        if (value <= 0) return "0";
        if (value < 1_000) return value.ToString(CultureInfo.InvariantCulture);
        if (value < 1_000_000)
        {
            double k = value / 1_000.0;
            return (k >= 100 ? k.ToString("F1", CultureInfo.InvariantCulture) : k.ToString("F1", CultureInfo.InvariantCulture)) + "K";
        }
        if (value < 1_000_000_000)
        {
            double m = value / 1_000_000.0;
            return m.ToString("F2", CultureInfo.InvariantCulture) + "M";
        }

        double b = value / 1_000_000_000.0;
        return b.ToString("F2", CultureInfo.InvariantCulture) + "B";
    }

    public static string FormatGroupedInt(long value)
    {
        if (value == 0) return "0";
        return value.ToString("N0", SpaceGroupNumberFormat);
    }

    public static string FormatApproxUsd(double usd)
    {
        if (usd <= 0.0005)
            return "≈ $0.00";
        if (usd < 0.01)
            return "≈ <$0.01";
        return $"≈ ${usd.ToString("F2", CultureInfo.InvariantCulture)}";
    }

    public static string FormatPerTurnUsd(double usd)
    {
        if (usd <= 0.00005)
            return "≈ $0.000";
        if (usd < 0.10)
            return $"≈ ${usd.ToString("F3", CultureInfo.InvariantCulture)}";
        return $"≈ ${usd.ToString("F2", CultureInfo.InvariantCulture)}";
    }

    public static string FormatPercent(double sharePercent)
    {
        if (sharePercent <= 0.0) return "0.0%";
        return sharePercent.ToString("F1", CultureInfo.InvariantCulture) + "%";
    }
}
