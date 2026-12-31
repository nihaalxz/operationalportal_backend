using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Application.Features.Assignments;
using TexasOperationalPortal.Application.Features.ViewHistory;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Contracts.Bookings;
using TexasOperationalPortal.Contracts.Common;
using TexasOperationalPortal.Contracts.VisaAgent;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Services.VisaAgent;

public sealed class VisaAgentQueryService : IVisaAgentQueryService
{
    private static readonly TimeSpan GovernmentStatusStaleThreshold = TimeSpan.FromHours(24);

    private readonly IOperationalDbContext _db;
    private readonly ISalesOperationsClient _salesClient;
    private readonly IAssignmentService _assignmentService;
    private readonly IViewHistoryService _viewHistoryService;
    private readonly IOptionsMonitor<VisaAgentOptions> _optionsMonitor;
    private readonly IVisaAgentSettingsService? _settingsService;

    public VisaAgentQueryService(
        IOperationalDbContext db,
        ISalesOperationsClient salesClient,
        IAssignmentService assignmentService,
        IViewHistoryService viewHistoryService,
        IOptionsMonitor<VisaAgentOptions> optionsMonitor,
        IVisaAgentSettingsService? settingsService = null)
    {
        _db = db;
        _salesClient = salesClient;
        _assignmentService = assignmentService;
        _viewHistoryService = viewHistoryService;
        _optionsMonitor = optionsMonitor;
        _settingsService = settingsService;
    }

    public async Task<VisaAgentStatisticsResponse> GetStatisticsAsync(CancellationToken ct = default)
    {
        var opts = _settingsService != null
            ? await _settingsService.GetEffectiveOptionsAsync(ct)
            : _optionsMonitor.CurrentValue;

        var totalRuns = await _db.VisaAgentRuns.CountAsync(ct);
        var successfulRuns = await _db.VisaAgentRuns.CountAsync(r => r.Status == "Completed", ct);
        var failedRuns = await _db.VisaAgentRuns.CountAsync(r => r.Status == "Failed", ct);
        var pendingActions = await _db.VisaAgentActions.CountAsync(a => a.Status == "Pending", ct);
        var confirmedActions = await _db.VisaAgentActions.CountAsync(a => a.Status == "Confirmed", ct);
        var dismissedActions = await _db.VisaAgentActions.CountAsync(a => a.Status == "Dismissed", ct);
        var processedSources = await _db.VisaAgentSources.CountAsync(s => s.ProcessingStatus == "Processed", ct);
        var failedTasks = await _db.VisaAgentSources.CountAsync(s => s.ProcessingStatus == "Failed", ct)
                        + await _db.VisaAgentActions.CountAsync(a => a.Status == "Failed", ct);
        var monitoredApps = await _db.VisaMonitoringStates
            .Where(m => m.MonitoringEnabled && m.ApplicantId == null)
            .CountAsync(ct);
        var manualReviewApps = await _db.VisaMonitoringStates
            .Where(m => m.RequiresManualReview)
            .Select(m => new { m.ServiceType, m.EntityId })
            .Distinct()
            .CountAsync(ct);

        var lastRun = await _db.VisaAgentRuns
            .AsNoTracking()
            .OrderByDescending(r => r.StartedAtUtc)
            .ThenByDescending(r => r.Id)
            .Select(r => new { r.StartedAtUtc, r.Status })
            .FirstOrDefaultAsync(ct);

        return new VisaAgentStatisticsResponse(
            AgentEnabled: opts.Enabled,
            TotalRuns: totalRuns,
            SuccessfulRuns: successfulRuns,
            FailedRuns: failedRuns,
            PendingActionsCount: pendingActions,
            ConfirmedActionsCount: confirmedActions,
            DismissedActionsCount: dismissedActions,
            ProcessedSourcesCount: processedSources,
            FailedTasksCount: failedTasks,
            MonitoredApplicationsCount: monitoredApps,
            ApplicationsNeedingManualReviewCount: manualReviewApps,
            LastRunAtUtc: lastRun != null ? DateTime.SpecifyKind(lastRun.StartedAtUtc, DateTimeKind.Utc) : null,
            LastRunStatus: lastRun?.Status
        );
    }

    public async Task<PagedResponse<VisaAgentRunDto>> GetRunsAsync(
        int page,
        int pageSize,
        string? status = null,
        string? runType = null,
        CancellationToken ct = default)
    {
        var query = _db.VisaAgentRuns.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            var s = status.Trim();
            query = query.Where(r => r.Status == s);
        }

        if (!string.IsNullOrWhiteSpace(runType))
        {
            var rt = runType.Trim();
            query = query.Where(r => r.RunType == rt);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(r => r.StartedAtUtc)
            .ThenByDescending(r => r.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new VisaAgentRunDto(
                r.Id,
                r.RunType,
                r.Status,
                DateTime.SpecifyKind(r.StartedAtUtc, DateTimeKind.Utc),
                r.CompletedAtUtc.HasValue ? DateTime.SpecifyKind(r.CompletedAtUtc.Value, DateTimeKind.Utc) : null,
                r.DurationMs,
                r.ProcessedCount,
                r.SuccessfulCount,
                r.FailedCount,
                r.ErrorSummary,
                r.TriggeredByUserId,
                r.CorrelationId))
            .ToListAsync(ct);

        return PagedResponse<VisaAgentRunDto>.Create(items, total, page, pageSize);
    }

    public async Task<PagedResponse<VisaAgentActionDto>> GetActionsAsync(
        long currentUserId,
        bool hasUnscopedAccess,
        int page,
        int pageSize,
        string? status = null,
        long? entityId = null,
        CancellationToken ct = default)
    {
        var query = _db.VisaAgentActions.AsNoTracking().AsQueryable();

        if (!hasUnscopedAccess)
        {
            var allowedEntityIds = await GetOwnedVisaEntityIdsAsync(currentUserId, ct);
            query = query.Where(a => a.ServiceType == "Visa" && allowedEntityIds.Contains(a.EntityId));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var st = status.Trim();
            query = query.Where(a => a.Status == st);
        }

        if (entityId.HasValue && entityId.Value > 0)
        {
            query = query.Where(a => a.EntityId == entityId.Value);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(a => a.CreatedAtUtc)
            .ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(a => MapActionDto(a))
            .ToListAsync(ct);

        return PagedResponse<VisaAgentActionDto>.Create(items, total, page, pageSize);
    }

    public async Task<VisaAgentActionDto?> GetActionByIdAsync(
        long actionId,
        long currentUserId,
        bool hasUnscopedAccess,
        CancellationToken ct = default)
    {
        var action = await _db.VisaAgentActions
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == actionId, ct);

        if (action == null)
        {
            return null;
        }

        if (!hasUnscopedAccess)
        {
            await EnsureVisaResourceAccessAsync(action.EntityId, currentUserId, ct);
        }

        return MapActionDto(action);
    }

    public async Task<VisaAgentConsolidatedSummaryResponse?> GetVisaSummaryAsync(
        long visaId,
        long currentUserId,
        bool hasUnscopedAccess,
        CancellationToken ct = default)
    {
        if (!hasUnscopedAccess)
        {
            await EnsureVisaResourceAccessAsync(visaId, currentUserId, ct);
        }

        var details = await _salesClient.GetVisaApplicationDetailsAsync(visaId, ct);
        if (details == null)
        {
            return null;
        }

        var assignments = await _assignmentService.GetActiveAssignmentsForEntitiesAsync("Visa", new[] { visaId }, ct);
        var activeAssignment = assignments.FirstOrDefault();

        var portalCheck = await _viewHistoryService.GetLatestPortalCheckAsync("Visa", visaId, ct);

        var monitoringStates = await _db.VisaMonitoringStates
            .AsNoTracking()
            .Where(m => m.ServiceType == "Visa" && m.EntityId == visaId)
            .ToListAsync(ct);

        var appMonitoring = monitoringStates.FirstOrDefault(m => m.ApplicantId == null);

        var pendingActions = await _db.VisaAgentActions
            .AsNoTracking()
            .Where(a => a.ServiceType == "Visa" && a.EntityId == visaId && a.Status == "Pending")
            .OrderByDescending(a => a.CreatedAtUtc)
            .Select(a => MapActionDto(a))
            .ToListAsync(ct);

        var latestVerifiedHistory = await _db.VisaStatusHistories
            .AsNoTracking()
            .Where(h => h.ServiceType == "Visa" && h.EntityId == visaId && h.VerificationStatus == "Verified")
            .OrderByDescending(h => h.VerifiedAtUtc ?? h.CreatedAtUtc)
            .ThenByDescending(h => h.Id)
            .FirstOrDefaultAsync(ct);

        var now = DateTime.UtcNow;
        var verifiedGovStatus = !string.IsNullOrWhiteSpace(appMonitoring?.GovernmentStatus)
            ? appMonitoring!.GovernmentStatus!
            : (!string.IsNullOrWhiteSpace(latestVerifiedHistory?.NewStatus)
                ? latestVerifiedHistory!.NewStatus
                : "Unknown");

        var lastCheckedUtc = appMonitoring?.LastSuccessfulCheckAtUtc
            ?? portalCheck.LastCheckedAtUtc
            ?? latestVerifiedHistory?.VerifiedAtUtc;

        var freshness = ComputeFreshnessCategory(verifiedGovStatus, lastCheckedUtc, now);

        var missingRequirements = new List<string>();
        var applicantSummaries = new List<VisaApplicantSummaryStatusDto>();

        if (details.Applicants == null || details.Applicants.Count == 0)
        {
            missingRequirements.Add("No applicant records found on visa application.");
        }
        else
        {
            foreach (var applicant in details.Applicants)
            {
                var appMissing = new List<string>();
                var fullName = BuildApplicantFullName(applicant);
                if (string.IsNullOrWhiteSpace(fullName) || fullName == "Unknown Applicant")
                    appMissing.Add("Applicant name missing");
                if (string.IsNullOrWhiteSpace(applicant.PassportNo))
                    appMissing.Add("Passport number missing");
                if (string.IsNullOrWhiteSpace(applicant.Nationality))
                    appMissing.Add("Nationality missing");
                if (!applicant.Dob.HasValue)
                    appMissing.Add("Date of birth missing");
                if (string.IsNullOrWhiteSpace(applicant.PassportCopy))
                    appMissing.Add("Passport copy document missing");

                foreach (var m in appMissing)
                {
                    missingRequirements.Add($"{fullName}: {m}");
                }

                var applicantState = monitoringStates.FirstOrDefault(m => m.ApplicantId == applicant.Id) ?? appMonitoring;
                var appGovStatus = !string.IsNullOrWhiteSpace(applicantState?.GovernmentStatus)
                    ? applicantState!.GovernmentStatus!
                    : verifiedGovStatus;
                var appLastCheck = applicantState?.LastSuccessfulCheckAtUtc ?? lastCheckedUtc;
                var appFreshness = ComputeFreshnessCategory(appGovStatus, appLastCheck, now);

                applicantSummaries.Add(new VisaApplicantSummaryStatusDto(
                    ApplicantId: applicant.Id,
                    FullName: fullName,
                    MaskedPassportNumber: VisaSensitiveDataRedactor.MaskPassport(applicant.PassportNo),
                    Nationality: applicant.Nationality,
                    GovApplicationNo: applicant.GovtFeeReference,
                    GovernmentStatus: appGovStatus,
                    FreshnessCategory: appFreshness,
                    LastCheckedAtUtc: appLastCheck.HasValue ? DateTime.SpecifyKind(appLastCheck.Value, DateTimeKind.Utc) : null,
                    RequiresManualReview: applicantState?.RequiresManualReview ?? false,
                    MissingFields: appMissing
                ));
            }
        }

        var govRef = details.Applicants?
            .Select(a => a.GovtFeeReference)
            .FirstOrDefault(r => !string.IsNullOrWhiteSpace(r));

        if (string.IsNullOrWhiteSpace(govRef))
        {
            missingRequirements.Add("Government application reference number not recorded yet.");
        }

        if (!string.IsNullOrWhiteSpace(details.DocumentRequestNote))
        {
            missingRequirements.Add($"Pending document update request: {details.DocumentRequestNote.Trim()}");
        }

        var whatsAppDraft = BuildGroundedWhatsAppDraft(details, verifiedGovStatus, freshness, govRef, missingRequirements);

        return new VisaAgentConsolidatedSummaryResponse(
            EntityId: details.Id,
            ServiceType: "Visa",
            DocumentNumber: details.DocumentNumber,
            ProcessingStatus: details.ProcessingStatus,
            PaymentStatus: details.PaymentStatus,
            GovernmentApplicationNumber: govRef,
            LatestVerifiedGovernmentStatus: verifiedGovStatus,
            GovernmentStatusFreshness: freshness,
            LastGovernmentCheckAtUtc: lastCheckedUtc.HasValue ? DateTime.SpecifyKind(lastCheckedUtc.Value, DateTimeKind.Utc) : null,
            LastPortalCheckedByName: portalCheck.LastCheckedByName,
            NextScheduledPortalCheckAtUtc: (appMonitoring?.NextCheckAtUtc ?? portalCheck.NextCheckAvailableAtUtc) is DateTime nextDt
                ? DateTime.SpecifyKind(nextDt, DateTimeKind.Utc)
                : null,
            MonitoringEnabled: appMonitoring?.MonitoringEnabled ?? false,
            RequiresManualReview: monitoringStates.Any(m => m.RequiresManualReview) || pendingActions.Count > 0,
            AssignedOperatorUserId: activeAssignment?.AssignedToUserId,
            AssignedOperatorName: activeAssignment?.AssignedToUserName,
            MissingRequirements: missingRequirements,
            Applicants: applicantSummaries,
            PendingActions: pendingActions,
            WhatsAppDraftSuggestion: whatsAppDraft,
            HasAiSuggestions: pendingActions.Count > 0,
            DataNotice: freshness switch
            {
                "Unknown" => "Government portal status has not yet been verified; internal ERP statuses are authoritative.",
                "Stale" => "Verified government status is older than 24 hours and should be refreshed before quoting to the customer.",
                _ => null
            }
        );
    }

    public async Task<PagedResponse<VisaStatusHistoryItemDto>> GetVisaHistoryAsync(
        long visaId,
        long currentUserId,
        bool hasUnscopedAccess,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        if (!hasUnscopedAccess)
        {
            await EnsureVisaResourceAccessAsync(visaId, currentUserId, ct);
        }

        var query = _db.VisaStatusHistories
            .AsNoTracking()
            .Where(h => h.ServiceType == "Visa" && h.EntityId == visaId);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(h => h.CreatedAtUtc)
            .ThenByDescending(h => h.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(h => new VisaStatusHistoryItemDto(
                h.Id,
                h.ServiceType,
                h.EntityId,
                h.ApplicantId,
                h.PreviousStatus,
                h.NewStatus,
                h.SourceType,
                h.SourceId,
                h.VerificationStatus,
                h.VerifiedAtUtc.HasValue ? DateTime.SpecifyKind(h.VerifiedAtUtc.Value, DateTimeKind.Utc) : null,
                h.VerifiedByUserId,
                DateTime.SpecifyKind(h.CreatedAtUtc, DateTimeKind.Utc),
                h.Remarks))
            .ToListAsync(ct);

        return PagedResponse<VisaStatusHistoryItemDto>.Create(items, total, page, pageSize);
    }

    public async Task<SystemTrackedVisaListResponse> GetSystemTrackedVisasAsync(
        string? filter = null,
        string? search = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default,
        string? salesman = null)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var nowUtc = DateTime.UtcNow;

        var rawById = new Dictionary<long, VisaApplicationSummaryResponse>();
        var trackedStatuses = new[]
        {
            "operator work complete",
            "govt portal processing",
            "needs correction",
            "approved",
            "printed",
            "reject pending",
            "rejected"
        };

        foreach (var statusQuery in trackedStatuses)
        {
            for (int p = 1; p <= 5; p++)
            {
                var paged = await _salesClient.GetVisaApplicationsAsync(p, 200, statusQuery, null, ct);
                if (paged?.Items == null || paged.Items.Count == 0) break;

                foreach (var item in paged.Items)
                {
                    if (!VisaPortalSyncService.IsBahrainVisa(item.CountryName, item.Country, item.VisaPackName)) continue;
                    rawById[item.Id] = item;
                }

                if (p >= paged.TotalPages) break;
            }
        }

        if (rawById.Count == 0)
        {
            return new SystemTrackedVisaListResponse(
                Array.Empty<SystemTrackedVisaItemDto>(),
                0,
                page,
                pageSize,
                0,
                new SystemTrackedVisaCountsDto(0, 0, 0, 0, 0, 0, 0),
                Array.Empty<string>());
        }

        var ids = rawById.Keys.ToList();
        var states = await _db.VisaMonitoringStates
            .AsNoTracking()
            .Where(m => m.ServiceType == "Visa" && m.ApplicantId == null && ids.Contains(m.EntityId))
            .ToDictionaryAsync(m => m.EntityId, ct);

        var assignments = await _db.OperationalAssignments
            .AsNoTracking()
            .Where(a => a.EntityType == "Visa" && ids.Contains(a.EntityId))
            .Join(
                _db.Users.AsNoTracking(),
                a => a.AssignedToUserId,
                u => u.Id,
                (a, u) => new { a.EntityId, OperatorName = u.Name })
            .ToListAsync(ct);

        var operatorByEntityId = assignments
            .GroupBy(x => x.EntityId)
            .ToDictionary(g => g.Key, g => g.First().OperatorName);

        static string Norm(string? s) => (s ?? string.Empty).Trim().ToLowerInvariant().Replace("_", " ");
        static DateTime? AsUtc(DateTime? dt) => dt.HasValue ? DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc) : null;

        var rows = new List<SystemTrackedVisaItemDto>(rawById.Count);
        foreach (var item in rawById.Values)
        {
            states.TryGetValue(item.Id, out var mon);
            operatorByEntityId.TryGetValue(item.Id, out var assignedOperator);

            var normProc = Norm(item.ProcessingStatus);
            var govStatus = !string.IsNullOrWhiteSpace(mon?.GovernmentStatus)
                ? mon!.GovernmentStatus!
                : (normProc == "printed" ? "Printed" : "Unknown");
            var normGov = Norm(govStatus);

            bool inActivePollStage = normProc is "operator work complete" or "govt portal processing" or "approved" or "needs correction";
            bool isPrinted = normProc == "printed" || normGov == "printed";
            bool isDueNow = !item.OperationClosed
                && inActivePollStage
                && !isPrinted
                && (mon?.NextCheckAtUtc == null || DateTime.SpecifyKind(mon.NextCheckAtUtc.Value, DateTimeKind.Utc) <= nowUtc);

            var applicantDisplay = !string.IsNullOrWhiteSpace(item.ApplicantNames)
                ? item.ApplicantNames
                : (!string.IsNullOrWhiteSpace(item.ApplicantFirstNames) ? item.ApplicantFirstNames : item.ApplicantFirstName);
            var govtRef = !string.IsNullOrWhiteSpace(item.GovtTrackingId) ? item.GovtTrackingId : item.GovtId;

            var failureOutcome = mon?.LastFailureOutcome;
            var failureMessage = mon?.LastFailureMessage;
            if (string.IsNullOrWhiteSpace(failureMessage) &&
                mon != null &&
                (mon.RequiresManualReview || mon.ConsecutiveFailures > 0))
            {
                if (string.IsNullOrWhiteSpace(govtRef))
                {
                    failureOutcome ??= "MissingApplicantData";
                    failureMessage = "Missing Bahrain Government Application Number. Open the booking to enter the numeric Gov Ref.";
                }
                else if (!govtRef.Trim().All(char.IsDigit) || govtRef.Trim().Length > 10)
                {
                    failureOutcome ??= "MissingApplicantData";
                    failureMessage = $"Government Ref '{govtRef.Trim()}' is invalid — it must be numeric digits only (up to 10 digits) from the Bahrain eVisa portal.";
                }
                else
                {
                    failureMessage = "Previous check failed before detailed reasons were saved. Click Check Now to view the live reason.";
                }
            }

            rows.Add(new SystemTrackedVisaItemDto(
                EntityId: item.Id,
                DocumentNumber: item.DocumentNumber,
                SalesmanName: item.SalesmanName,
                HeadName: item.HeadName,
                VisaPackName: item.VisaPackName,
                ApplicantNames: applicantDisplay,
                ApplicantCount: item.ApplicantCount,
                GovtTrackingId: govtRef,
                ProcessingStatus: item.ProcessingStatus ?? string.Empty,
                PaymentStatus: item.PaymentStatus ?? string.Empty,
                GovernmentStatus: govStatus,
                GovernmentStatusSource: mon?.GovernmentStatusSource,
                AssignedOperatorName: assignedOperator,
                MonitoringEnabled: mon?.MonitoringEnabled ?? false,
                RequiresManualReview: mon?.RequiresManualReview ?? false,
                ConsecutiveFailures: mon?.ConsecutiveFailures ?? 0,
                IsDueNow: isDueNow,
                LastAttemptAtUtc: AsUtc(mon?.LastAttemptAtUtc),
                LastSuccessfulCheckAtUtc: AsUtc(mon?.LastSuccessfulCheckAtUtc),
                NextCheckAtUtc: AsUtc(mon?.NextCheckAtUtc),
                CreatedAtUtc: AsUtc(item.CreatedAt),
                LastFailureOutcome: failureOutcome,
                LastFailureMessage: failureMessage,
                VisaGroupId: item.VisaGroupId,
                GroupTotalCount: item.GroupTotalCount,
                GroupSequence: item.GroupSequence,
                IsGroupVisa: item.IsGroupVisa || item.ApplicantCount > 1
            ));
        }

        static bool IsMissingDetails(SystemTrackedVisaItemDto r) =>
            string.Equals(r.LastFailureOutcome, "MissingApplicantData", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(r.LastFailureOutcome, "MISSING_ENQUIRY_FIELDS", StringComparison.OrdinalIgnoreCase);

        static bool IsNeedsCorrection(SystemTrackedVisaItemDto r) =>
            Norm(r.ProcessingStatus) == "needs correction" ||
            Norm(r.GovernmentStatus) == "needs correction";

        var distinctSalesmen = rows
            .Select(r => r.SalesmanName?.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var scopedRows = string.IsNullOrWhiteSpace(salesman)
            ? rows
            : rows.Where(r => string.Equals(r.SalesmanName?.Trim(), salesman.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        var counts = new SystemTrackedVisaCountsDto(
            TotalBahrainCount: scopedRows.Count,
            DueNowCount: scopedRows.Count(r => r.IsDueNow),
            MonitoringActiveCount: scopedRows.Count(r =>
            {
                var p = Norm(r.ProcessingStatus);
                var g = Norm(r.GovernmentStatus);
                return p is "operator work complete" or "govt portal processing" or "approved" or "needs correction" && g != "printed";
            }),
            AwaitingPrintCount: scopedRows.Count(r => Norm(r.ProcessingStatus) == "approved"),
            PrintedCount: scopedRows.Count(r => Norm(r.ProcessingStatus) == "printed" || Norm(r.GovernmentStatus) == "printed"),
            RejectedCount: scopedRows.Count(r => Norm(r.ProcessingStatus) is "reject pending" or "rejected" || Norm(r.GovernmentStatus) == "rejected"),
            ManualReviewCount: scopedRows.Count(r => r.RequiresManualReview || r.ConsecutiveFailures > 0),
            MissingDetailsCount: scopedRows.Count(IsMissingDetails),
            NeedsCorrectionCount: scopedRows.Count(IsNeedsCorrection)
        );

        IEnumerable<SystemTrackedVisaItemDto> filtered = scopedRows;
        var normFilter = Norm(filter);
        if (!string.IsNullOrWhiteSpace(normFilter) && normFilter != "all")
        {
            filtered = normFilter switch
            {
                "due" => filtered.Where(r => r.IsDueNow),
                "monitoring" => filtered.Where(r =>
                {
                    var p = Norm(r.ProcessingStatus);
                    var g = Norm(r.GovernmentStatus);
                    return p is "operator work complete" or "govt portal processing" or "approved" or "needs correction" && g != "printed";
                }),
                "approved" => filtered.Where(r => Norm(r.ProcessingStatus) == "approved"),
                "printed" => filtered.Where(r => Norm(r.ProcessingStatus) == "printed" || Norm(r.GovernmentStatus) == "printed"),
                "rejected" => filtered.Where(r => Norm(r.ProcessingStatus) is "reject pending" or "rejected" || Norm(r.GovernmentStatus) == "rejected"),
                "needscorrection" or "needs correction" => filtered.Where(IsNeedsCorrection),
                "missing" or "missingdetails" or "missingapplicantdata" => filtered.Where(IsMissingDetails),
                "failed" or "manualreview" => filtered.Where(r => r.RequiresManualReview || r.ConsecutiveFailures > 0),
                _ => filtered
            };
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            static bool Match(string? val, string needle) =>
                !string.IsNullOrWhiteSpace(val) && val.Contains(needle, StringComparison.OrdinalIgnoreCase);

            filtered = filtered.Where(r =>
                Match(r.DocumentNumber, term) ||
                Match(r.ApplicantNames, term) ||
                Match(r.HeadName, term) ||
                Match(r.SalesmanName, term) ||
                Match(r.GovtTrackingId, term) ||
                Match(r.AssignedOperatorName, term) ||
                Match(r.VisaPackName, term) ||
                r.EntityId.ToString().Contains(term, StringComparison.Ordinal));
        }

        var ordered = filtered
            .OrderByDescending(r => r.IsDueNow)
            .ThenByDescending(IsNeedsCorrection)
            .ThenByDescending(r => r.RequiresManualReview || r.ConsecutiveFailures > 0)
            .ThenByDescending(r => Norm(r.ProcessingStatus) == "approved")
            .ThenByDescending(r => r.LastAttemptAtUtc ?? DateTime.MinValue)
            .ThenByDescending(r => r.CreatedAtUtc ?? DateTime.MinValue)
            .ThenByDescending(r => r.EntityId)
            .ToList();

        var totalCount = ordered.Count;
        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);
        var pagedItems = ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        return new SystemTrackedVisaListResponse(
            pagedItems,
            totalCount,
            page,
            pageSize,
            totalPages,
            counts,
            distinctSalesmen);
    }

    private async Task<List<long>> GetOwnedVisaEntityIdsAsync(long currentUserId, CancellationToken ct)
    {
        return await _db.OperationalAssignments
            .AsNoTracking()
            .Where(a => a.EntityType == "Visa" && a.AssignedToUserId == currentUserId && (a.Status == "Assigned" || a.Status == "Completed"))
            .Select(a => a.EntityId)
            .Distinct()
            .ToListAsync(ct);
    }

    private async Task EnsureVisaResourceAccessAsync(long visaId, long currentUserId, CancellationToken ct)
    {
        var hasAccess = await _db.OperationalAssignments
            .AsNoTracking()
            .AnyAsync(a =>
                a.EntityType == "Visa" &&
                a.EntityId == visaId &&
                a.AssignedToUserId == currentUserId &&
                (a.Status == "Assigned" || a.Status == "Completed"), ct);

        if (!hasAccess)
        {
            throw new UnauthorizedAccessException($"User {currentUserId} is not assigned to Visa #{visaId}.");
        }
    }

    private static string ComputeFreshnessCategory(string govStatus, DateTime? lastCheckedUtc, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(govStatus) || string.Equals(govStatus, "Unknown", StringComparison.OrdinalIgnoreCase) || !lastCheckedUtc.HasValue)
        {
            return "Unknown";
        }

        var checkedUtc = DateTime.SpecifyKind(lastCheckedUtc.Value, DateTimeKind.Utc);
        return nowUtc - checkedUtc > GovernmentStatusStaleThreshold ? "Stale" : "Verified";
    }

    private static string BuildApplicantFullName(VisaApplicantResponse applicant)
    {
        var full = string.Join(" ", new[] { applicant.Prefix, applicant.FName, applicant.LName }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim()));
        return string.IsNullOrWhiteSpace(full) ? "Unknown Applicant" : full;
    }

    private static string BuildGroundedWhatsAppDraft(
        VisaApplicationDetailResponse details,
        string verifiedGovStatus,
        string freshness,
        string? govRef,
        IReadOnlyCollection<string> missing)
    {
        var docRef = !string.IsNullOrWhiteSpace(details.DocumentNumber) ? details.DocumentNumber : $"#{details.Id}";
        var govLine = freshness == "Verified"
            ? $"Verified Government Status: {verifiedGovStatus}"
            : freshness == "Stale"
                ? $"Last Recorded Government Status (refresh needed): {verifiedGovStatus}"
                : "Government Portal Status: Pending verification";

        var refLine = !string.IsNullOrWhiteSpace(govRef) ? $" | Govt Ref: {govRef}" : string.Empty;
        var missingLine = missing.Count > 0 ? $"\nNote: Pending items require review before confirming final update." : string.Empty;

        return $"[Draft Suggestion - Staff Review Required]\nApplication {docRef} ({details.CountryName ?? "Visa"}{refLine})\nInternal Status: {details.ProcessingStatus} | Payment: {details.PaymentStatus}\n{govLine}{missingLine}";
    }

    private static VisaAgentActionDto MapActionDto(AiVisaAgentAction a) => new(
        a.Id,
        a.RunId,
        a.ServiceType,
        a.EntityId,
        a.ApplicantId,
        a.ActionType,
        a.ProposedValue,
        a.PreviousValue,
        a.ConfidenceScore,
        a.SourceId,
        a.Status,
        DateTime.SpecifyKind(a.CreatedAtUtc, DateTimeKind.Utc),
        a.ReviewedAtUtc.HasValue ? DateTime.SpecifyKind(a.ReviewedAtUtc.Value, DateTimeKind.Utc) : null,
        a.ReviewedByUserId,
        a.ReviewRemarks,
        a.IdempotencyKey
    );
}
