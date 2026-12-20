using System;
using System.Collections.Generic;

namespace TexasOperationalPortal.Contracts.ViewHistory;

public sealed record TrackApplicationViewRequest(
    string ServiceType,
    long EntityId,
    string? DocumentNumber = null,
    string? CustomerName = null,
    string? ProcessingStatus = null
);

public sealed record TrackApplicationViewResponse(
    bool Recorded,
    long? SummaryId,
    int VisitCount,
    DateTime? LastViewedAtUtc
);

public sealed record ViewHistorySummaryItemDto(
    long SummaryId,
    string ServiceType,
    long EntityId,
    string? DocumentNumber,
    string? CustomerName,
    string? LastProcessingStatus,
    long ViewerUserId,
    string ViewerName,
    string ViewerRole,
    int VisitCount,
    DateTime FirstViewedAtUtc,
    DateTime LastViewedAtUtc,
    int PortalCheckCount = 0,
    DateTime? LastPortalCheckedAtUtc = null,
    string? PassportNumber = null
);

public sealed record ViewHistoryEventItemDto(
    long Id,
    long SummaryId,
    string ServiceType,
    long EntityId,
    string? DocumentNumber,
    string? CustomerName,
    long ViewerUserId,
    string ViewerName,
    string ViewerRole,
    string? ProcessingStatusAtView,
    DateTime ViewedAtUtc,
    string EventType = "PageView",
    string? PassportNumber = null
);

public sealed record ViewHistoryViewerOptionDto(
    long UserId,
    string Name,
    string Role
);

public sealed record ViewHistoryMetricsDto(
    int TotalVisits,
    int UniqueApplicationsCount,
    int OperatorVisitsCount,
    int ReceptionistVisitsCount,
    int ActiveViewersCount
);

public sealed record ViewHistorySummaryListResponse(
    IReadOnlyList<ViewHistorySummaryItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    ViewHistoryMetricsDto Metrics,
    IReadOnlyList<ViewHistoryViewerOptionDto> Viewers
);

public sealed record ViewHistoryEventsListResponse(
    IReadOnlyList<ViewHistoryEventItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    ViewHistoryMetricsDto Metrics,
    IReadOnlyList<ViewHistoryViewerOptionDto> Viewers
);

public sealed record ViewHistoryDetailEventsResponse(
    ViewHistorySummaryItemDto Summary,
    IReadOnlyList<ViewHistoryEventItemDto> Events
);

public sealed record PortalCheckStatusDto(
    DateTime? LastCheckedAtUtc,
    string? LastCheckedByName,
    string? LastCheckedByRole,
    DateTime? NextCheckAvailableAtUtc,
    bool CanCheckNow
);

public sealed record RecordPortalCheckResult(
    bool Recorded,
    int StatusCode,
    long? SummaryId,
    int VisitCount,
    int PortalCheckCount,
    DateTime? LastCheckedAtUtc,
    DateTime? NextCheckAvailableAtUtc,
    string? Message = null
);
