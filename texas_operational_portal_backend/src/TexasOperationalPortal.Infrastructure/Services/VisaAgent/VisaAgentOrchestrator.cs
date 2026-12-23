using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Contracts.VisaAgent;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Services.VisaAgent;

public sealed class VisaAgentOrchestrator : IVisaAgentOrchestrator
{
    private static readonly IReadOnlySet<string> AllowedActionTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ProposeStatusUpdate", "ProposeDocRequest", "FlagManualReview", "FollowUpRequest"
    };

    private readonly IOperationalDbContext _db;
    private readonly IVisaAiService _aiService;
    private readonly IVisaAgentAuditService _auditService;
    private readonly IOptionsMonitor<VisaAgentOptions> _optionsMonitor;
    private readonly ILogger<VisaAgentOrchestrator> _logger;

    public VisaAgentOrchestrator(
        IOperationalDbContext db,
        IVisaAiService aiService,
        IVisaAgentAuditService auditService,
        IOptionsMonitor<VisaAgentOptions> optionsMonitor,
        ILogger<VisaAgentOrchestrator> logger)
    {
        _db = db;
        _aiService = aiService;
        _auditService = auditService;
        _optionsMonitor = optionsMonitor;
        _logger = logger;
    }

    public async Task<VisaAgentRunDto> StartRunAsync(
        string runType,
        long? triggeredByUserId,
        string correlationId,
        CancellationToken ct = default)
    {
        var normalizedType = string.IsNullOrWhiteSpace(runType) ? "Manual" : runType.Trim();
        if (normalizedType.Length > 50) normalizedType = normalizedType[..50];

        var normalizedCorr = string.IsNullOrWhiteSpace(correlationId)
            ? Guid.NewGuid().ToString("N")
            : correlationId.Trim();
        if (normalizedCorr.Length > 64) normalizedCorr = normalizedCorr[..64];

        var run = new AiVisaAgentRun
        {
            RunType = normalizedType,
            Status = "Running",
            StartedAtUtc = DateTime.UtcNow,
            TriggeredByUserId = triggeredByUserId,
            CorrelationId = normalizedCorr
        };

        _db.VisaAgentRuns.Add(run);
        await _db.SaveChangesAsync(ct);

        return MapRunDto(run);
    }

    public async Task<VisaAgentRunDto> CompleteRunAsync(
        long runId,
        string status,
        int processedCount,
        int successfulCount,
        int failedCount,
        string? errorSummary = null,
        CancellationToken ct = default)
    {
        var run = await _db.VisaAgentRuns.FirstOrDefaultAsync(r => r.Id == runId, ct)
            ?? throw new InvalidOperationException($"Visa agent run {runId} was not found.");

        var completedAt = DateTime.UtcNow;
        var startedUtc = DateTime.SpecifyKind(run.StartedAtUtc, DateTimeKind.Utc);
        run.Status = string.IsNullOrWhiteSpace(status) ? "Completed" : status.Trim();
        if (run.Status.Length > 32) run.Status = run.Status[..32];
        run.CompletedAtUtc = completedAt;
        run.DurationMs = Math.Max(0, (long)(completedAt - startedUtc).TotalMilliseconds);
        run.ProcessedCount = Math.Max(0, processedCount);
        run.SuccessfulCount = Math.Max(0, successfulCount);
        run.FailedCount = Math.Max(0, failedCount);
        run.ErrorSummary = string.IsNullOrWhiteSpace(errorSummary)
            ? null
            : VisaSensitiveDataRedactor.RedactAndTruncate(errorSummary, 1000);

        await _db.SaveChangesAsync(ct);
        return MapRunDto(run);
    }

    public async Task<long> RegisterSourceAsync(
        string sourceType,
        long? mailboxAccountId,
        string? externalMessageId,
        string? externalAttachmentId,
        string contentHash,
        DateTime receivedAtUtc,
        CancellationToken ct = default)
    {
        var normalizedType = string.IsNullOrWhiteSpace(sourceType) ? "Email" : sourceType.Trim();
        if (normalizedType.Length > 40) normalizedType = normalizedType[..40];

        var cleanMsgId = string.IsNullOrWhiteSpace(externalMessageId) ? null : externalMessageId.Trim();
        var cleanAttId = cleanMsgId != null
            ? (externalAttachmentId ?? string.Empty).Trim()
            : (string.IsNullOrWhiteSpace(externalAttachmentId) ? null : externalAttachmentId.Trim());
        var cleanHash = string.IsNullOrWhiteSpace(contentHash) ? Guid.NewGuid().ToString("N") : contentHash.Trim();
        if (cleanHash.Length > 64) cleanHash = cleanHash[..64];

        var dedupKey = BuildSourceDedupKey(normalizedType, mailboxAccountId, cleanMsgId, cleanAttId, cleanHash);

        var existing = await _db.VisaAgentSources
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.DedupKey == dedupKey, ct);
        if (existing != null)
        {
            return existing.Id;
        }

        var source = new AiVisaAgentSource
        {
            SourceType = normalizedType,
            MailboxAccountId = mailboxAccountId,
            ExternalMessageId = cleanMsgId,
            ExternalAttachmentId = cleanAttId,
            ContentHash = cleanHash,
            DedupKey = dedupKey,
            ProcessingStatus = "Received",
            ReceivedAtUtc = receivedAtUtc.Kind == DateTimeKind.Utc ? receivedAtUtc : receivedAtUtc.ToUniversalTime(),
            RetryCount = 0
        };

        _db.VisaAgentSources.Add(source);
        try
        {
            await _db.SaveChangesAsync(ct);
            return source.Id;
        }
        catch (DbUpdateException)
        {
            var raced = await _db.VisaAgentSources
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.DedupKey == dedupKey, ct);
            if (raced != null)
            {
                return raced.Id;
            }
            throw;
        }
    }

    public async Task<VisaAgentActionDto> ProposeActionAsync(
        long runId,
        string serviceType,
        long entityId,
        long? applicantId,
        string actionType,
        string proposedValue,
        string? previousValue,
        decimal confidenceScore,
        long? sourceId,
        string idempotencyKey,
        CancellationToken ct = default)
    {
        if (entityId <= 0)
            throw new ArgumentException("Valid entityId is required.");

        var normalizedService = string.IsNullOrWhiteSpace(serviceType) ? "Visa" : serviceType.Trim();
        var canonicalAction = AllowedActionTypes.FirstOrDefault(a => a.Equals(actionType?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Disallowed or unknown action type '{actionType}'.");

        var cleanIdemKey = string.IsNullOrWhiteSpace(idempotencyKey)
            ? throw new ArgumentException("IdempotencyKey is required.")
            : idempotencyKey.Trim();
        if (cleanIdemKey.Length > 128) cleanIdemKey = cleanIdemKey[..128];

        var existing = await _db.VisaAgentActions
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.IdempotencyKey == cleanIdemKey, ct);
        if (existing != null)
        {
            return MapActionDto(existing);
        }

        // Security invariant: never auto-approve/auto-reject in Phase 1-2 regardless of config flags.
        var cleanProposed = VisaSensitiveDataRedactor.RedactAndTruncate(proposedValue, 200);
        if (string.IsNullOrWhiteSpace(cleanProposed))
            throw new ArgumentException("ProposedValue is required.");

        var cleanPrev = string.IsNullOrWhiteSpace(previousValue)
            ? null
            : VisaSensitiveDataRedactor.RedactAndTruncate(previousValue, 200);

        var clampedConfidence = Math.Round(Math.Clamp(confidenceScore, 0m, 1m), 4);
        var now = DateTime.UtcNow;

        var action = new AiVisaAgentAction
        {
            RunId = runId,
            ServiceType = normalizedService,
            EntityId = entityId,
            ApplicantId = applicantId,
            ActionType = canonicalAction,
            ProposedValue = cleanProposed,
            PreviousValue = cleanPrev,
            ConfidenceScore = clampedConfidence,
            SourceId = sourceId,
            Status = "Pending",
            CreatedAtUtc = now,
            IdempotencyKey = cleanIdemKey
        };

        _db.VisaAgentActions.Add(action);

        _db.VisaStatusHistories.Add(new AiVisaStatusHistory
        {
            ServiceType = normalizedService,
            EntityId = entityId,
            ApplicantId = applicantId,
            PreviousStatus = cleanPrev,
            NewStatus = cleanProposed.Length > 64 ? cleanProposed[..64] : cleanProposed,
            SourceType = "AgentProposal",
            SourceId = sourceId,
            VerificationStatus = "Proposed",
            CreatedAtUtc = now,
            Remarks = $"AI proposed {canonicalAction} (pending human review)."
        });

        await UpsertMonitoringFlagAsync(normalizedService, entityId, applicantId, requiresManualReview: true, now, ct);

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            var raced = await _db.VisaAgentActions
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.IdempotencyKey == cleanIdemKey, ct);
            if (raced != null)
            {
                return MapActionDto(raced);
            }
            throw;
        }

        await _auditService.RecordAuditEventAsync(
            userId: null,
            action: "VisaAgentActionProposed",
            details: $"Proposed {canonicalAction} for {normalizedService}#{entityId} (ApplicantId={applicantId?.ToString() ?? "AppLevel"})",
            ct: ct);

        return MapActionDto(action);
    }

    public async Task<VisaAiInterpretationResult> EvaluateUntrustedVisaTextAsync(
        long runId,
        VisaAiInterpretationRequest request,
        long? sourceId,
        CancellationToken ct = default)
    {
        var opts = _optionsMonitor.CurrentValue;
        if (!opts.Enabled)
        {
            _logger.LogInformation("Skipping Visa AI evaluation for {ServiceType}#{EntityId}: agent disabled.",
                request.ServiceType, request.EntityId);
            return new VisaAiInterpretationResult(
                Success: false,
                AiUsed: false,
                DetectedStatus: "Unknown",
                RecommendedAction: "FlagManualReview",
                GovApplicationNo: null,
                ApplicantName: null,
                ConfidenceScore: 0m,
                Summary: "Visa AI agent is disabled.",
                MissingRequirements: Array.Empty<string>(),
                FailureReason: "Visa AI agent is disabled."
            );
        }

        var result = await _aiService.InterpretVisaOutcomeAsync(request, ct);
        if (!result.Success)
        {
            await MarkSourceAsync(sourceId, "Failed", result.FailureReason, ct);
            return result;
        }

        await MarkSourceAsync(sourceId, "Processed", null, ct);

        if (!string.Equals(result.RecommendedAction, "NoAction", StringComparison.OrdinalIgnoreCase))
        {
            var idemKey = $"{request.ServiceType}:{request.EntityId}:{request.ApplicantId ?? 0}:{sourceId ?? 0}:{result.DetectedStatus}:{result.RecommendedAction}";
            await ProposeActionAsync(
                runId: runId,
                serviceType: request.ServiceType,
                entityId: request.EntityId,
                applicantId: request.ApplicantId,
                actionType: result.RecommendedAction,
                proposedValue: result.DetectedStatus,
                previousValue: request.ExistingProcessingStatus,
                confidenceScore: result.ConfidenceScore,
                sourceId: sourceId,
                idempotencyKey: idemKey,
                ct: ct);
        }

        return result;
    }

    private async Task UpsertMonitoringFlagAsync(
        string serviceType,
        long entityId,
        long? applicantId,
        bool requiresManualReview,
        DateTime now,
        CancellationToken ct)
    {
        var state = await _db.VisaMonitoringStates.FirstOrDefaultAsync(m =>
            m.ServiceType == serviceType &&
            m.EntityId == entityId &&
            m.ApplicantId == applicantId, ct);

        if (state == null)
        {
            _db.VisaMonitoringStates.Add(new AiVisaMonitoringState
            {
                ServiceType = serviceType,
                EntityId = entityId,
                ApplicantId = applicantId,
                LastAttemptAtUtc = now,
                RequiresManualReview = requiresManualReview,
                MonitoringEnabled = false
            });
        }
        else
        {
            state.LastAttemptAtUtc = now;
            state.RequiresManualReview = requiresManualReview;
        }
    }

    private async Task MarkSourceAsync(long? sourceId, string status, string? errorSummary, CancellationToken ct)
    {
        if (!sourceId.HasValue) return;
        var source = await _db.VisaAgentSources.FirstOrDefaultAsync(s => s.Id == sourceId.Value, ct);
        if (source == null) return;

        source.ProcessingStatus = status;
        source.ProcessedAtUtc = DateTime.UtcNow;
        if (status == "Failed")
        {
            source.RetryCount += 1;
            source.ErrorSummary = VisaSensitiveDataRedactor.RedactAndTruncate(errorSummary, 1000);
        }
        else
        {
            source.ErrorSummary = null;
        }
        await _db.SaveChangesAsync(ct);
    }

    private static string BuildSourceDedupKey(
        string sourceType,
        long? mailboxAccountId,
        string? externalMessageId,
        string? externalAttachmentId,
        string contentHash)
    {
        var raw = !string.IsNullOrWhiteSpace(externalMessageId)
            ? $"{sourceType}:{mailboxAccountId ?? 0}:{externalMessageId}:{externalAttachmentId ?? string.Empty}"
            : $"{sourceType}:HASH:{contentHash}";
        return raw.Length > 256 ? raw[..256] : raw;
    }

    private static VisaAgentRunDto MapRunDto(AiVisaAgentRun r) => new(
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
        r.CorrelationId
    );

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
