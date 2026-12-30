using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Application.Features.Assignments;
using TexasOperationalPortal.Application.Features.ViewHistory;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Contracts.Bookings;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Services.VisaAgent;

public sealed partial class VisaPortalSyncService : IVisaPortalSyncService
{
    private const string ServiceTypeVisa = "Visa";
    private const string SourceBahrainPortal = "BahrainPortal";
    private const string SourceLabel = "Bahrain eVisa AI Check";

    [GeneratedRegex(@"^\d{1,10}$")]
    private static partial Regex DigitsOnlyAppNoRegex();

    [GeneratedRegex(@"^[A-Z0-9]{4,15}$")]
    private static partial Regex AlphaNumPassportRegex();

    private readonly IOperationalDbContext _db;
    private readonly ISalesOperationsClient _salesClient;
    private readonly IOperationsVisaCheckerClient _checkerClient;
    private readonly IAssignmentService _assignmentService;
    private readonly IViewHistoryService _viewHistoryService;
    private readonly IOptionsMonitor<VisaAgentOptions> _options;
    private readonly ILogger<VisaPortalSyncService> _logger;
    private readonly IVisaAgentSettingsService? _settingsService;

    public VisaPortalSyncService(
        IOperationalDbContext db,
        ISalesOperationsClient salesClient,
        IOperationsVisaCheckerClient checkerClient,
        IAssignmentService assignmentService,
        IViewHistoryService viewHistoryService,
        IOptionsMonitor<VisaAgentOptions> options,
        ILogger<VisaPortalSyncService> logger,
        IVisaAgentSettingsService? settingsService = null)
    {
        _db = db;
        _salesClient = salesClient;
        _checkerClient = checkerClient;
        _assignmentService = assignmentService;
        _viewHistoryService = viewHistoryService;
        _options = options;
        _logger = logger;
        _settingsService = settingsService;
    }

    private async Task<VisaPortalSyncOptions> GetPortalSyncOptionsAsync(CancellationToken ct)
    {
        if (_settingsService != null)
        {
            var effective = await _settingsService.GetEffectiveOptionsAsync(ct);
            return effective.PortalSync;
        }

        return _options.CurrentValue.PortalSync;
    }

    public async Task<VisaPortalSyncBatchResult> RunDueBatchAsync(
        int? maxBatchSize = null,
        long? triggeredByUserId = null,
        CancellationToken ct = default)
    {
        var opts = await GetPortalSyncOptionsAsync(ct);
        var sw = Stopwatch.StartNew();
        var now = DateTime.UtcNow;

        var run = new AiVisaAgentRun
        {
            RunType = "BahrainPortalSync",
            Status = "Running",
            StartedAtUtc = now,
            TriggeredByUserId = triggeredByUserId > 0 ? triggeredByUserId : null,
            CorrelationId = Guid.NewGuid().ToString("N")
        };
        _db.VisaAgentRuns.Add(run);
        await _db.SaveChangesAsync(ct);

        var results = new List<VisaPortalSyncItemResult>();
        int approvedCount = 0;
        int printedCount = 0;
        int rejectedCount = 0;
        int movedGovtCount = 0;
        int manualReviewCount = 0;
        int successCount = 0;
        int failedCount = 0;
        bool stoppedEarly = false;

        try
        {
            var batchLimit = Math.Clamp(maxBatchSize ?? opts.BatchSize, 1, 100);
            var candidates = await LoadDueBahrainCandidatesAsync(batchLimit, now, ct);

            for (int i = 0; i < candidates.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var candidate = candidates[i];

                var (itemResult, hitPortalLimit) = await ProcessCandidateAsync(
                    candidate.Id,
                    run.Id,
                    triggeredByUserId ?? opts.SystemActorUserId,
                    opts,
                    ct);

                if (itemResult != null)
                {
                    results.Add(itemResult);
                    if (itemResult.AppliedProcessingStatus == "Approved") approvedCount++;
                    else if (itemResult.AppliedProcessingStatus == "Printed") printedCount++;
                    else if (itemResult.AppliedProcessingStatus == "Reject Pending") rejectedCount++;
                    else if (itemResult.AppliedProcessingStatus == "Govt Portal Processing") movedGovtCount++;

                    if (itemResult.Outcome is "Success") successCount++;
                    else
                    {
                        manualReviewCount++;
                        failedCount++;
                    }
                }

                if (hitPortalLimit)
                {
                    stoppedEarly = true;
                    break;
                }

                if (opts.DelayBetweenChecksMs > 0 && i < candidates.Count - 1)
                {
                    await Task.Delay(opts.DelayBetweenChecksMs, ct);
                }
            }

            sw.Stop();
            run.Status = stoppedEarly ? "CompletedWithWarnings" : "Completed";
            run.CompletedAtUtc = DateTime.UtcNow;
            run.DurationMs = sw.ElapsedMilliseconds;
            run.ProcessedCount = results.Count;
            run.SuccessfulCount = successCount;
            run.FailedCount = failedCount;
            await _db.SaveChangesAsync(ct);

            var msg = $"Checked {results.Count} Bahrain visa(s): {approvedCount} approved, {printedCount} printed, {rejectedCount} rejected, {movedGovtCount} moved to Govt Portal Processing, {manualReviewCount} needing review.";
            return new VisaPortalSyncBatchResult(
                true, candidates.Count, results.Count, approvedCount, rejectedCount,
                movedGovtCount, manualReviewCount, stoppedEarly, msg, results);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            run.Status = "Cancelled";
            run.CompletedAtUtc = DateTime.UtcNow;
            run.DurationMs = sw.ElapsedMilliseconds;
            run.ErrorSummary = "Portal sync run cancelled.";
            try { await _db.SaveChangesAsync(CancellationToken.None); } catch { }
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            run.Status = "Failed";
            run.CompletedAtUtc = DateTime.UtcNow;
            run.DurationMs = sw.ElapsedMilliseconds;
            run.ErrorSummary = Truncate(ex.Message, 950);
            try { await _db.SaveChangesAsync(CancellationToken.None); } catch { }
            _logger.LogError(ex, "Bahrain portal sync batch failed.");
            throw;
        }
    }

    public async Task<VisaPortalSyncItemResult?> SyncSingleVisaAsync(
        long entityId,
        long? triggeredByUserId = null,
        CancellationToken ct = default)
    {
        if (entityId <= 0) return null;

        var opts = await GetPortalSyncOptionsAsync(ct);
        var sw = Stopwatch.StartNew();
        var run = new AiVisaAgentRun
        {
            RunType = "BahrainPortalSingleCheck",
            Status = "Running",
            StartedAtUtc = DateTime.UtcNow,
            TriggeredByUserId = triggeredByUserId > 0 ? triggeredByUserId : null,
            CorrelationId = Guid.NewGuid().ToString("N")
        };
        _db.VisaAgentRuns.Add(run);
        await _db.SaveChangesAsync(ct);

        try
        {
            var (item, _) = await ProcessCandidateAsync(
                entityId,
                run.Id,
                triggeredByUserId ?? opts.SystemActorUserId,
                opts,
                ct);

            sw.Stop();
            run.Status = "Completed";
            run.CompletedAtUtc = DateTime.UtcNow;
            run.DurationMs = sw.ElapsedMilliseconds;
            run.ProcessedCount = item == null ? 0 : 1;
            run.SuccessfulCount = item?.Outcome == "Success" ? 1 : 0;
            run.FailedCount = item != null && item.Outcome != "Success" ? 1 : 0;
            await _db.SaveChangesAsync(ct);

            return item;
        }
        catch (Exception ex)
        {
            sw.Stop();
            run.Status = "Failed";
            run.CompletedAtUtc = DateTime.UtcNow;
            run.DurationMs = sw.ElapsedMilliseconds;
            run.ErrorSummary = Truncate(ex.Message, 950);
            try { await _db.SaveChangesAsync(CancellationToken.None); } catch { }
            throw;
        }
    }

    private async Task<List<VisaApplicationSummaryResponse>> LoadDueBahrainCandidatesAsync(
        int limit,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var raw = new Dictionary<long, VisaApplicationSummaryResponse>();

        foreach (var statusQuery in new[] { "operator work complete", "govt portal processing", "approved", "needs correction" })
        {
            for (int page = 1; page <= 5; page++)
            {
                var paged = await _salesClient.GetVisaApplicationsAsync(page, 200, statusQuery, null, ct);
                if (paged?.Items == null || paged.Items.Count == 0) break;

                foreach (var item in paged.Items)
                {
                    if (item.OperationClosed) continue;
                    if (!IsBahrainVisa(item.CountryName, item.Country, item.VisaPackName)) continue;
                    raw[item.Id] = item;
                }

                if (page >= paged.TotalPages) break;
            }
        }

        if (raw.Count == 0) return new List<VisaApplicationSummaryResponse>();

        var ids = raw.Keys.ToList();
        var states = await _db.VisaMonitoringStates
            .AsNoTracking()
            .Where(m => m.ServiceType == ServiceTypeVisa && m.ApplicantId == null && ids.Contains(m.EntityId))
            .ToDictionaryAsync(m => m.EntityId, ct);

        var due = new List<(int Priority, DateTime SortTime, VisaApplicationSummaryResponse Item)>();

        foreach (var kvp in raw)
        {
            states.TryGetValue(kvp.Key, out var mon);
            if (mon != null && string.Equals(mon.GovernmentStatus, "Printed", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (mon?.NextCheckAtUtc is DateTime nextUtc && DateTime.SpecifyKind(nextUtc, DateTimeKind.Utc) > nowUtc)
            {
                continue;
            }

            var normProc = NormalizeStatus(kvp.Value.ProcessingStatus);
            bool neverChecked = mon == null || !mon.LastAttemptAtUtc.HasValue;
            int priority = neverChecked && normProc == "operator work complete"
                ? 0
                : (neverChecked ? 1 : 2);
            var sortTime = mon?.LastAttemptAtUtc ?? DateTime.MinValue;

            due.Add((priority, sortTime, kvp.Value));
        }

        return due
            .OrderBy(x => x.Priority)
            .ThenBy(x => x.SortTime)
            .ThenBy(x => x.Item.CreatedAt ?? DateTime.MinValue)
            .Take(limit)
            .Select(x => x.Item)
            .ToList();
    }

    private async Task<(VisaPortalSyncItemResult? Result, bool HitPortalLimit)> ProcessCandidateAsync(
        long entityId,
        long runId,
        long actorUserId,
        VisaPortalSyncOptions opts,
        CancellationToken ct)
    {
        var details = await _salesClient.GetVisaApplicationDetailsAsync(entityId, ct);
        if (details == null)
        {
            return (null, false);
        }

        if (details.OperationClosed)
        {
            return (new VisaPortalSyncItemResult(details.Id, details.DocumentNumber, "Skipped", null, details.ProcessingStatus, "Application is operationally closed."), false);
        }

        if (!IsBahrainVisa(details.CountryName, null, details.VisaPackName))
        {
            return (new VisaPortalSyncItemResult(details.Id, details.DocumentNumber, "SkippedNonBahrain", null, details.ProcessingStatus, "Automated portal sync is scoped strictly to Bahrain visas."), false);
        }

        var normProc = NormalizeStatus(details.ProcessingStatus);
        if (normProc is not ("operator work complete" or "govt portal processing" or "approved" or "needs correction"))
        {
            return (new VisaPortalSyncItemResult(details.Id, details.DocumentNumber, "SkippedStatus", null, details.ProcessingStatus, $"Current status '{details.ProcessingStatus}' is outside automated portal check stages."), false);
        }

        if (details.Applicants == null || details.Applicants.Count == 0)
        {
            await RecordManualReviewAsync(details, "MissingApplicantData", "No applicants recorded on application.", opts, ct);
            return (new VisaPortalSyncItemResult(details.Id, details.DocumentNumber, "MissingApplicantData", null, null, "No applicants found on booking."), false);
        }

        var now = DateTime.UtcNow;
        var applicantResults = new List<(VisaApplicantResponse Applicant, OperationsVisaCheckResponse Response)>(details.Applicants.Count);
        bool hitLimit = false;

        foreach (var app in details.Applicants.OrderBy(a => a.Id))
        {
            var cleanPassport = (app.PassportNo ?? string.Empty).Trim().ToUpperInvariant();
            var govRef = (app.GovtFeeReference ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(cleanPassport) || !AlphaNumPassportRegex().IsMatch(cleanPassport) ||
                string.IsNullOrWhiteSpace(app.Nationality) || !app.Dob.HasValue ||
                string.IsNullOrWhiteSpace(govRef) || !DigitsOnlyAppNoRegex().IsMatch(govRef))
            {
                var missingResp = new OperationsVisaCheckResponse(
                    false, "MissingApplicantData", null, null,
                    "https://www.evisa.gov.bh/VISA/visaInput?nav=E01&E01=e",
                    now, 0, false, false, "MISSING_ENQUIRY_FIELDS",
                    "Missing valid passport, nationality, DOB, or numeric Bahrain Govt Application Number.");

                await UpsertApplicantStateAsync(details.Id, app.Id, missingResp, opts, ct);
                applicantResults.Add((app, missingResp));
                continue;
            }

            var checkResp = await _checkerClient.CheckLiveAsync(new OperationsVisaCheckRequest(
                ApplicationReference: details.DocumentNumber ?? $"Visa#{details.Id}",
                PassportNumber: cleanPassport,
                Nationality: app.Nationality.Trim(),
                DateOfBirth: app.Dob.Value,
                GovernmentApplicationNo: govRef,
                AllowAutomatedSubmission: true
            ), ct);

            await UpsertApplicantStateAsync(details.Id, app.Id, checkResp, opts, ct);
            applicantResults.Add((app, checkResp));

            if (checkResp.LookupOutcome is "RateLimited" or "WebsiteUnavailable")
            {
                hitLimit = true;
                break;
            }

            if (opts.DelayBetweenChecksMs > 0)
            {
                await Task.Delay(Math.Min(opts.DelayBetweenChecksMs, 2000), ct);
            }
        }

        if (hitLimit)
        {
            await RecordBackoffFailureAsync(
                details.Id,
                "PortalRateLimitedOrUnavailable",
                "Bahrain eVisa portal rate-limited or temporarily unavailable; paused with backoff.",
                30,
                ct);
            return (new VisaPortalSyncItemResult(details.Id, details.DocumentNumber, "RateLimited", null, null, "Bahrain eVisa portal rate-limited or unavailable; batch paused with backoff."), true);
        }

        // Aggregate multi-applicant decision
        bool anyRejected = applicantResults.Any(r =>
            r.Response.Success && r.Response.IdentityMatched &&
            string.Equals(r.Response.GovernmentStatus, "Rejected", StringComparison.OrdinalIgnoreCase));

        bool anyNeedsCorrection = applicantResults.Any(r =>
            r.Response.Success && r.Response.IdentityMatched &&
            string.Equals(r.Response.GovernmentStatus, "Needs Correction", StringComparison.OrdinalIgnoreCase));

        bool allPrinted = applicantResults.Count == details.Applicants.Count &&
            applicantResults.All(r =>
                r.Response.Success && r.Response.IdentityMatched &&
                string.Equals(r.Response.GovernmentStatus, "Printed", StringComparison.OrdinalIgnoreCase));

        bool allApprovedOrPrinted = applicantResults.Count == details.Applicants.Count &&
            applicantResults.All(r =>
                r.Response.Success && r.Response.IdentityMatched &&
                (string.Equals(r.Response.GovernmentStatus, "Approved", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(r.Response.GovernmentStatus, "Printed", StringComparison.OrdinalIgnoreCase)));

        bool anyUnderReview = applicantResults.Any(r =>
            r.Response.Success && r.Response.IdentityMatched &&
            NormalizeStatus(r.Response.GovernmentStatus) is "under review" or "under processing" or "submitted / pending" or "approved" or "printed");

        bool anyHardException = applicantResults.Any(r => !r.Response.Success || !r.Response.IdentityMatched);

        if (anyRejected)
        {
            return (await HandleAggregateDecisionAsync(details, normProc, "Rejected", opts, runId, actorUserId, ct), false);
        }

        if (anyNeedsCorrection)
        {
            return (await HandleNeedsCorrectionAsync(details, normProc, opts, actorUserId, ct), false);
        }

        if (allPrinted)
        {
            return (await HandleAggregateDecisionAsync(details, normProc, "Printed", opts, runId, actorUserId, ct), false);
        }

        if (allApprovedOrPrinted)
        {
            return (await HandleAggregateDecisionAsync(details, normProc, "Approved", opts, runId, actorUserId, ct), false);
        }

        if (anyUnderReview && !anyHardException)
        {
            return (await HandleUnderReviewAsync(details, normProc, opts, ct), false);
        }

        var firstFail = applicantResults.FirstOrDefault(r => !r.Response.Success || !r.Response.IdentityMatched).Response;
        var outcome = firstFail?.LookupOutcome ?? "UnrecognizedResponse";
        var msg = firstFail?.UserFriendlyMessage ?? "Live check did not return a verified decision.";
        await RecordManualReviewAsync(details, outcome, msg, opts, ct);

        return (new VisaPortalSyncItemResult(details.Id, details.DocumentNumber, outcome, firstFail?.GovernmentStatus, null, msg), false);
    }

    private async Task<VisaPortalSyncItemResult> HandleAggregateDecisionAsync(
        VisaApplicationDetailResponse details,
        string normCurrentProc,
        string verifiedGovStatus,
        VisaPortalSyncOptions opts,
        long runId,
        long actorUserId,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var state = await GetOrCreateMonitoringStateAsync(details.Id, null, ct);
        var prevGov = state.GovernmentStatus;
        var isFinalTerminalStatus = verifiedGovStatus is "Printed" or "Rejected";

        state.GovernmentStatus = verifiedGovStatus;
        state.GovernmentStatusSource = SourceLabel;
        state.LastAttemptAtUtc = now;
        state.LastSuccessfulCheckAtUtc = now;
        // Keep Approved monitoring active so the system catches the final Printed stage once portal payment completes.
        state.NextCheckAtUtc = isFinalTerminalStatus
            ? null
            : now.AddMinutes(Math.Clamp(opts.PerVisaCooldownMinutes, 5, 1440));
        state.MonitoringEnabled = !isFinalTerminalStatus;
        state.RequiresManualReview = false;
        state.ConsecutiveFailures = 0;
        state.LastFailureOutcome = null;
        state.LastFailureMessage = null;

        if (!string.Equals(prevGov, verifiedGovStatus, StringComparison.OrdinalIgnoreCase))
        {
            _db.VisaStatusHistories.Add(new AiVisaStatusHistory
            {
                ServiceType = ServiceTypeVisa,
                EntityId = details.Id,
                ApplicantId = null,
                PreviousStatus = Truncate(prevGov, 64),
                NewStatus = verifiedGovStatus,
                SourceType = SourceBahrainPortal,
                VerificationStatus = "Verified",
                VerifiedAtUtc = now,
                VerifiedByUserId = actorUserId > 0 ? actorUserId : null,
                CreatedAtUtc = now,
                Remarks = Truncate($"Automatically verified via Bahrain eVisa portal check ({verifiedGovStatus}).", 500)
            });
        }

        string? appliedProcStatus = null;
        var customerName = !string.IsNullOrWhiteSpace(details.HeadName) ? details.HeadName : details.Agent;

        if (verifiedGovStatus == "Printed")
        {
            if (opts.AutoApplyPrinted)
            {
                var printedRes = await _salesClient.MarkVisaPrintedAsync(
                    details.Id,
                    "Marked Printed automatically by Bahrain eVisa portal check ('Please print your Visa.').",
                    actorUserId,
                    ct);
                if (printedRes.Success)
                {
                    appliedProcStatus = "Printed";
                    try { await _assignmentService.CompleteOperationAsync(ServiceTypeVisa, details.Id, actorUserId, ct); } catch { }
                    try { await _viewHistoryService.RecordActionAsync(actorUserId, ServiceTypeVisa, details.Id, "Printed", details.DocumentNumber, customerName, "printed", ct); } catch { }
                }
                else
                {
                    state.RequiresManualReview = true;
                }
            }
            else
            {
                await EnsurePendingAgentActionAsync(runId, details.Id, "ProposePrinted", "Printed", prevGov, ct);
            }
        }
        else if (verifiedGovStatus == "Approved")
        {
            if (normCurrentProc == "approved")
            {
                appliedProcStatus = "Approved";
            }
            else if (opts.AutoApplyApproval)
            {
                var ok = await _salesClient.ApproveVisaAsync(
                    details.Id,
                    null,
                    "Approved automatically by AI Bahrain eVisa portal check.",
                    actorUserId,
                    ct);
                if (ok)
                {
                    appliedProcStatus = "Approved";
                    try { await _assignmentService.CompleteOperationAsync(ServiceTypeVisa, details.Id, actorUserId, ct); } catch { }
                    try { await _viewHistoryService.RecordActionAsync(actorUserId, ServiceTypeVisa, details.Id, "Approved", details.DocumentNumber, customerName, "approved", ct); } catch { }
                }
                else
                {
                    state.RequiresManualReview = true;
                }
            }
            else
            {
                await EnsurePendingAgentActionAsync(runId, details.Id, "ProposeApprove", "Approved", prevGov, ct);
            }
        }
        else if (verifiedGovStatus == "Rejected")
        {
            if (opts.AutoApplyRejection)
            {
                var ok = await _salesClient.MarkVisaRejectPendingAsync(
                    details.Id,
                    "Rejected automatically by AI Bahrain eVisa portal check.",
                    actorUserId,
                    ct);
                if (ok)
                {
                    appliedProcStatus = "Reject Pending";
                    try { await _assignmentService.CompleteOperationAsync(ServiceTypeVisa, details.Id, actorUserId, ct); } catch { }
                    try { await _viewHistoryService.RecordActionAsync(actorUserId, ServiceTypeVisa, details.Id, "Rejected", details.DocumentNumber, customerName, "reject pending", ct); } catch { }
                }
                else
                {
                    state.RequiresManualReview = true;
                }
            }
            else
            {
                await EnsurePendingAgentActionAsync(runId, details.Id, "ProposeRejectPending", "Reject Pending", prevGov, ct);
            }
        }

        await _db.SaveChangesAsync(ct);

        var summaryMsg = appliedProcStatus != null
            ? $"Verified {verifiedGovStatus} via evisa.gov.bh and updated ERP status to {appliedProcStatus}."
            : $"Verified {verifiedGovStatus} via evisa.gov.bh (queued for confirmation / manual action).";

        return new VisaPortalSyncItemResult(details.Id, details.DocumentNumber, "Success", verifiedGovStatus, appliedProcStatus, summaryMsg);
    }

    private async Task<VisaPortalSyncItemResult> HandleUnderReviewAsync(
        VisaApplicationDetailResponse details,
        string normCurrentProc,
        VisaPortalSyncOptions opts,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var nextCheck = now.AddMinutes(Math.Clamp(opts.PerVisaCooldownMinutes, 5, 1440));
        var state = await GetOrCreateMonitoringStateAsync(details.Id, null, ct);
        var prevGov = state.GovernmentStatus;

        state.GovernmentStatus = "Under Review";
        state.GovernmentStatusSource = SourceLabel;
        state.LastAttemptAtUtc = now;
        state.LastSuccessfulCheckAtUtc = now;
        state.NextCheckAtUtc = nextCheck;
        state.MonitoringEnabled = true;
        state.RequiresManualReview = false;
        state.ConsecutiveFailures = 0;
        state.LastFailureOutcome = null;
        state.LastFailureMessage = null;

        if (!string.Equals(prevGov, "Under Review", StringComparison.OrdinalIgnoreCase))
        {
            _db.VisaStatusHistories.Add(new AiVisaStatusHistory
            {
                ServiceType = ServiceTypeVisa,
                EntityId = details.Id,
                ApplicantId = null,
                PreviousStatus = Truncate(prevGov, 64),
                NewStatus = "Under Review",
                SourceType = SourceBahrainPortal,
                VerificationStatus = "Verified",
                VerifiedAtUtc = now,
                CreatedAtUtc = now,
                Remarks = "Bahrain eVisa portal reports application is under review; scheduled for next check."
            });
        }

        string? appliedProc = null;
        if (opts.AutoMoveToGovtProcessing && (normCurrentProc == "operator work complete" || normCurrentProc == "needs correction"))
        {
            var moveRes = await _salesClient.MarkVisaGovtPortalProcessingAsync(details.Id, opts.SystemActorUserId, ct);
            if (moveRes.Success)
            {
                appliedProc = "Govt Portal Processing";
            }
        }

        await _db.SaveChangesAsync(ct);

        return new VisaPortalSyncItemResult(
            details.Id,
            details.DocumentNumber,
            "Success",
            "Under Review",
            appliedProc,
            appliedProc != null
                ? "Verified Under Review and moved status to Govt Portal Processing."
                : "Verified Under Review; next check scheduled.");
    }

    private async Task<VisaPortalSyncItemResult> HandleNeedsCorrectionAsync(
        VisaApplicationDetailResponse details,
        string normCurrentProc,
        VisaPortalSyncOptions opts,
        long actorUserId,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var nextCheck = now.AddMinutes(Math.Clamp(opts.PerVisaCooldownMinutes, 5, 1440));
        var state = await GetOrCreateMonitoringStateAsync(details.Id, null, ct);
        var prevGov = state.GovernmentStatus;

        state.GovernmentStatus = "Needs Correction";
        state.GovernmentStatusSource = SourceLabel;
        state.LastAttemptAtUtc = now;
        state.LastSuccessfulCheckAtUtc = now;
        state.NextCheckAtUtc = nextCheck;
        state.MonitoringEnabled = true;
        state.RequiresManualReview = false;
        state.ConsecutiveFailures = 0;
        state.LastFailureOutcome = null;
        state.LastFailureMessage = null;

        if (!string.Equals(prevGov, "Needs Correction", StringComparison.OrdinalIgnoreCase))
        {
            _db.VisaStatusHistories.Add(new AiVisaStatusHistory
            {
                ServiceType = ServiceTypeVisa,
                EntityId = details.Id,
                ApplicantId = null,
                PreviousStatus = Truncate(prevGov, 64),
                NewStatus = "Needs Correction",
                SourceType = SourceBahrainPortal,
                VerificationStatus = "Verified",
                VerifiedAtUtc = now,
                VerifiedByUserId = actorUserId > 0 ? actorUserId : null,
                CreatedAtUtc = now,
                Remarks = "Bahrain eVisa portal reports application was sent back by NPRA for correction."
            });
        }

        string? appliedProc = normCurrentProc == "needs correction" ? "Needs Correction" : null;
        if (normCurrentProc != "needs correction")
        {
            var note = "The application has been sent back by NPRA for correction on evisa.gov.bh.";
            var res = await _salesClient.MarkVisaNeedsCorrectionAsync(details.Id, note, actorUserId > 0 ? actorUserId : opts.SystemActorUserId, ct);
            if (res.Success)
            {
                appliedProc = "Needs Correction";
                var customerName = !string.IsNullOrWhiteSpace(details.HeadName) ? details.HeadName : details.Agent;
                try { await _viewHistoryService.RecordActionAsync(actorUserId, ServiceTypeVisa, details.Id, "Needs Correction", details.DocumentNumber, customerName, "needs correction", ct); } catch { }
            }
            else
            {
                state.RequiresManualReview = true;
            }
        }

        await _db.SaveChangesAsync(ct);

        return new VisaPortalSyncItemResult(
            details.Id,
            details.DocumentNumber,
            "Success",
            "Needs Correction",
            appliedProc,
            "Bahrain eVisa portal reported application sent back by NPRA for correction; status set to Needs Correction and monitoring remains active.");
    }

    private async Task RecordManualReviewAsync(
        VisaApplicationDetailResponse details,
        string outcome,
        string message,
        VisaPortalSyncOptions opts,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var state = await GetOrCreateMonitoringStateAsync(details.Id, null, ct);
        state.LastAttemptAtUtc = now;
        state.ConsecutiveFailures += 1;
        state.RequiresManualReview = true;
        state.MonitoringEnabled = true;
        state.LastFailureOutcome = Truncate(outcome, 64);
        state.LastFailureMessage = Truncate(message, 500);
        var backoffMinutes = Math.Min(240, Math.Max(opts.PerVisaCooldownMinutes, 30 * state.ConsecutiveFailures));
        state.NextCheckAtUtc = now.AddMinutes(backoffMinutes);

        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Visa #{Id} flagged for manual review after {Outcome}: {Reason}",
            details.Id, outcome, Truncate(message, 150));
    }

    private async Task RecordBackoffFailureAsync(
        long entityId,
        string outcome,
        string message,
        int backoffMinutes,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var state = await GetOrCreateMonitoringStateAsync(entityId, null, ct);
        state.LastAttemptAtUtc = now;
        state.ConsecutiveFailures += 1;
        state.LastFailureOutcome = Truncate(outcome, 64);
        state.LastFailureMessage = Truncate(message, 500);
        state.NextCheckAtUtc = now.AddMinutes(backoffMinutes);
        await _db.SaveChangesAsync(ct);
    }

    private async Task UpsertApplicantStateAsync(
        long entityId,
        long applicantId,
        OperationsVisaCheckResponse resp,
        VisaPortalSyncOptions opts,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var state = await GetOrCreateMonitoringStateAsync(entityId, applicantId, ct);
        var prevStatus = state.GovernmentStatus;

        state.LastAttemptAtUtc = now;
        state.GovernmentStatusSource = SourceLabel;
        if (resp.Success && resp.IdentityMatched && !string.IsNullOrWhiteSpace(resp.GovernmentStatus))
        {
            state.GovernmentStatus = Truncate(resp.GovernmentStatus, 64);
            state.LastSuccessfulCheckAtUtc = resp.CheckedAtUtc;
            state.ConsecutiveFailures = 0;
            state.LastFailureOutcome = null;
            state.LastFailureMessage = null;
            state.RequiresManualReview = resp.GovernmentStatus is not ("Approved" or "Rejected" or "Under Review" or "Under Processing" or "Submitted / Pending" or "Needs Correction");
            state.MonitoringEnabled = resp.GovernmentStatus is not ("Approved" or "Rejected");
            state.NextCheckAtUtc = state.MonitoringEnabled ? now.AddMinutes(Math.Clamp(opts.PerVisaCooldownMinutes, 5, 1440)) : null;

            if (!string.Equals(prevStatus, state.GovernmentStatus, StringComparison.OrdinalIgnoreCase))
            {
                _db.VisaStatusHistories.Add(new AiVisaStatusHistory
                {
                    ServiceType = ServiceTypeVisa,
                    EntityId = entityId,
                    ApplicantId = applicantId,
                    PreviousStatus = Truncate(prevStatus, 64),
                    NewStatus = state.GovernmentStatus!,
                    SourceType = SourceBahrainPortal,
                    VerificationStatus = "Verified",
                    VerifiedAtUtc = now,
                    CreatedAtUtc = now,
                    Remarks = Truncate(resp.UserFriendlyMessage, 500)
                });
            }
        }
        else
        {
            state.ConsecutiveFailures += 1;
            state.RequiresManualReview = true;
            state.MonitoringEnabled = true;
            state.LastFailureOutcome = Truncate(resp.LookupOutcome, 64);
            state.LastFailureMessage = Truncate(resp.UserFriendlyMessage, 500);
            state.NextCheckAtUtc = now.AddMinutes(Math.Clamp(opts.PerVisaCooldownMinutes, 15, 240));
        }

        await _db.SaveChangesAsync(ct);
    }

    private async Task<AiVisaMonitoringState> GetOrCreateMonitoringStateAsync(
        long entityId,
        long? applicantId,
        CancellationToken ct)
    {
        var existing = await _db.VisaMonitoringStates.FirstOrDefaultAsync(m =>
            m.ServiceType == ServiceTypeVisa &&
            m.EntityId == entityId &&
            m.ApplicantId == applicantId, ct);

        if (existing != null) return existing;

        var created = new AiVisaMonitoringState
        {
            ServiceType = ServiceTypeVisa,
            EntityId = entityId,
            ApplicantId = applicantId,
            MonitoringEnabled = true
        };
        _db.VisaMonitoringStates.Add(created);
        return created;
    }

    private async Task EnsurePendingAgentActionAsync(
        long runId,
        long entityId,
        string actionType,
        string proposedValue,
        string? previousValue,
        CancellationToken ct)
    {
        var key = $"bahrain-portal-sync-{entityId}-{actionType}";
        var exists = await _db.VisaAgentActions.AnyAsync(a => a.IdempotencyKey == key && a.Status == "Pending", ct);
        if (exists) return;

        _db.VisaAgentActions.Add(new AiVisaAgentAction
        {
            RunId = runId,
            ServiceType = ServiceTypeVisa,
            EntityId = entityId,
            ApplicantId = null,
            ActionType = actionType,
            ProposedValue = proposedValue,
            PreviousValue = Truncate(previousValue, 200),
            ConfidenceScore = 1.0000m,
            Status = "Pending",
            CreatedAtUtc = DateTime.UtcNow,
            IdempotencyKey = key
        });
    }

    public async Task<int> ResetMonitoringCooldownForVisaAsync(
        long visaApplicationId,
        long? applicantId = null,
        CancellationToken ct = default)
    {
        var states = await _db.VisaMonitoringStates
            .Where(m => m.ServiceType == ServiceTypeVisa &&
                        m.EntityId == visaApplicationId &&
                        (m.ApplicantId == null || (applicantId.HasValue && m.ApplicantId == applicantId.Value)))
            .ToListAsync(ct);

        if (states.Count == 0)
        {
            return 0;
        }

        var now = DateTime.UtcNow;
        int resetCount = 0;

        foreach (var state in states)
        {
            if (string.Equals(state.GovernmentStatus, "Printed", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(state.GovernmentStatus, "Rejected", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            state.NextCheckAtUtc = now;
            state.RequiresManualReview = false;
            state.ConsecutiveFailures = 0;
            state.LastFailureOutcome = null;
            state.LastFailureMessage = null;
            state.MonitoringEnabled = true;
            resetCount++;
        }

        if (resetCount > 0)
        {
            await _db.SaveChangesAsync(ct);
        }

        return resetCount;
    }

    public static bool IsBahrainVisa(string? countryName, string? country, string? visaPackName)
    {
        static bool HasBahrain(string? s) => !string.IsNullOrWhiteSpace(s) && s.Contains("bahrain", StringComparison.OrdinalIgnoreCase);
        return HasBahrain(countryName) || HasBahrain(country) || HasBahrain(visaPackName);
    }

    private static string NormalizeStatus(string? s) =>
        (s ?? string.Empty).Trim().ToLowerInvariant().Replace("_", " ");

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var clean = value.Trim();
        return clean.Length <= maxLen ? clean : clean[..maxLen];
    }
}
