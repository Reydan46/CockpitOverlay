using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CockpitOverlay.Core;

public sealed record ServerStatus(
    [property: JsonPropertyName("ws_port")] int WsPort,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("pid")] int Pid,
    [property: JsonPropertyName("started_at")] long StartedAt,
    [property: JsonPropertyName("auth_token")] string? AuthToken,
    [property: JsonPropertyName("automation_version")] int AutomationVersion)
{
    public const int DefaultWsPort = 19528;
    public int EffectivePort => WsPort > 0 ? WsPort : DefaultWsPort;
}

public sealed record DiscoveredServer(string ServerJsonPath, ServerStatus Status);

/// <summary>
/// Resolves Cockpit Tools' server.json path and connection metadata following cockpit-core data_paths.rs.
/// </summary>
public static class ServerDiscovery
{
    public const string DataDirEnvVar = "COCKPIT_TOOLS_DATA_DIR";
    private const string DataRootPrefFile = ".cockpit_tools-data-root.json";
    private const string PrimaryDataDir = ".cockpit_tools";
    private const string LegacyDataDir = ".antigravity_cockpit";
    private const string ServerJsonFile = "server.json";
    public const string QuotaHistoryDbFile = "platform-quota-history-v1.sqlite";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static string? ResolveDataDirectory(string? overrideDataDir = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var envDir = Environment.GetEnvironmentVariable(DataDirEnvVar);
        return ResolveDataDirectory(home, envDir, overrideDataDir);
    }

    public static string? ResolveDataDirectory(string? homeDir, string? envDataDir, string? overrideDataDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDataDir))
            return overrideDataDir.Trim();

        if (!string.IsNullOrWhiteSpace(envDataDir))
            return envDataDir.Trim();

        if (string.IsNullOrWhiteSpace(homeDir))
            return null;

        var prefPath = Path.Combine(homeDir, DataRootPrefFile);
        var customRoot = TryReadPreferencePath(prefPath);
        if (!string.IsNullOrWhiteSpace(customRoot) && Directory.Exists(customRoot))
            return customRoot;

        var primaryDir = Path.Combine(homeDir, PrimaryDataDir);
        var legacyDir = Path.Combine(homeDir, LegacyDataDir);

        var primaryHistory = Path.Combine(primaryDir, QuotaHistoryDbFile);
        var legacyHistory = Path.Combine(legacyDir, QuotaHistoryDbFile);
        bool hasPrimaryHistory = File.Exists(primaryHistory);
        bool hasLegacyHistory = File.Exists(legacyHistory);

        if (hasPrimaryHistory && hasLegacyHistory)
        {
            return GetEffectiveDbLastWriteUtc(primaryHistory) >= GetEffectiveDbLastWriteUtc(legacyHistory)
                ? primaryDir
                : legacyDir;
        }
        if (hasPrimaryHistory)
            return primaryDir;
        if (hasLegacyHistory)
            return legacyDir;

        var discovered = Discover(homeDir, envDataDir: null, overrideDataDir: null);
        if (discovered is not null)
            return Path.GetDirectoryName(discovered.ServerJsonPath);

        if (Directory.Exists(primaryDir))
            return primaryDir;
        if (Directory.Exists(legacyDir))
            return legacyDir;

        return null;
    }

    private static DateTime GetEffectiveDbLastWriteUtc(string dbPath)
    {
        DateTime best = DateTime.MinValue;
        try
        {
            var fi = new FileInfo(dbPath);
            if (fi.Exists)
                best = fi.LastWriteTimeUtc;
        }
        catch { }

        try
        {
            var wal = new FileInfo(dbPath + "-wal");
            if (wal.Exists && wal.LastWriteTimeUtc > best)
                best = wal.LastWriteTimeUtc;
        }
        catch { }

        return best;
    }

    public static DiscoveredServer? Discover(string? overrideDataDir = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var envDir = Environment.GetEnvironmentVariable(DataDirEnvVar);
        return Discover(home, envDir, overrideDataDir);
    }

    public static DiscoveredServer? Discover(string? homeDir, string? envDataDir, string? overrideDataDir)
    {
        foreach (var dir in CandidateDirectories(homeDir, envDataDir, overrideDataDir))
        {
            var path = Path.Combine(dir, ServerJsonFile);
            var status = TryReadServerStatus(path);
            if (status is not null)
                return new DiscoveredServer(path, status);
        }

        // Default auto-discovery checks both .cockpit_tools and legacy .antigravity_cockpit
        // and picks the most recently started instance if both exist.
        if (!string.IsNullOrWhiteSpace(homeDir))
        {
            var candidates = new[]
            {
                Path.Combine(homeDir, PrimaryDataDir, ServerJsonFile),
                Path.Combine(homeDir, LegacyDataDir, ServerJsonFile),
            };

            var found = new List<(DiscoveredServer Server, DateTime LastWriteUtc)>();
            foreach (var path in candidates)
            {
                var status = TryReadServerStatus(path);
                if (status is null) continue;

                DateTime mtime;
                try { mtime = File.GetLastWriteTimeUtc(path); }
                catch { mtime = DateTime.MinValue; }

                found.Add((new DiscoveredServer(path, status), mtime));
            }

            if (found.Count > 0)
            {
                return found
                    .OrderByDescending(x => x.Server.Status.StartedAt)
                    .ThenByDescending(x => x.LastWriteUtc)
                    .First()
                    .Server;
            }
        }

        return null;
    }

    private static IEnumerable<string> CandidateDirectories(string? homeDir, string? envDataDir, string? overrideDataDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDataDir))
        {
            yield return overrideDataDir.Trim();
            yield break;
        }

        if (!string.IsNullOrWhiteSpace(envDataDir))
        {
            yield return envDataDir.Trim();
            yield break;
        }

        if (!string.IsNullOrWhiteSpace(homeDir))
        {
            var prefPath = Path.Combine(homeDir, DataRootPrefFile);
            var customRoot = TryReadPreferencePath(prefPath);
            if (!string.IsNullOrWhiteSpace(customRoot))
                yield return customRoot;
        }
    }

    private static string? TryReadPreferencePath(string prefPath)
    {
        try
        {
            if (!File.Exists(prefPath)) return null;
            var content = File.ReadAllText(prefPath);
            var parsed = JsonSerializer.Deserialize<string?>(content, JsonOptions);
            if (string.IsNullOrWhiteSpace(parsed)) return null;
            return Path.IsPathRooted(parsed) ? parsed : null;
        }
        catch
        {
            return null;
        }
    }

    public static ServerStatus? TryReadServerStatus(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<ServerStatus>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }
}
