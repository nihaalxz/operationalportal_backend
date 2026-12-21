using System;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Contracts.ViewHistory;

namespace TexasOperationalPortal.Application.Features.ViewHistory;

public sealed record ViewHistoryQueryFilter(
    string? ServiceType = null,
    string? Role = null,
    long? ViewerUserId = null,
    string? Search = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    string? Sort = "lastVisitedDesc",
    int Page = 1,
    int PageSize = 20,
    string? EventType = null
);

public interface IViewHistoryService
{
    Task<TrackApplicationViewResponse> TrackViewAsync(
        long userId,
        TrackApplicationViewRequest request,
        CancellationToken ct = default);

    Task<ViewHistorySummaryListResponse> GetSummaryListAsync(
        ViewHistoryQueryFilter filter,
        CancellationToken ct = default);

    Task<ViewHistoryEventsListResponse> GetTimelineEventsAsync(
        ViewHistoryQueryFilter filter,
        CancellationToken ct = default);

    Task<ViewHistoryDetailEventsResponse?> GetSummaryEventsAsync(
        long summaryId,
        CancellationToken ct = default);

    Task<PortalCheckStatusDto> GetLatestPortalCheckAsync(
        string serviceType,
        long entityId,
        CancellationToken ct = default);

    Task<RecordPortalCheckResult> RecordPortalCheckAsync(
        long userId,
        string serviceType,
        long entityId,
        string? documentNumber,
        string? customerName,
        string? processingStatus,
        bool bypassCooldown = false,
        CancellationToken ct = default);

    Task RecordActionAsync(
        long userId,
        string serviceType,
        long entityId,
        string eventType,
        string? documentNumber = null,
        string? customerName = null,
        string? processingStatus = null,
        CancellationToken ct = default);
}
