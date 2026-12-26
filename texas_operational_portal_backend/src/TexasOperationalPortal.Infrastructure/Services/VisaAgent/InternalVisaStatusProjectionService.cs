using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Contracts.VisaAgent;

namespace TexasOperationalPortal.Infrastructure.Services.VisaAgent;

/// <summary>
/// Strictly read-only Operations status projection queried internally by Sales Portal.
/// Never queries Sales back (preventing circular calls) and performs zero database writes.
/// </summary>
public sealed class InternalVisaStatusProjectionService : IInternalVisaStatusProjectionService
{
    private static readonly TimeSpan StaleThreshold = TimeSpan.FromHours(24);
    private readonly IOperationalVisaReadOnlyDbContext _db;

    public InternalVisaStatusProjectionService(IOperationalVisaReadOnlyDbContext db)
    {
        _db = db;
    }

    public async Task<InternalVisaStatusProjectionDto> GetVisaStatusProjectionAsync(
        long entityId,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        var assignedOperatorName = await _db.OperationalAssignments
            .AsNoTracking()
            .Where(a => a.EntityType == "Visa" && a.EntityId == entityId && a.Status == "Assigned")
            .OrderByDescending(a => a.AssignedAt)
            .Select(a => a.AssignedToUser.Name)
            .FirstOrDefaultAsync(ct);

        var latestPortalCheck = await _db.ApplicationViewSummaries
            .AsNoTracking()
            .Where(s => s.ServiceType == "Visa" && s.EntityId == entityId && s.LastPortalCheckedAtUtc != null)
            .OrderByDescending(s => s.LastPortalCheckedAtUtc)
            .Select(s => s.LastPortalCheckedAtUtc)
            .FirstOrDefaultAsync(ct);

        var monitoringRows = await _db.VisaMonitoringStates
            .AsNoTracking()
            .Where(m => m.ServiceType == "Visa" && m.EntityId == entityId)
            .ToListAsync(ct);

        var appMonitoring = monitoringRows.FirstOrDefault(m => m.ApplicantId == null);

        var pendingActions = await _db.VisaAgentActions
            .AsNoTracking()
            .Where(a => a.ServiceType == "Visa" && a.EntityId == entityId && a.Status == "Pending")
            .Select(a => new { a.ApplicantId })
            .ToListAsync(ct);

        var awaitingConfirmation = pendingActions.Count > 0;

        var verifiedHistories = await _db.VisaStatusHistories
            .AsNoTracking()
            .Where(h => h.ServiceType == "Visa" && h.EntityId == entityId)
            .OrderByDescending(h => h.CreatedAtUtc)
            .ThenByDescending(h => h.Id)
            .Take(25)
            .ToListAsync(ct);

        var latestVerifiedHistory = verifiedHistories
            .FirstOrDefault(h => string.Equals(h.VerificationStatus, "Verified", StringComparison.OrdinalIgnoreCase));

        // Note: A portal check timestamp alone is NEVER treated as verified government approval/processing.
        var govStatus = !string.IsNullOrWhiteSpace(appMonitoring?.GovernmentStatus)
            ? appMonitoring!.GovernmentStatus!
            : (!string.IsNullOrWhiteSpace(latestVerifiedHistory?.NewStatus)
                ? latestVerifiedHistory!.NewStatus
                : "Unknown");

        var govSource = !string.IsNullOrWhiteSpace(appMonitoring?.GovernmentStatusSource)
            ? appMonitoring!.GovernmentStatusSource
            : latestVerifiedHistory?.SourceType;

        var lastVerifiedUtc = appMonitoring?.LastSuccessfulCheckAtUtc
            ?? latestVerifiedHistory?.VerifiedAtUtc;

        var freshness = ComputeFreshness(govStatus, lastVerifiedUtc, awaitingConfirmation, now);

        var applicantDtos = monitoringRows
            .Where(m => m.ApplicantId.HasValue)
            .Select(m =>
            {
                var appPending = pendingActions.Any(p => p.ApplicantId == m.ApplicantId);
                var status = !string.IsNullOrWhiteSpace(m.GovernmentStatus) ? m.GovernmentStatus! : "Unknown";
                return new InternalApplicantGovernmentStatusDto(
                    ApplicantId: m.ApplicantId!.Value,
                    GovernmentStatus: status,
                    GovernmentStatusSource: m.GovernmentStatusSource,
                    FreshnessCategory: ComputeFreshness(status, m.LastSuccessfulCheckAtUtc, appPending, now),
                    LastVerifiedAtUtc: m.LastSuccessfulCheckAtUtc.HasValue
                        ? DateTime.SpecifyKind(m.LastSuccessfulCheckAtUtc.Value, DateTimeKind.Utc)
                        : null,
                    RequiresManualReview: m.RequiresManualReview,
                    HasPendingProposal: appPending
                );
            })
            .ToList();

        var timeline = verifiedHistories
            .Select(h => new InternalVisaTimelineItemDto(
                TimestampUtc: DateTime.SpecifyKind(h.CreatedAtUtc, DateTimeKind.Utc),
                SourceType: h.SourceType,
                Status: h.NewStatus,
                VerificationStatus: h.VerificationStatus
            ))
            .ToList();

        return new InternalVisaStatusProjectionDto(
            EntityId: entityId,
            AssignedOperatorDisplayName: string.IsNullOrWhiteSpace(assignedOperatorName) ? null : assignedOperatorName.Trim(),
            GovernmentStatus: govStatus,
            GovernmentStatusSource: govSource,
            FreshnessCategory: freshness,
            LastGovernmentPortalCheckUtc: latestPortalCheck.HasValue
                ? DateTime.SpecifyKind(latestPortalCheck.Value, DateTimeKind.Utc)
                : null,
            LastVerifiedGovernmentStatusUtc: lastVerifiedUtc.HasValue
                ? DateTime.SpecifyKind(lastVerifiedUtc.Value, DateTimeKind.Utc)
                : null,
            NextScheduledCheckUtc: appMonitoring?.NextCheckAtUtc.HasValue == true
                ? DateTime.SpecifyKind(appMonitoring.NextCheckAtUtc.Value, DateTimeKind.Utc)
                : null,
            AwaitingOperatorConfirmation: awaitingConfirmation,
            RequiresManualReview: awaitingConfirmation || monitoringRows.Any(m => m.RequiresManualReview),
            Applicants: applicantDtos,
            Timeline: timeline
        );
    }

    public async Task<IReadOnlyList<InternalVisaStatusBatchItemDto>> GetVisaStatusBatchAsync(
        IReadOnlyCollection<long> entityIds,
        CancellationToken ct = default)
    {
        var ids = entityIds.Where(id => id > 0).Distinct().Take(200).ToList();
        if (ids.Count == 0)
        {
            return Array.Empty<InternalVisaStatusBatchItemDto>();
        }

        var now = DateTime.UtcNow;

        var assignments = await _db.OperationalAssignments
            .AsNoTracking()
            .Where(a => a.EntityType == "Visa" && a.Status == "Assigned" && ids.Contains(a.EntityId))
            .Select(a => new { a.EntityId, OperatorName = a.AssignedToUser.Name })
            .ToListAsync(ct);

        var operatorMap = assignments
            .GroupBy(a => a.EntityId)
            .ToDictionary(g => g.Key, g => g.First().OperatorName);

        var monitoringRows = await _db.VisaMonitoringStates
            .AsNoTracking()
            .Where(m => m.ServiceType == "Visa" && m.ApplicantId == null && ids.Contains(m.EntityId))
            .ToListAsync(ct);

        var monitoringMap = monitoringRows
            .GroupBy(m => m.EntityId)
            .ToDictionary(g => g.Key, g => g.First());

        var pendingEntityIds = await _db.VisaAgentActions
            .AsNoTracking()
            .Where(a => a.ServiceType == "Visa" && a.Status == "Pending" && ids.Contains(a.EntityId))
            .Select(a => a.EntityId)
            .Distinct()
            .ToListAsync(ct);

        var pendingSet = pendingEntityIds.ToHashSet();

        var verifiedHistories = await _db.VisaStatusHistories
            .AsNoTracking()
            .Where(h => h.ServiceType == "Visa" && h.VerificationStatus == "Verified" && ids.Contains(h.EntityId))
            .OrderByDescending(h => h.VerifiedAtUtc ?? h.CreatedAtUtc)
            .ThenByDescending(h => h.Id)
            .ToListAsync(ct);

        var verifiedMap = verifiedHistories
            .GroupBy(h => h.EntityId)
            .ToDictionary(g => g.Key, g => g.First());

        var approvedMap = verifiedHistories
            .Where(h => string.Equals(h.NewStatus, "Approved", StringComparison.OrdinalIgnoreCase))
            .GroupBy(h => h.EntityId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(h => h.VerifiedAtUtc ?? h.CreatedAtUtc).ThenBy(h => h.Id).First());

        var results = new List<InternalVisaStatusBatchItemDto>(ids.Count);
        foreach (var id in ids)
        {
            monitoringMap.TryGetValue(id, out var mon);
            verifiedMap.TryGetValue(id, out var ver);
            approvedMap.TryGetValue(id, out var appHist);
            operatorMap.TryGetValue(id, out var opName);

            var govStatus = !string.IsNullOrWhiteSpace(mon?.GovernmentStatus)
                ? mon!.GovernmentStatus!
                : (!string.IsNullOrWhiteSpace(ver?.NewStatus) ? ver!.NewStatus : "Unknown");

            var lastVerifiedUtc = mon?.LastSuccessfulCheckAtUtc ?? ver?.VerifiedAtUtc;
            var approvedUtc = appHist != null ? (appHist.VerifiedAtUtc ?? appHist.CreatedAtUtc) : (DateTime?)null;
            var awaiting = pendingSet.Contains(id);
            var freshness = ComputeFreshness(govStatus, lastVerifiedUtc, awaiting, now);
            var checkedByAi =
                (mon != null && (mon.LastSuccessfulCheckAtUtc.HasValue ||
                                 string.Equals(mon.GovernmentStatusSource, "Bahrain eVisa AI Check", StringComparison.OrdinalIgnoreCase))) ||
                (ver != null && string.Equals(ver.SourceType, "BahrainPortal", StringComparison.OrdinalIgnoreCase));

            results.Add(new InternalVisaStatusBatchItemDto(
                EntityId: id,
                AssignedOperatorDisplayName: string.IsNullOrWhiteSpace(opName) ? null : opName.Trim(),
                GovernmentStatus: govStatus,
                FreshnessCategory: freshness,
                LastVerifiedGovernmentStatusUtc: lastVerifiedUtc.HasValue
                    ? DateTime.SpecifyKind(lastVerifiedUtc.Value, DateTimeKind.Utc)
                    : null,
                AwaitingOperatorConfirmation: awaiting,
                CheckedByAi: checkedByAi,
                NextScheduledCheckUtc: mon?.NextCheckAtUtc.HasValue == true
                    ? DateTime.SpecifyKind(mon.NextCheckAtUtc.Value, DateTimeKind.Utc)
                    : null,
                RequiresManualReview: mon?.RequiresManualReview ?? false,
                ApprovedAtUtc: approvedUtc.HasValue
                    ? DateTime.SpecifyKind(approvedUtc.Value, DateTimeKind.Utc)
                    : null
            ));
        }

        return results;
    }

    private static string ComputeFreshness(
        string govStatus,
        DateTime? lastVerifiedUtc,
        bool awaitingConfirmation,
        DateTime nowUtc)
    {
        if (awaitingConfirmation)
        {
            return "AwaitingOperatorConfirmation";
        }

        if (string.IsNullOrWhiteSpace(govStatus) ||
            string.Equals(govStatus, "Unknown", StringComparison.OrdinalIgnoreCase) ||
            !lastVerifiedUtc.HasValue)
        {
            return "Unknown";
        }

        var checkedUtc = DateTime.SpecifyKind(lastVerifiedUtc.Value, DateTimeKind.Utc);
        if (nowUtc - checkedUtc > StaleThreshold)
        {
            return "Stale";
        }

        return "Verified";
    }
}
