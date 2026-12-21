using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Contracts.ViewHistory;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Application.Features.ViewHistory;

public sealed class ViewHistoryService : IViewHistoryService
{
    private static readonly TimeSpan DuplicateVisitCooldown = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan PortalCheckCooldown = TimeSpan.FromHours(2);
    private readonly IOperationalDbContext _db;
    private readonly ISalesOperationsClient? _salesClient;

    public ViewHistoryService(IOperationalDbContext db, ISalesOperationsClient? salesClient = null)
    {
        _db = db;
        _salesClient = salesClient;
    }

    public async Task<TrackApplicationViewResponse> TrackViewAsync(
        long userId,
        TrackApplicationViewRequest request,
        CancellationToken ct = default)
    {
        if (userId <= 0 || request.EntityId <= 0)
        {
            return new TrackApplicationViewResponse(false, null, 0, null);
        }

        var canonicalService = NormalizeServiceType(request.ServiceType);
        if (canonicalService is null)
        {
            throw new ArgumentException("Valid serviceType (Visa, VFS, Holiday) is required.");
        }

        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user == null)
        {
            return new TrackApplicationViewResponse(false, null, 0, null);
        }

        // Skip Admin self-views so view history tracks Operator & Receptionist visits accurately.
        if (user.UserType == UserType.Admin)
        {
            return new TrackApplicationViewResponse(false, null, 0, null);
        }

        var now = DateTime.UtcNow;
        var viewerRole = user.UserType.ToString();
        var viewerName = string.IsNullOrWhiteSpace(user.Name) ? user.Email : user.Name.Trim();
        var cleanDoc = TrimOrNull(request.DocumentNumber, 100);
        var cleanCustomer = TrimOrNull(request.CustomerName, 200);
        var cleanStatus = TrimOrNull(request.ProcessingStatus, 60);

        var summary = await _db.ApplicationViewSummaries
            .FirstOrDefaultAsync(s =>
                s.ServiceType == canonicalService &&
                s.EntityId == request.EntityId &&
                s.ViewerUserId == userId, ct);

        if (summary != null)
        {
            // Keep metadata fresh even within cooldown
            if (cleanDoc != null) summary.DocumentNumber = cleanDoc;
            if (cleanCustomer != null) summary.CustomerName = cleanCustomer;
            if (cleanStatus != null) summary.LastProcessingStatus = cleanStatus;
            summary.ViewerName = viewerName;
            summary.ViewerRole = viewerRole;

            var lastUtc = DateTime.SpecifyKind(summary.LastViewedAtUtc, DateTimeKind.Utc);
            if (now - lastUtc < DuplicateVisitCooldown)
            {
                await _db.SaveChangesAsync(ct);
                return new TrackApplicationViewResponse(false, summary.Id, summary.VisitCount, lastUtc);
            }

            summary.VisitCount += 1;
            summary.LastViewedAtUtc = now;

            _db.ApplicationViewEvents.Add(new ApplicationViewEvent
            {
                SummaryId = summary.Id,
                ServiceType = canonicalService,
                EntityId = request.EntityId,
                ViewerUserId = userId,
                ViewerName = viewerName,
                ViewerRole = viewerRole,
                DocumentNumber = summary.DocumentNumber,
                CustomerName = summary.CustomerName,
                ProcessingStatusAtView = cleanStatus ?? summary.LastProcessingStatus,
                EventType = "PageView",
                ViewedAtUtc = now
            });

            await _db.SaveChangesAsync(ct);
            return new TrackApplicationViewResponse(true, summary.Id, summary.VisitCount, now);
        }

        summary = new ApplicationViewSummary
        {
            ServiceType = canonicalService,
            EntityId = request.EntityId,
            DocumentNumber = cleanDoc,
            CustomerName = cleanCustomer,
            LastProcessingStatus = cleanStatus,
            ViewerUserId = userId,
            ViewerName = viewerName,
            ViewerRole = viewerRole,
            VisitCount = 1,
            FirstViewedAtUtc = now,
            LastViewedAtUtc = now
        };

        var ev = new ApplicationViewEvent
        {
            Summary = summary,
            ServiceType = canonicalService,
            EntityId = request.EntityId,
            ViewerUserId = userId,
            ViewerName = viewerName,
            ViewerRole = viewerRole,
            DocumentNumber = cleanDoc,
            CustomerName = cleanCustomer,
            ProcessingStatusAtView = cleanStatus,
            EventType = "PageView",
            ViewedAtUtc = now
        };

        _db.ApplicationViewSummaries.Add(summary);
        _db.ApplicationViewEvents.Add(ev);
        await _db.SaveChangesAsync(ct);

        return new TrackApplicationViewResponse(true, summary.Id, summary.VisitCount, now);
    }

    public async Task<ViewHistorySummaryListResponse> GetSummaryListAsync(
        ViewHistoryQueryFilter filter,
        CancellationToken ct = default)
    {
        var passportVisaIds = await ResolveMatchingPassportVisaIdsAsync(filter, ct);
        var baseQuery = ApplySummaryFilters(_db.ApplicationViewSummaries.AsNoTracking(), filter, passportVisaIds);

        var totalCount = await baseQuery.CountAsync(ct);
        var metrics = await ComputeSummaryMetricsAsync(baseQuery, ct);
        var viewers = await LoadViewerOptionsAsync(ct);

        var sortedQuery = (filter.Sort ?? "lastVisitedDesc").Trim().ToLowerInvariant() switch
        {
            "visitsdesc" or "visits_desc" or "mostvisited" or "most_visited" => baseQuery
                .OrderByDescending(s => s.VisitCount)
                .ThenByDescending(s => s.LastViewedAtUtc),
            "firstvisiteddesc" or "first_visited_desc" => baseQuery
                .OrderByDescending(s => s.FirstViewedAtUtc),
            _ => baseQuery
                .OrderByDescending(s => s.LastViewedAtUtc)
                .ThenByDescending(s => s.Id)
        };

        var items = await sortedQuery
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(ct);

        var liveMeta = await ResolveLiveMetadataAsync(
            items.Select(s => (s.ServiceType, s.EntityId)),
            ct);

        return new ViewHistorySummaryListResponse(
            Items: items.Select(s =>
            {
                var meta = ResolveMetaForItem(s.ServiceType, s.EntityId, liveMeta);
                return MapSummaryDto(s, meta.ProcessingStatus, meta.PassportNumber);
            }).ToList(),
            TotalCount: totalCount,
            Page: filter.Page,
            PageSize: filter.PageSize,
            Metrics: metrics,
            Viewers: viewers
        );
    }

    public async Task<ViewHistoryEventsListResponse> GetTimelineEventsAsync(
        ViewHistoryQueryFilter filter,
        CancellationToken ct = default)
    {
        var passportVisaIds = await ResolveMatchingPassportVisaIdsAsync(filter, ct);
        var summaryQuery = ApplySummaryFilters(_db.ApplicationViewSummaries.AsNoTracking(), filter, passportVisaIds);
        var metrics = await ComputeSummaryMetricsAsync(summaryQuery, ct);
        var viewers = await LoadViewerOptionsAsync(ct);

        var eventQuery = _db.ApplicationViewEvents.AsNoTracking();

        var canonicalService = NormalizeServiceType(filter.ServiceType);
        if (canonicalService != null)
        {
            eventQuery = eventQuery.Where(e => e.ServiceType == canonicalService);
        }

        var normalizedRole = NormalizeRoleFilter(filter.Role);
        if (normalizedRole != null)
        {
            eventQuery = eventQuery.Where(e => e.ViewerRole == normalizedRole);
        }

        var normalizedEventType = NormalizeEventTypeFilter(filter.EventType);
        if (normalizedEventType != null)
        {
            if (normalizedEventType == "PageView")
            {
                eventQuery = eventQuery.Where(e => string.IsNullOrEmpty(e.EventType) || e.EventType == "PageView");
            }
            else
            {
                eventQuery = eventQuery.Where(e => e.EventType == normalizedEventType);
            }
        }

        if (filter.ViewerUserId.HasValue && filter.ViewerUserId.Value > 0)
        {
            eventQuery = eventQuery.Where(e => e.ViewerUserId == filter.ViewerUserId.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim().ToLowerInvariant();
            eventQuery = eventQuery.Where(e =>
                (e.DocumentNumber != null && e.DocumentNumber.ToLower().Contains(term)) ||
                (e.CustomerName != null && e.CustomerName.ToLower().Contains(term)) ||
                e.ViewerName.ToLower().Contains(term) ||
                e.EntityId.ToString().Contains(term) ||
                (passportVisaIds.Count > 0 && e.ServiceType == "Visa" && passportVisaIds.Contains(e.EntityId)));
        }

        var (fromUtc, toUtcExclusive) = ResolveBahrainUtcBounds(filter.FromDate, filter.ToDate);
        if (fromUtc.HasValue)
        {
            eventQuery = eventQuery.Where(e => e.ViewedAtUtc >= fromUtc.Value);
        }
        if (toUtcExclusive.HasValue)
        {
            eventQuery = eventQuery.Where(e => e.ViewedAtUtc < toUtcExclusive.Value);
        }

        var totalCount = await eventQuery.CountAsync(ct);
        var items = await eventQuery
            .OrderByDescending(e => e.ViewedAtUtc)
            .ThenByDescending(e => e.Id)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(ct);

        var liveMeta = await ResolveLiveMetadataAsync(
            items.Select(e => (e.ServiceType, e.EntityId)),
            ct);

        return new ViewHistoryEventsListResponse(
            Items: items.Select(e =>
            {
                var meta = ResolveMetaForItem(e.ServiceType, e.EntityId, liveMeta);
                return MapEventDto(e, meta.PassportNumber);
            }).ToList(),
            TotalCount: totalCount,
            Page: filter.Page,
            PageSize: filter.PageSize,
            Metrics: metrics,
            Viewers: viewers
        );
    }

    public async Task<ViewHistoryDetailEventsResponse?> GetSummaryEventsAsync(
        long summaryId,
        CancellationToken ct = default)
    {
        var summary = await _db.ApplicationViewSummaries
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == summaryId, ct);

        if (summary == null) return null;

        var events = await _db.ApplicationViewEvents
            .AsNoTracking()
            .Where(e => e.SummaryId == summaryId)
            .OrderByDescending(e => e.ViewedAtUtc)
            .ThenByDescending(e => e.Id)
            .ToListAsync(ct);

        var liveMeta = await ResolveLiveMetadataAsync(
            new[] { (summary.ServiceType, summary.EntityId) },
            ct);
        var summaryMeta = ResolveMetaForItem(summary.ServiceType, summary.EntityId, liveMeta);

        return new ViewHistoryDetailEventsResponse(
            Summary: MapSummaryDto(summary, summaryMeta.ProcessingStatus, summaryMeta.PassportNumber),
            Events: events.Select(e => MapEventDto(e, summaryMeta.PassportNumber)).ToList()
        );
    }

    public async Task<PortalCheckStatusDto> GetLatestPortalCheckAsync(
        string serviceType,
        long entityId,
        CancellationToken ct = default)
    {
        var canonicalService = NormalizeServiceType(serviceType);
        if (canonicalService is null || entityId <= 0)
        {
            return new PortalCheckStatusDto(null, null, null, null, true);
        }

        var latest = await _db.ApplicationViewSummaries
            .AsNoTracking()
            .Where(s => s.ServiceType == canonicalService &&
                        s.EntityId == entityId &&
                        s.LastPortalCheckedAtUtc != null)
            .OrderByDescending(s => s.LastPortalCheckedAtUtc)
            .Select(s => new { s.LastPortalCheckedAtUtc, s.ViewerName, s.ViewerRole })
            .FirstOrDefaultAsync(ct);

        if (latest?.LastPortalCheckedAtUtc == null)
        {
            return new PortalCheckStatusDto(null, null, null, null, true);
        }

        var lastUtc = DateTime.SpecifyKind(latest.LastPortalCheckedAtUtc.Value, DateTimeKind.Utc);
        var nextUtc = lastUtc.Add(PortalCheckCooldown);
        var canCheckNow = DateTime.UtcNow >= nextUtc;

        return new PortalCheckStatusDto(
            LastCheckedAtUtc: lastUtc,
            LastCheckedByName: latest.ViewerName,
            LastCheckedByRole: latest.ViewerRole,
            NextCheckAvailableAtUtc: nextUtc,
            CanCheckNow: canCheckNow
        );
    }

    public async Task<RecordPortalCheckResult> RecordPortalCheckAsync(
        long userId,
        string serviceType,
        long entityId,
        string? documentNumber,
        string? customerName,
        string? processingStatus,
        bool bypassCooldown = false,
        CancellationToken ct = default)
    {
        if (userId <= 0 || entityId <= 0)
        {
            return new RecordPortalCheckResult(false, 400, null, 0, 0, null, null, "Invalid user or application ID.");
        }

        var canonicalService = NormalizeServiceType(serviceType);
        if (canonicalService is null)
        {
            return new RecordPortalCheckResult(false, 400, null, 0, 0, null, null, "Valid serviceType (Visa, VFS, Holiday) is required.");
        }

        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user == null)
        {
            return new RecordPortalCheckResult(false, 401, null, 0, 0, null, null, "User not found.");
        }

        var now = DateTime.UtcNow;

        if (!bypassCooldown)
        {
            var latestAppCheck = await _db.ApplicationViewSummaries
                .AsNoTracking()
                .Where(s => s.ServiceType == canonicalService &&
                            s.EntityId == entityId &&
                            s.LastPortalCheckedAtUtc != null)
                .OrderByDescending(s => s.LastPortalCheckedAtUtc)
                .Select(s => new { s.LastPortalCheckedAtUtc, s.ViewerName })
                .FirstOrDefaultAsync(ct);

            if (latestAppCheck?.LastPortalCheckedAtUtc != null)
            {
                var lastCheckUtc = DateTime.SpecifyKind(latestAppCheck.LastPortalCheckedAtUtc.Value, DateTimeKind.Utc);
                var nextAvailableUtc = lastCheckUtc.Add(PortalCheckCooldown);
                if (now < nextAvailableUtc)
                {
                    return new RecordPortalCheckResult(
                        false,
                        429,
                        null,
                        0,
                        0,
                        lastCheckUtc,
                        nextAvailableUtc,
                        $"Govt Portal Processing was already checked by {latestAppCheck.ViewerName}. Next check available in 2 hours.");
                }
            }
        }

        var (summary, _) = await UpsertActionEventAsync(
            user,
            canonicalService,
            entityId,
            "PortalCheck",
            documentNumber,
            customerName,
            TrimOrNull(processingStatus, 60) ?? "Govt Portal Processing",
            isPortalCheck: true,
            now,
            ct);

        return new RecordPortalCheckResult(
            true,
            200,
            summary.Id,
            summary.VisitCount,
            summary.PortalCheckCount,
            now,
            now.Add(PortalCheckCooldown));
    }

    public async Task RecordActionAsync(
        long userId,
        string serviceType,
        long entityId,
        string eventType,
        string? documentNumber = null,
        string? customerName = null,
        string? processingStatus = null,
        CancellationToken ct = default)
    {
        if (userId <= 0 || entityId <= 0 || string.IsNullOrWhiteSpace(eventType))
        {
            return;
        }

        var canonicalService = NormalizeServiceType(serviceType);
        if (canonicalService is null)
        {
            return;
        }

        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user == null)
        {
            return;
        }

        var canonicalEventType = NormalizeEventTypeFilter(eventType) ?? TrimOrNull(eventType, 50) ?? "Action";
        await UpsertActionEventAsync(
            user,
            canonicalService,
            entityId,
            canonicalEventType,
            documentNumber,
            customerName,
            TrimOrNull(processingStatus, 60),
            isPortalCheck: false,
            DateTime.UtcNow,
            ct);
    }

    private async Task<(ApplicationViewSummary Summary, ApplicationViewEvent Event)> UpsertActionEventAsync(
        OperationalUser user,
        string canonicalService,
        long entityId,
        string eventType,
        string? documentNumber,
        string? customerName,
        string? cleanStatus,
        bool isPortalCheck,
        DateTime now,
        CancellationToken ct)
    {
        var viewerRole = user.UserType.ToString();
        var viewerName = string.IsNullOrWhiteSpace(user.Name) ? user.Email : user.Name.Trim();
        var cleanDoc = TrimOrNull(documentNumber, 100);
        var cleanCustomer = TrimOrNull(customerName, 200);

        if (cleanDoc == null || cleanCustomer == null)
        {
            var fallbackMeta = await _db.ApplicationViewSummaries
                .AsNoTracking()
                .Where(s => s.ServiceType == canonicalService && s.EntityId == entityId)
                .OrderByDescending(s => s.LastViewedAtUtc)
                .Select(s => new { s.DocumentNumber, s.CustomerName })
                .FirstOrDefaultAsync(ct);

            cleanDoc ??= fallbackMeta?.DocumentNumber;
            cleanCustomer ??= fallbackMeta?.CustomerName;
        }

        var summary = await _db.ApplicationViewSummaries
            .FirstOrDefaultAsync(s =>
                s.ServiceType == canonicalService &&
                s.EntityId == entityId &&
                s.ViewerUserId == user.Id, ct);

        ApplicationViewEvent ev;
        if (summary != null)
        {
            if (cleanDoc != null) summary.DocumentNumber = cleanDoc;
            if (cleanCustomer != null) summary.CustomerName = cleanCustomer;
            if (cleanStatus != null) summary.LastProcessingStatus = cleanStatus;
            summary.ViewerName = viewerName;
            summary.ViewerRole = viewerRole;
            summary.VisitCount += 1;
            summary.LastViewedAtUtc = now;

            if (isPortalCheck)
            {
                summary.PortalCheckCount += 1;
                summary.LastPortalCheckedAtUtc = now;
            }

            ev = new ApplicationViewEvent
            {
                SummaryId = summary.Id,
                ServiceType = canonicalService,
                EntityId = entityId,
                ViewerUserId = user.Id,
                ViewerName = viewerName,
                ViewerRole = viewerRole,
                DocumentNumber = summary.DocumentNumber,
                CustomerName = summary.CustomerName,
                ProcessingStatusAtView = cleanStatus ?? summary.LastProcessingStatus,
                EventType = eventType,
                ViewedAtUtc = now
            };
        }
        else
        {
            summary = new ApplicationViewSummary
            {
                ServiceType = canonicalService,
                EntityId = entityId,
                DocumentNumber = cleanDoc,
                CustomerName = cleanCustomer,
                LastProcessingStatus = cleanStatus,
                ViewerUserId = user.Id,
                ViewerName = viewerName,
                ViewerRole = viewerRole,
                VisitCount = 1,
                PortalCheckCount = isPortalCheck ? 1 : 0,
                FirstViewedAtUtc = now,
                LastViewedAtUtc = now,
                LastPortalCheckedAtUtc = isPortalCheck ? now : null
            };

            ev = new ApplicationViewEvent
            {
                Summary = summary,
                ServiceType = canonicalService,
                EntityId = entityId,
                ViewerUserId = user.Id,
                ViewerName = viewerName,
                ViewerRole = viewerRole,
                DocumentNumber = cleanDoc,
                CustomerName = cleanCustomer,
                ProcessingStatusAtView = cleanStatus,
                EventType = eventType,
                ViewedAtUtc = now
            };

            _db.ApplicationViewSummaries.Add(summary);
        }

        _db.ApplicationViewEvents.Add(ev);
        await _db.SaveChangesAsync(ct);

        return (summary, ev);
    }

    private async Task<IReadOnlyCollection<long>> ResolveMatchingPassportVisaIdsAsync(
        ViewHistoryQueryFilter filter,
        CancellationToken ct)
    {
        if (_salesClient == null || string.IsNullOrWhiteSpace(filter.Search))
        {
            return Array.Empty<long>();
        }

        var canonicalService = NormalizeServiceType(filter.ServiceType);
        if (canonicalService != null && canonicalService != "Visa")
        {
            return Array.Empty<long>();
        }

        try
        {
            var ids = await _salesClient.SearchVisaIdsByPassportAsync(filter.Search.Trim(), ct);
            return ids.Count > 0 ? ids.ToHashSet() : Array.Empty<long>();
        }
        catch
        {
            return Array.Empty<long>();
        }
    }

    private static IQueryable<ApplicationViewSummary> ApplySummaryFilters(
        IQueryable<ApplicationViewSummary> query,
        ViewHistoryQueryFilter filter,
        IReadOnlyCollection<long>? passportVisaIds = null)
    {
        var canonicalService = NormalizeServiceType(filter.ServiceType);
        if (canonicalService != null)
        {
            query = query.Where(s => s.ServiceType == canonicalService);
        }

        var normalizedRole = NormalizeRoleFilter(filter.Role);
        if (normalizedRole != null)
        {
            query = query.Where(s => s.ViewerRole == normalizedRole);
        }

        if (filter.ViewerUserId.HasValue && filter.ViewerUserId.Value > 0)
        {
            query = query.Where(s => s.ViewerUserId == filter.ViewerUserId.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim().ToLowerInvariant();
            var hasPassportMatches = passportVisaIds is { Count: > 0 };
            query = query.Where(s =>
                (s.DocumentNumber != null && s.DocumentNumber.ToLower().Contains(term)) ||
                (s.CustomerName != null && s.CustomerName.ToLower().Contains(term)) ||
                s.ViewerName.ToLower().Contains(term) ||
                s.EntityId.ToString().Contains(term) ||
                (hasPassportMatches && s.ServiceType == "Visa" && passportVisaIds!.Contains(s.EntityId)));
        }

        var (fromUtc, toUtcExclusive) = ResolveBahrainUtcBounds(filter.FromDate, filter.ToDate);
        if (fromUtc.HasValue)
        {
            query = query.Where(s => s.LastViewedAtUtc >= fromUtc.Value);
        }
        if (toUtcExclusive.HasValue)
        {
            query = query.Where(s => s.LastViewedAtUtc < toUtcExclusive.Value);
        }

        return query;
    }

    private static async Task<ViewHistoryMetricsDto> ComputeSummaryMetricsAsync(
        IQueryable<ApplicationViewSummary> filteredSummaries,
        CancellationToken ct)
    {
        var rows = await filteredSummaries
            .Select(s => new { s.ServiceType, s.EntityId, s.ViewerUserId, s.ViewerRole, s.VisitCount })
            .ToListAsync(ct);

        var totalVisits = rows.Sum(r => r.VisitCount);
        var uniqueApps = rows.Select(r => (r.ServiceType, r.EntityId)).Distinct().Count();
        var operatorVisits = rows
            .Where(r => string.Equals(r.ViewerRole, "Operations", StringComparison.OrdinalIgnoreCase))
            .Sum(r => r.VisitCount);
        var receptionistVisits = rows
            .Where(r => string.Equals(r.ViewerRole, "Receptionist", StringComparison.OrdinalIgnoreCase))
            .Sum(r => r.VisitCount);
        var activeViewers = rows.Select(r => r.ViewerUserId).Distinct().Count();

        return new ViewHistoryMetricsDto(
            TotalVisits: totalVisits,
            UniqueApplicationsCount: uniqueApps,
            OperatorVisitsCount: operatorVisits,
            ReceptionistVisitsCount: receptionistVisits,
            ActiveViewersCount: activeViewers
        );
    }

    private async Task<IReadOnlyList<ViewHistoryViewerOptionDto>> LoadViewerOptionsAsync(CancellationToken ct)
    {
        var viewers = await _db.ApplicationViewSummaries
            .AsNoTracking()
            .Select(s => new { s.ViewerUserId, s.ViewerName, s.ViewerRole })
            .Distinct()
            .OrderBy(v => v.ViewerName)
            .ToListAsync(ct);

        return viewers
            .Select(v => new ViewHistoryViewerOptionDto(v.ViewerUserId, v.ViewerName, v.ViewerRole))
            .ToList();
    }

    private static (DateTime? FromUtc, DateTime? ToUtcExclusive) ResolveBahrainUtcBounds(
        DateTime? fromDate,
        DateTime? toDate)
    {
        // Bahrain (AST) is fixed UTC+3 without DST.
        DateTime? fromUtc = fromDate.HasValue
            ? DateTime.SpecifyKind(fromDate.Value.Date.AddHours(-3), DateTimeKind.Utc)
            : null;
        DateTime? toUtcExclusive = toDate.HasValue
            ? DateTime.SpecifyKind(toDate.Value.Date.AddDays(1).AddHours(-3), DateTimeKind.Utc)
            : null;
        return (fromUtc, toUtcExclusive);
    }

    private static string? NormalizeServiceType(string? serviceType)
    {
        if (string.IsNullOrWhiteSpace(serviceType) ||
            string.Equals(serviceType, "All", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return serviceType.Trim().ToLowerInvariant() switch
        {
            "visa" or "visas" or "visa_application" => "Visa",
            "vfs" or "vfs_appointment" or "vfs_appointments" => "VFS",
            "holiday" or "holidays" or "holiday_package" or "holiday_packages" => "Holiday",
            _ => null
        };
    }

    private static string? NormalizeRoleFilter(string? role)
    {
        if (string.IsNullOrWhiteSpace(role) ||
            string.Equals(role, "All", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return role.Trim().ToLowerInvariant() switch
        {
            "operator" or "operations" => "Operations",
            "receptionist" => "Receptionist",
            "accounts" => "Accounts",
            "admin" => "Admin",
            _ => role.Trim()
        };
    }

    private static string? NormalizeEventTypeFilter(string? eventType)
    {
        if (string.IsNullOrWhiteSpace(eventType) ||
            string.Equals(eventType, "All", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return eventType.Trim().ToLowerInvariant().Replace("_", "").Replace(" ", "") switch
        {
            "pageview" => "PageView",
            "portalcheck" or "govtportalcheck" or "govtportalprocessing" => "PortalCheck",
            "approved" or "approve" => "Approved",
            "rejected" or "reject" => "Rejected",
            "operatorworkcomplete" or "operatorcomplete" => "OperatorWorkComplete",
            "docupdaterequested" or "documentupdaterequested" => "DocUpdateRequested",
            "completed" or "complete" => "Completed",
            "cancelled" or "cancel" => "Cancelled",
            _ => eventType.Trim()
        };
    }

    private static string? TrimOrNull(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
    }

    private sealed record LiveBookingMetadata(string? ProcessingStatus, string? PassportNumber);

    private async Task<Dictionary<(string ServiceType, long EntityId), LiveBookingMetadata>> ResolveLiveMetadataAsync(
        IEnumerable<(string ServiceType, long EntityId)> items,
        CancellationToken ct)
    {
        var map = new Dictionary<(string ServiceType, long EntityId), LiveBookingMetadata>();
        if (_salesClient == null)
        {
            return map;
        }

        var lookups = items
            .Where(x => x.EntityId > 0 && !string.IsNullOrWhiteSpace(x.ServiceType))
            .Select(x => new BatchProcessingStatusLookupItem(x.ServiceType, x.EntityId))
            .Distinct()
            .ToList();

        if (lookups.Count == 0)
        {
            return map;
        }

        try
        {
            var liveItems = await _salesClient.GetBatchProcessingStatusesAsync(lookups, ct);
            foreach (var item in liveItems)
            {
                var canonical = NormalizeServiceType(item.ServiceType) ?? item.ServiceType;
                var procStatus = !string.IsNullOrWhiteSpace(item.ProcessingStatus) ? item.ProcessingStatus.Trim() : null;
                var passportNo = !string.IsNullOrWhiteSpace(item.PassportNumber) ? item.PassportNumber.Trim() : null;
                map[(canonical, item.EntityId)] = new LiveBookingMetadata(procStatus, passportNo);
            }
        }
        catch
        {
            // Fall back to stored LastProcessingStatus if Sales service is unavailable.
        }

        return map;
    }

    private static LiveBookingMetadata ResolveMetaForItem(
        string serviceType,
        long entityId,
        IReadOnlyDictionary<(string ServiceType, long EntityId), LiveBookingMetadata> liveMeta)
    {
        var canonical = NormalizeServiceType(serviceType) ?? serviceType;
        return liveMeta.TryGetValue((canonical, entityId), out var meta)
            ? meta
            : new LiveBookingMetadata(null, null);
    }

    private static ViewHistorySummaryItemDto MapSummaryDto(
        ApplicationViewSummary s,
        string? effectiveStatus = null,
        string? passportNumber = null) => new(
        SummaryId: s.Id,
        ServiceType: s.ServiceType,
        EntityId: s.EntityId,
        DocumentNumber: s.DocumentNumber,
        CustomerName: s.CustomerName,
        LastProcessingStatus: effectiveStatus ?? s.LastProcessingStatus,
        ViewerUserId: s.ViewerUserId,
        ViewerName: s.ViewerName,
        ViewerRole: s.ViewerRole,
        VisitCount: s.VisitCount,
        FirstViewedAtUtc: DateTime.SpecifyKind(s.FirstViewedAtUtc, DateTimeKind.Utc),
        LastViewedAtUtc: DateTime.SpecifyKind(s.LastViewedAtUtc, DateTimeKind.Utc),
        PortalCheckCount: s.PortalCheckCount,
        LastPortalCheckedAtUtc: s.LastPortalCheckedAtUtc.HasValue
            ? DateTime.SpecifyKind(s.LastPortalCheckedAtUtc.Value, DateTimeKind.Utc)
            : null,
        PassportNumber: passportNumber
    );

    private static ViewHistoryEventItemDto MapEventDto(ApplicationViewEvent e, string? passportNumber = null) => new(
        Id: e.Id,
        SummaryId: e.SummaryId,
        ServiceType: e.ServiceType,
        EntityId: e.EntityId,
        DocumentNumber: e.DocumentNumber,
        CustomerName: e.CustomerName,
        ViewerUserId: e.ViewerUserId,
        ViewerName: e.ViewerName,
        ViewerRole: e.ViewerRole,
        ProcessingStatusAtView: e.ProcessingStatusAtView,
        ViewedAtUtc: DateTime.SpecifyKind(e.ViewedAtUtc, DateTimeKind.Utc),
        EventType: string.IsNullOrWhiteSpace(e.EventType) ? "PageView" : e.EventType,
        PassportNumber: passportNumber
    );
}
