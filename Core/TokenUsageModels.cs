using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CockpitOverlay.Core;

public enum TokenProviderKind
{
    Antigravity = 0,
    Codex = 1,
    Claude = 2,
    Pi = 3,
}

public enum TokenProviderAvailability
{
    Ready = 0,
    ComingSoon = 1,
    Unavailable = 2,
}

public sealed record TokenProviderCapabilities(
    bool SupportsCacheMetrics = true,
    bool SupportsThinkingTokens = true,
    bool SupportsSpeedMetrics = true,
    bool SupportsSubagentGrouping = true,
    bool SupportsSurfaces = true);

public sealed record TokenProviderDescriptor(
    TokenProviderKind Kind,
    string Id,
    string DisplayName,
    string AccentHex,
    TokenProviderAvailability Availability,
    string SummaryDescription,
    string ExpectedDataSourceHint,
    TokenProviderCapabilities Capabilities);

public enum SessionSurfaceKind
{
    VsCode = 0,
    Cli = 1,
    Subagent = 2,
    Swarm = 3,
    T3 = 4,
}

public enum SessionDataState
{
    SqliteExact = 0,
    EmptySession = 1,
    LegacyProtobuf = 2,
    MissingDatabase = 3,
}

public sealed record GenerationTurnBucket(
    long TimestampMs,
    string ModelKey,
    string ModelDisplayName,
    string ProviderName,
    int CallCount,
    long InputTokens,
    long ThinkingTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    long TtftMs = 0,
    long StreamDurationMs = 0,
    int TimedCallCount = 0,
    long TimedGeneratedTokens = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? RecordedCostUsd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? RecordedCacheSavingsUsd = null)
{
    [JsonIgnore]
    public long TotalCacheTokens => CacheReadTokens + CacheWriteTokens;
    [JsonIgnore]
    public long TotalTokens => InputTokens + ThinkingTokens + OutputTokens + CacheReadTokens + CacheWriteTokens;
}

public sealed record SessionUsageEntry(
    string ConversationId,
    string Title,
    string WorkspaceName,
    string WorkspacePath,
    SessionSurfaceKind Surface,
    bool IsCliBacking,
    SessionDataState DataState,
    string? AgentName,
    string? ParentConversationId,
    string? GroupId,
    int StepCount,
    long CreatedAtMs,
    long LastModifiedAtMs,
    IReadOnlyList<GenerationTurnBucket> Buckets,
    TokenProviderKind Provider = TokenProviderKind.Antigravity,
    string? SourceRootDir = null);

public sealed record TokenScanReport(
    string IdeDataDir,
    string CliDataDir,
    bool IdeDirExists,
    bool CliDirExists,
    int DbFilesChecked,
    int CacheHits,
    int CacheMisses,
    long DurationMs,
    DateTimeOffset SyncedAt,
    IReadOnlyList<SessionUsageEntry> Sessions,
    IReadOnlyList<string>? T3DataDirs = null,
    bool T3DirExists = false);
