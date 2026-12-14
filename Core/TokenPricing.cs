using System;
using System.Globalization;
using System.Text;

namespace CockpitOverlay.Core;

/// <summary>
/// API-equivalent token pricing (USD per 1M tokens) and compact number formatters.
/// </summary>
public static class TokenPricing
{
    /// <summary>2026-12-01T00:00:00Z in UTC milliseconds (Gemini 4 Argon/Carbon introductory 50% rate ends).</summary>
    public const long TsDec1_2026Ms = 1_796_083_200_000L;
    /// <summary>2027-01-01T00:00:00Z in UTC milliseconds (Gemini 3.8 Flash introductory rate ends).</summary>
    public const long TsJan1_2027Ms = 1_798_761_600_000L;
    /// <summary>2027-01-12T00:00:00Z in UTC milliseconds (Gemini 4 Neon/Hydrogen cache-write billing begins).</summary>
    public const long TsJan12_2027Ms = 1_799_712_000_000L;

    public readonly record struct ModelRate(
        double InputPerMillion,
        double OutputPerMillion,
        double CacheReadPerMillion,
        double CacheWritePerMillion);

    // Claude reference API rates
    private static readonly ModelRate ClaudeOpus55Rate = new(4.00, 20.00, 0.20, 5.00);
    private static readonly ModelRate ClaudeOpus45Rate = new(5.00, 25.00, 0.50, 6.25);
    private static readonly ModelRate ClaudeOpus4Rate = new(15.00, 75.00, 1.50, 18.75);
    private static readonly ModelRate ClaudeSonnet55Rate = new(2.00, 10.00, 0.10, 2.50);
    private static readonly ModelRate ClaudeSonnetRate = new(3.00, 15.00, 0.30, 3.75);
    private static readonly ModelRate ClaudeHaikuRate = new(1.00, 5.00, 0.10, 1.25);

    // Gemini reference API rates (including time-aware transitions)
    private static readonly ModelRate GeminiArgonIntroRate = new(2.00, 10.00, 0.10, 0.0);
    private static readonly ModelRate GeminiArgonStandardRate = new(4.00, 20.00, 0.20, 0.0);
    private static readonly ModelRate Gemini31ProRate = new(2.00, 12.00, 0.20, 2.00);
    private static readonly ModelRate GeminiProRate = new(1.25, 10.00, 0.125, 1.25);
    private static readonly ModelRate Gemini25FlashLiteRate = new(0.10, 0.40, 0.01, 0.10);
    private static readonly ModelRate Gemini31FlashLiteRate = new(0.25, 1.50, 0.025, 0.25);
    private static readonly ModelRate Gemini38FlashIntroRate = new(0.75, 3.75, 0.075, 0.0);
    private static readonly ModelRate Gemini38FlashStandardRate = new(1.50, 7.50, 0.15, 0.0);
    private static readonly ModelRate Gemini3FlashRate = new(0.50, 3.00, 0.05, 0.50);
    private static readonly ModelRate GeminiDefaultRate = new(0.30, 2.50, 0.03, 0.30);

    // OpenAI / Codex reference API rates (standard context <=272K; 30m cache write for GPT-6)
    private static readonly ModelRate OpenAiGpt6AstraRate = new(8.00, 40.00, 0.40, 10.00);
    private static readonly ModelRate OpenAiGpt60AstraRate = new(10.00, 50.00, 1.00, 12.50);
    private static readonly ModelRate OpenAiGpt6SolRate = new(2.00, 10.00, 0.10, 2.50);
    private static readonly ModelRate OpenAiGpt6TerraRate = new(1.00, 5.00, 0.05, 1.25);
    private static readonly ModelRate OpenAiGpt6LunaRate = new(0.10, 0.50, 0.01, 0.125);
    private static readonly ModelRate OpenAiGpt54ProRate = new(30.00, 180.00, 30.00, 30.00);
    private static readonly ModelRate OpenAiGpt54Rate = new(2.50, 15.00, 0.25, 2.50);
    private static readonly ModelRate OpenAiGpt54MiniRate = new(0.75, 4.50, 0.075, 0.75);
    private static readonly ModelRate OpenAiGpt54NanoRate = new(0.20, 1.25, 0.02, 0.20);
    private static readonly ModelRate OpenAiGpt52Rate = new(1.75, 14.00, 0.175, 1.75);
    private static readonly ModelRate OpenAiGpt5Rate = new(1.25, 10.00, 0.125, 1.25);
    private static readonly ModelRate OpenAiGpt5MiniRate = new(0.25, 2.00, 0.025, 0.25);
    private static readonly ModelRate OpenAiGpt5NanoRate = new(0.05, 0.40, 0.005, 0.05);
    private static readonly ModelRate OpenAiDefaultRate = new(2.50, 10.00, 1.25, 2.50);
    private static readonly ModelRate OpenAiMiniRate = new(0.15, 0.60, 0.075, 0.15);
    private static readonly ModelRate ZeroRate = new(0.0, 0.0, 0.0, 0.0);
    private static readonly NumberFormatInfo SpaceGroupNumberFormat = CreateSpaceGroupNumberFormat();

    private static NumberFormatInfo CreateSpaceGroupNumberFormat()
    {
        var nfi = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        nfi.NumberGroupSeparator = " ";
        return NumberFormatInfo.ReadOnly(nfi);
    }

    private static string NormalizeForMatch(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var sb = new StringBuilder(raw.Length + 2);
        sb.Append(' ');
        bool prevSpace = true;
        foreach (char ch in raw)
        {
            char mapped = ch is '-' or '_' or '.' or '(' or ')' or '/' or ':'
                ? ' '
                : char.ToLowerInvariant(ch);

            if (char.IsWhiteSpace(mapped))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(mapped);
                prevSpace = false;
            }
        }

        if (!prevSpace)
            sb.Append(' ');

        return sb.Length <= 1 ? string.Empty : sb.ToString();
    }

    private static bool HasToken(string normalized, string paddedToken) =>
        normalized.Length > 0 && normalized.Contains(paddedToken, StringComparison.Ordinal);

    private static bool HasAnyToken(string normalizedModel, string normalizedProvider, string paddedToken) =>
        HasToken(normalizedModel, paddedToken) || HasToken(normalizedProvider, paddedToken);

    /// <summary>
    /// Resolves official API pricing rates (USD per 1M tokens), applying timestamp-based transitions when known.
    /// </summary>
    public static ModelRate GetRate(string? modelDisplayName, string? providerName = null, long? timestampMs = null)
    {
        long? effectiveTs = timestampMs is > 0 ? timestampMs : null;
        string modelNorm = NormalizeForMatch(modelDisplayName);
        string providerNorm = NormalizeForMatch(providerName);

        if (HasToken(providerNorm, " local ")
            || HasToken(providerNorm, " home ")
            || HasToken(providerNorm, " work vpn ")
            || HasToken(providerNorm, " ollama ")
            || HasToken(providerNorm, " lmstudio ")
            || HasToken(providerNorm, " vllm ")
            || HasToken(providerNorm, " llama cpp "))
        {
            return ZeroRate;
        }

        if (HasAnyToken(modelNorm, providerNorm, " claude ")
            || HasAnyToken(modelNorm, providerNorm, " anthropic "))
        {
            if (HasToken(modelNorm, " opus "))
            {
                if (HasToken(modelNorm, " 5 5 "))
                    return ClaudeOpus55Rate;
                if (HasToken(modelNorm, " 4 5 ") || HasToken(modelNorm, " 4 6 "))
                    return ClaudeOpus45Rate;
                if (HasToken(modelNorm, " 4 "))
                    return ClaudeOpus4Rate;
                return ClaudeOpus55Rate;
            }

            if (HasToken(modelNorm, " sonnet "))
            {
                return HasToken(modelNorm, " 5 5 ")
                    ? ClaudeSonnet55Rate
                    : ClaudeSonnetRate;
            }

            if (HasToken(modelNorm, " haiku "))
                return ClaudeHaikuRate;

            return ClaudeSonnetRate;
        }

        if (HasToken(modelNorm, " argon ")
            || HasToken(modelNorm, " carbon ")
            || HasToken(modelNorm, " pro orchestrator "))
        {
            return effectiveTs is < TsDec1_2026Ms
                ? GeminiArgonIntroRate
                : GeminiArgonStandardRate;
        }

        if (HasToken(modelNorm, " neon "))
        {
            double cacheWrite = effectiveTs is >= TsJan12_2027Ms ? 3.75 : 0.0;
            return new ModelRate(3.00, 15.00, 0.15, cacheWrite);
        }

        if (HasToken(modelNorm, " hydrogen ") || HasToken(modelNorm, " flash worker "))
        {
            double cacheWrite = effectiveTs is >= TsJan12_2027Ms ? 1.875 : 0.0;
            return new ModelRate(1.50, 7.50, 0.075, cacheWrite);
        }

        if (HasToken(modelNorm, " 3 1 pro ") || HasToken(modelNorm, " 3 pro "))
            return Gemini31ProRate;

        if (HasToken(modelNorm, " 2 5 pro "))
            return GeminiProRate;

        if (HasToken(modelNorm, " 2 5 flash lite "))
            return Gemini25FlashLiteRate;

        if (HasToken(modelNorm, " 3 1 flash lite ") || HasToken(modelNorm, " 3 flash lite "))
            return Gemini31FlashLiteRate;

        if (HasToken(modelNorm, " 3 8 flash "))
        {
            return effectiveTs is >= TsJan1_2027Ms
                ? Gemini38FlashStandardRate
                : Gemini38FlashIntroRate;
        }

        if (HasToken(modelNorm, " 3 1 flash ") || HasToken(modelNorm, " 3 flash "))
            return Gemini3FlashRate;

        if (HasAnyToken(modelNorm, providerNorm, " gpt ")
            || HasAnyToken(modelNorm, providerNorm, " openai ")
            || HasAnyToken(modelNorm, providerNorm, " codex ")
            || HasAnyToken(modelNorm, providerNorm, " o1 ")
            || HasAnyToken(modelNorm, providerNorm, " o3 ")
            || HasAnyToken(modelNorm, providerNorm, " o4 ")
            || HasToken(modelNorm, " astra "))
        {
            if (HasToken(modelNorm, " astra "))
            {
                if (HasToken(modelNorm, " 6 3 ") || HasToken(modelNorm, " 6 2 "))
                    return OpenAiGpt6AstraRate;
                if (HasToken(modelNorm, " 6 astra ")
                    || HasToken(modelNorm, " 6 0 astra ")
                    || HasToken(modelNorm, " astra 6 0 ")
                    || modelNorm.EndsWith(" astra 6 ", StringComparison.Ordinal))
                    return OpenAiGpt60AstraRate;
                return OpenAiGpt6AstraRate;
            }

            if (HasToken(modelNorm, " sol "))
                return OpenAiGpt6SolRate;

            if (HasToken(modelNorm, " terra "))
                return OpenAiGpt6TerraRate;

            if (HasToken(modelNorm, " luna "))
                return OpenAiGpt6LunaRate;

            if (HasToken(modelNorm, " 5 4 "))
            {
                if (HasToken(modelNorm, " pro "))
                    return OpenAiGpt54ProRate;
                if (HasToken(modelNorm, " nano "))
                    return OpenAiGpt54NanoRate;
                if (HasToken(modelNorm, " mini "))
                    return OpenAiGpt54MiniRate;
                return OpenAiGpt54Rate;
            }

            if ((HasToken(modelNorm, " 5 3 ") || HasToken(modelNorm, " 5 2 "))
                && !HasToken(modelNorm, " mini ")
                && !HasToken(modelNorm, " nano "))
            {
                return OpenAiGpt52Rate;
            }

            if (HasToken(modelNorm, " gpt 5 ") || HasToken(modelNorm, " 5 1 "))
            {
                if (HasToken(modelNorm, " nano "))
                    return OpenAiGpt5NanoRate;
                if (HasToken(modelNorm, " mini "))
                    return OpenAiGpt5MiniRate;
                return OpenAiGpt5Rate;
            }

            if (HasToken(modelNorm, " gpt oss 120b ")
                || HasToken(modelNorm, " mini ")
                || HasToken(modelNorm, " nano "))
            {
                return OpenAiMiniRate;
            }

            return OpenAiDefaultRate;
        }

        if (HasAnyToken(modelNorm, providerNorm, " gemini ") && HasToken(modelNorm, " pro "))
            return GeminiProRate;

        if (HasToken(providerNorm, " pi "))
            return ZeroRate;

        return GeminiDefaultRate;
    }

    public const long GeminiContextWindowTokens = 1_000_000;
    public const long ClaudeContextWindowTokens = 200_000;
    public const long OpenAiContextWindowTokens = 400_000;
    public const long OpenAiLongContextWindowTokens = 1_050_000;

    public static long GetContextWindowTokens(string? modelDisplayName, string? providerName = null)
    {
        string modelNorm = NormalizeForMatch(modelDisplayName);
        string providerNorm = NormalizeForMatch(providerName);

        if (HasAnyToken(modelNorm, providerNorm, " claude ")
            || HasAnyToken(modelNorm, providerNorm, " anthropic "))
            return ClaudeContextWindowTokens;

        if (HasAnyToken(modelNorm, providerNorm, " gpt ")
            || HasAnyToken(modelNorm, providerNorm, " openai ")
            || HasAnyToken(modelNorm, providerNorm, " codex ")
            || HasAnyToken(modelNorm, providerNorm, " o1 ")
            || HasAnyToken(modelNorm, providerNorm, " o3 ")
            || HasAnyToken(modelNorm, providerNorm, " o4 ")
            || HasToken(modelNorm, " astra "))
        {
            if (HasToken(modelNorm, " astra ")
                || HasToken(modelNorm, " gpt 6 ")
                || HasToken(modelNorm, " sol ")
                || HasToken(modelNorm, " terra ")
                || HasToken(modelNorm, " luna ")
                || (HasToken(modelNorm, " 5 4 ") && !HasToken(modelNorm, " mini ") && !HasToken(modelNorm, " nano ")))
                return OpenAiLongContextWindowTokens;

            return OpenAiContextWindowTokens;
        }

        return GeminiContextWindowTokens;
    }

    private static double ComputeCostUsd(
        in ModelRate rate,
        long inputTokens,
        long thinkingTokens,
        long outputTokens,
        long cacheReadTokens,
        long cacheWriteTokens)
    {
        double cost =
            inputTokens * rate.InputPerMillion +
            (thinkingTokens + outputTokens) * rate.OutputPerMillion +
            cacheReadTokens * rate.CacheReadPerMillion +
            cacheWriteTokens * rate.CacheWritePerMillion;
        return cost / 1_000_000.0;
    }

    private static double ComputeCacheSavingsUsd(in ModelRate rate, long cacheReadTokens)
    {
        if (cacheReadTokens <= 0)
            return 0.0;

        double deltaPerMillion = Math.Max(0.0, rate.InputPerMillion - rate.CacheReadPerMillion);
        return cacheReadTokens * deltaPerMillion / 1_000_000.0;
    }

    public static double EstimateCostUsd(
        string? modelDisplayName,
        string? providerName,
        long inputTokens,
        long thinkingTokens,
        long outputTokens,
        long cacheReadTokens,
        long cacheWriteTokens = 0,
        long? timestampMs = null)
    {
        var rate = GetRate(modelDisplayName, providerName, timestampMs);
        return ComputeCostUsd(rate, inputTokens, thinkingTokens, outputTokens, cacheReadTokens, cacheWriteTokens);
    }

    public static double EstimateCacheSavingsUsd(
        string? modelDisplayName,
        string? providerName,
        long cacheReadTokens,
        long? timestampMs = null)
    {
        if (cacheReadTokens <= 0)
            return 0.0;

        var rate = GetRate(modelDisplayName, providerName, timestampMs);
        return ComputeCacheSavingsUsd(rate, cacheReadTokens);
    }

    public static (double CostUsd, double CacheSavingsUsd) EstimateCostAndSavingsUsd(
        string? modelDisplayName,
        string? providerName,
        long inputTokens,
        long thinkingTokens,
        long outputTokens,
        long cacheReadTokens,
        long cacheWriteTokens = 0,
        long? timestampMs = null)
    {
        var rate = GetRate(modelDisplayName, providerName, timestampMs);
        double cost = ComputeCostUsd(rate, inputTokens, thinkingTokens, outputTokens, cacheReadTokens, cacheWriteTokens);
        double savings = ComputeCacheSavingsUsd(rate, cacheReadTokens);
        return (cost, savings);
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
