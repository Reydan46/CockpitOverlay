using System;
using System.Collections.Generic;
using System.Linq;

namespace CockpitOverlay.Core;

/// <summary>
/// Abstraction for a local token-usage provider (Antigravity now, Codex / Claude in future).
/// </summary>
public interface ITokenUsageProvider
{
    TokenProviderDescriptor Descriptor { get; }
    TokenScanReport Scan(bool forceRescan);
    void ReleaseMemoryCache();
}

/// <summary>
/// Antigravity provider backed by <see cref="TokenUsageScanner"/> across IDE, CLI and T3 ACP stores.
/// </summary>
public sealed class AntigravityTokenUsageProvider : ITokenUsageProvider
{
    private readonly TokenUsageScanner scanner;
    private readonly Func<string?> getCustomIdeDir;
    private readonly Func<string?> getCustomCliDir;
    private readonly Func<IReadOnlyList<string>?>? getCustomT3Dirs;

    public AntigravityTokenUsageProvider(
        TokenUsageScanner scanner,
        Func<string?> getCustomIdeDir,
        Func<string?> getCustomCliDir,
        Func<IReadOnlyList<string>?>? getCustomT3Dirs = null)
    {
        this.scanner = scanner;
        this.getCustomIdeDir = getCustomIdeDir;
        this.getCustomCliDir = getCustomCliDir;
        this.getCustomT3Dirs = getCustomT3Dirs;
    }

    public TokenProviderDescriptor Descriptor { get; } =
        TokenUsageProviderCatalog.GetDescriptor(TokenProviderKind.Antigravity);

    public TokenScanReport Scan(bool forceRescan) =>
        scanner.Scan(getCustomIdeDir(), getCustomCliDir(), forceRescan, getCustomT3Dirs?.Invoke());

    public void ReleaseMemoryCache() =>
        scanner.ReleaseMemoryCache();
}

/// <summary>
/// Placeholder provider descriptor for upcoming Codex and Claude Code token analytics.
/// </summary>
public sealed class PlannedTokenUsageProvider : ITokenUsageProvider
{
    public PlannedTokenUsageProvider(TokenProviderDescriptor descriptor)
    {
        Descriptor = descriptor;
    }

    public TokenProviderDescriptor Descriptor { get; }

    public TokenScanReport Scan(bool forceRescan) => new(
        IdeDataDir: string.Empty,
        CliDataDir: string.Empty,
        IdeDirExists: false,
        CliDirExists: false,
        DbFilesChecked: 0,
        CacheHits: 0,
        CacheMisses: 0,
        DurationMs: 0,
        SyncedAt: DateTimeOffset.Now,
        Sessions: Array.Empty<SessionUsageEntry>(),
        T3DataDirs: Array.Empty<string>(),
        T3DirExists: false);

    public void ReleaseMemoryCache()
    {
    }
}

public static class TokenUsageProviderCatalog
{
    private static readonly TokenProviderDescriptor AntigravityDescriptor = new(
        Kind: TokenProviderKind.Antigravity,
        Id: "antigravity",
        DisplayName: "Antigravity",
        AccentHex: "#6E8BFF",
        Availability: TokenProviderAvailability.Ready,
        SummaryDescription: "Локальные SQLite-базы VS Code / IDE, CLI (agy) и T3 Code (ACP)",
        ExpectedDataSourceHint: "~/.gemini/antigravity",
        Capabilities: new TokenProviderCapabilities(
            SupportsCacheMetrics: true,
            SupportsThinkingTokens: true,
            SupportsSpeedMetrics: true,
            SupportsSubagentGrouping: true,
            SupportsSurfaces: true));

    private static readonly TokenProviderDescriptor CodexDescriptor = new(
        Kind: TokenProviderKind.Codex,
        Id: "codex",
        DisplayName: "Codex",
        AccentHex: "#34D399",
        Availability: TokenProviderAvailability.ComingSoon,
        SummaryDescription: "Разбор локальных сессий Codex CLI и App Server (токены, кэш, стоимость, модели)",
        ExpectedDataSourceHint: "~/.codex/sessions",
        Capabilities: new TokenProviderCapabilities(
            SupportsCacheMetrics: true,
            SupportsThinkingTokens: true,
            SupportsSpeedMetrics: false,
            SupportsSubagentGrouping: true,
            SupportsSurfaces: true));

    private static readonly TokenProviderDescriptor ClaudeDescriptor = new(
        Kind: TokenProviderKind.Claude,
        Id: "claude",
        DisplayName: "Claude",
        AccentHex: "#E08B5A",
        Availability: TokenProviderAvailability.ComingSoon,
        SummaryDescription: "Разбор транскриптов Claude Code (input/output, cache read/write, сессии, стоимость)",
        ExpectedDataSourceHint: "~/.claude/projects",
        Capabilities: new TokenProviderCapabilities(
            SupportsCacheMetrics: true,
            SupportsThinkingTokens: true,
            SupportsSpeedMetrics: false,
            SupportsSubagentGrouping: true,
            SupportsSurfaces: true));

    public static TokenProviderDescriptor GetDescriptor(TokenProviderKind kind) => kind switch
    {
        TokenProviderKind.Codex => CodexDescriptor,
        TokenProviderKind.Claude => ClaudeDescriptor,
        _ => AntigravityDescriptor,
    };

    public static IReadOnlyList<ITokenUsageProvider> CreateDefaultProviders(
        TokenUsageScanner antigravityScanner,
        Func<string?> getCustomIdeDir,
        Func<string?> getCustomCliDir) =>
    [
        new AntigravityTokenUsageProvider(antigravityScanner, getCustomIdeDir, getCustomCliDir),
        new PlannedTokenUsageProvider(CodexDescriptor),
        new PlannedTokenUsageProvider(ClaudeDescriptor),
    ];

    public static int CountImplemented(IEnumerable<ITokenUsageProvider> providers) =>
        providers.Count(p => p.Descriptor.Availability == TokenProviderAvailability.Ready);
}
