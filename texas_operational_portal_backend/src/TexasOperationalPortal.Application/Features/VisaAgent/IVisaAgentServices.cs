using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Contracts.Common;
using TexasOperationalPortal.Contracts.VisaAgent;

namespace TexasOperationalPortal.Application.Features.VisaAgent;

public sealed record VisaPortalWorkerScheduleDecision(
    bool ShouldRunNow,
    int PollIntervalMinutes,
    bool IsInQuietHours,
    DateTime? ScheduledTurnOffAtUtc,
    DateTime? QuietHoursResumeAtUtc
);

public interface IVisaAgentSettingsService
{
    Task<VisaAgentOptions> GetEffectiveOptionsAsync(CancellationToken ct = default);
    Task<VisaAgentSettingsResponse> GetSettingsAsync(CancellationToken ct = default);
    Task<VisaPortalWorkerScheduleDecision> GetWorkerDecisionAsync(CancellationToken ct = default);
    Task<VisaAgentSettingsResponse> UpdateSettingsAsync(
        UpdateVisaAgentSettingsRequest request,
        long? updatedByUserId,
        CancellationToken ct = default);
    Task<VisaAgentSettingsResponse> SetTrackingStateAsync(
        bool enabled,
        DateTime? scheduledTurnOffAtUtc,
        bool preserveScheduledTurnOff,
        long? updatedByUserId,
        CancellationToken ct = default);
    Task<VisaAgentSettingsResponse> ResetToDefaultsAsync(
        long? updatedByUserId,
        CancellationToken ct = default);
}

public interface IVisaAiService
{
    Task<VisaAgentTestConnectionResponse> CheckConnectivityAsync(CancellationToken ct = default);
    Task<VisaAiInterpretationResult> InterpretVisaOutcomeAsync(VisaAiInterpretationRequest request, CancellationToken ct = default);
    Task<InternalVisaAssistantCompletionResponse> CompleteSalesAssistantTurnAsync(InternalVisaAssistantCompletionRequest request, CancellationToken ct = default);
}

public interface IVisaAgentHealthService
{
    Task<VisaAgentHealthResponse> GetHealthAsync(CancellationToken ct = default);
    Task<VisaAgentTestConnectionResponse> TestConnectionAsync(CancellationToken ct = default);
}

public interface IVisaAgentAuditService
{
    Task RecordAuditEventAsync(long? userId, string action, string details, CancellationToken ct = default);
}

public interface IVisaAgentOrchestrator
{
    Task<VisaAgentRunDto> StartRunAsync(string runType, long? triggeredByUserId, string correlationId, CancellationToken ct = default);
    Task<VisaAgentRunDto> CompleteRunAsync(long runId, string status, int processedCount, int successfulCount, int failedCount, string? errorSummary = null, CancellationToken ct = default);

    Task<long> RegisterSourceAsync(
        string sourceType,
        long? mailboxAccountId,
        string? externalMessageId,
        string? externalAttachmentId,
        string contentHash,
        DateTime receivedAtUtc,
        CancellationToken ct = default);

    Task<VisaAgentActionDto> ProposeActionAsync(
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
        CancellationToken ct = default);

    Task<VisaAiInterpretationResult> EvaluateUntrustedVisaTextAsync(
        long runId,
        VisaAiInterpretationRequest request,
        long? sourceId,
        CancellationToken ct = default);
}

public interface IVisaAgentQueryService
{
    Task<VisaAgentStatisticsResponse> GetStatisticsAsync(CancellationToken ct = default);

    Task<PagedResponse<VisaAgentRunDto>> GetRunsAsync(
        int page,
        int pageSize,
        string? status = null,
        string? runType = null,
        CancellationToken ct = default);

    Task<PagedResponse<VisaAgentActionDto>> GetActionsAsync(
        long currentUserId,
        bool hasUnscopedAccess,
        int page,
        int pageSize,
        string? status = null,
        long? entityId = null,
        CancellationToken ct = default);

    Task<VisaAgentActionDto?> GetActionByIdAsync(
        long actionId,
        long currentUserId,
        bool hasUnscopedAccess,
        CancellationToken ct = default);

    Task<VisaAgentConsolidatedSummaryResponse?> GetVisaSummaryAsync(
        long visaId,
        long currentUserId,
        bool hasUnscopedAccess,
        CancellationToken ct = default);

    Task<PagedResponse<VisaStatusHistoryItemDto>> GetVisaHistoryAsync(
        long visaId,
        long currentUserId,
        bool hasUnscopedAccess,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<SystemTrackedVisaListResponse> GetSystemTrackedVisasAsync(
        string? filter = null,
        string? search = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default,
        string? salesman = null);
}
