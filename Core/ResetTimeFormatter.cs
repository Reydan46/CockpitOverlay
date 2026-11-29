using System;
using System.Globalization;

namespace CockpitOverlay.Core;

public static class ResetTimeFormatter
{
    public static DateTimeOffset? ParseResetTime(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        if (trimmed == "-")
            return null;

        if (DateTimeOffset.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
                out var rfc))
        {
            return rfc.ToUniversalTime();
        }

        if (DateTime.TryParseExact(
                trimmed,
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var naiveUtc))
        {
            return new DateTimeOffset(naiveUtc, TimeSpan.Zero);
        }

        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch) && epoch > 0)
        {
            return epoch > 10_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(epoch)
                : DateTimeOffset.FromUnixTimeSeconds(epoch);
        }

        return null;
    }

    public static string FormatCompact(DateTimeOffset? resetAt, DateTimeOffset now)
    {
        if (resetAt is null)
            return "—";

        var delta = resetAt.Value - now;
        if (delta <= TimeSpan.Zero)
            return "сброс";

        if (delta.TotalSeconds < 60)
            return "<1м";

        var totalMinutes = (int)Math.Ceiling(delta.TotalMinutes);
        var days = totalMinutes / (24 * 60);
        var hours = (totalMinutes % (24 * 60)) / 60;
        var minutes = totalMinutes % 60;

        if (days > 0)
            return hours > 0 ? $"{days}д{hours}ч" : $"{days}д";

        if (hours > 0)
            return minutes > 0 ? $"{hours}ч{minutes}м" : $"{hours}ч";

        return $"{Math.Max(1, minutes)}м";
    }

    public static string FormatLocalTimeTooltip(DateTimeOffset? resetAt)
    {
        if (resetAt is null)
            return "Время сброса неизвестно";

        var local = resetAt.Value.ToLocalTime();
        return $"Сброс: {local:dd.MM HH:mm}";
    }
}
