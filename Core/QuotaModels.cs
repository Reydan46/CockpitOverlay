using System;
using System.Collections.Generic;

namespace CockpitOverlay.Core;

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    IncompatibleVersion,
    Unauthorized,
    Error,
}

public sealed record QuotaWindow(
    string Id,
    string Label,
    int Percentage,
    DateTimeOffset? ResetAt,
    bool IsExhausted);

public sealed record AccountQuotaState(
    string Id,
    string Email,
    string? Name,
    bool IsCurrent,
    bool Disabled,
    string? SubscriptionTier,
    string QuotaStatus,
    DateTimeOffset? UpdatedAt,
    bool IsStale,
    bool IsForbidden,
    QuotaWindow? FiveHour,
    QuotaWindow? Weekly,
    IReadOnlyList<QuotaWindow> ExtraWindows);

public sealed record OverlaySnapshot(
    ConnectionState State,
    string? ServerVersion,
    string? StatusMessage,
    DateTimeOffset? LastSyncedAt,
    AccountQuotaState? ActiveAccount,
    IReadOnlyList<AccountQuotaState> OtherAccounts);

public sealed record RawModelQuota(
    string Name,
    string? DisplayName,
    int Percentage,
    string? ResetTime,
    bool? SummaryExhausted);

public sealed record AccountDescriptor(
    string Id,
    string Email,
    string? Name,
    bool IsCurrent,
    bool Disabled,
    long LastUsed,
    string? SubscriptionTier);

public sealed record QuotaSnapshotPayload(
    string AccountId,
    string Status,
    DateTimeOffset? UpdatedAt,
    bool IsStale,
    bool IsForbidden,
    IReadOnlyList<RawModelQuota> Models);
