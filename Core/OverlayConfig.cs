using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace CockpitOverlay.Core;

/// <summary>
/// Persistent user settings stored in cockpit-overlay.json alongside the executable.
/// </summary>
public sealed class OverlayConfig
{
    public const int MinPollIntervalSeconds = 5;
    public const int MaxPollIntervalSeconds = 600;
    public const int DefaultPollIntervalSeconds = 30;
    public const double MinDashboardZoom = 0.75;
    public const double MaxDashboardZoom = 1.60;
    private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "CockpitOverlay";

    public bool WidgetEnabled { get; set; } = true;
    public int WidgetOffset { get; set; } = 0;
    public bool WidgetPinned { get; set; } = false;
    public bool ColorLevels { get; set; } = true;
    public bool ContextBar { get; set; } = true;
    public int PollIntervalSeconds { get; set; } = DefaultPollIntervalSeconds;
    public string? CockpitDataDir { get; set; } = null;
    public string SwitchPlatform { get; set; } = CockpitProtocol.AntigravityIdePlatform;
    public string? AntigravityDataDir { get; set; } = null;
    public string? AntigravityCliDataDir { get; set; } = null;
    public double DashboardZoom { get; set; } = 1.0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static OverlayConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            var created = new OverlayConfig();
            created.Save(path);
            return created;
        }

        try
        {
            var raw = File.ReadAllText(path);
            var cfg = JsonSerializer.Deserialize<OverlayConfig>(raw, JsonOptions) ?? new OverlayConfig();
            cfg.Normalize();
            return cfg;
        }
        catch
        {
            return new OverlayConfig();
        }
    }

    public void Normalize()
    {
        if (WidgetOffset < 0) WidgetOffset = 0;
        PollIntervalSeconds = Math.Clamp(PollIntervalSeconds, MinPollIntervalSeconds, MaxPollIntervalSeconds);
        if (double.IsNaN(DashboardZoom) || double.IsInfinity(DashboardZoom) || DashboardZoom <= 0)
            DashboardZoom = 1.0;
        DashboardZoom = Math.Round(Math.Clamp(DashboardZoom, MinDashboardZoom, MaxDashboardZoom), 2);
        CockpitDataDir = string.IsNullOrWhiteSpace(CockpitDataDir) ? null : CockpitDataDir.Trim();
        AntigravityDataDir = string.IsNullOrWhiteSpace(AntigravityDataDir) ? null : AntigravityDataDir.Trim();
        AntigravityCliDataDir = string.IsNullOrWhiteSpace(AntigravityCliDataDir) ? null : AntigravityCliDataDir.Trim();
        SwitchPlatform = string.IsNullOrWhiteSpace(SwitchPlatform)
            ? CockpitProtocol.AntigravityIdePlatform
            : SwitchPlatform.Trim();
    }

    public void Save(string path)
    {
        Normalize();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public static bool IsAutostartEnabled(string? executablePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath, writable: false);
            var value = key?.GetValue(StartupValueName) as string;
            return MatchesAutostartValue(value, executablePath ?? Environment.ProcessPath);
        }
        catch
        {
            return false;
        }
    }

    public static bool MatchesAutostartValue(string? registryValue, string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(registryValue) || string.IsNullOrWhiteSpace(executablePath))
            return false;

        var trimmed = registryValue.Trim();
        string registeredExe;
        if (trimmed.StartsWith('"'))
        {
            var endQuote = trimmed.IndexOf('"', 1);
            if (endQuote <= 1) return false;
            registeredExe = trimmed[1..endQuote];
        }
        else
        {
            registeredExe = trimmed;
        }

        try
        {
            var left = Path.GetFullPath(registeredExe);
            var right = Path.GetFullPath(executablePath.Trim());
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetAutostart(bool enabled, string? executablePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(StartupRegistryPath);
            if (key is null) return false;

            if (!enabled)
            {
                key.DeleteValue(StartupValueName, throwOnMissingValue: false);
                return true;
            }

            var exe = executablePath ?? Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return false;

            key.SetValue(StartupValueName, $"\"{exe}\"");
            return true;
        }
        catch
        {
            return false;
        }
    }
}
