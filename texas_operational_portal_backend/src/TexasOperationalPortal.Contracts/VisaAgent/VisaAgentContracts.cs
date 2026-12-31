using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace TexasOperationalPortal.Contracts.VisaAgent;

public sealed record VisaAgentMonitoringConfigSummaryDto(
    bool MonitoringEnabled,
    int IntervalMinutes,
    int BatchSize,
    int MaxRetries,
    bool RequireHumanApproval,
    bool AllowAutomaticVisaApproval,
    bool AllowAutomaticVisaRejection,
    int TimeoutSeconds,
    int ContextLength,
    int MaxConcurrentRequests,
    bool PortalSyncEnabled = false,
    int PortalSyncPollIntervalMinutes = 5,
    int PortalSyncCooldownMinutes = 120,
    int PortalSyncBatchSize = 15,
    int PortalSyncDelayMs = 1000,
    int LiveCheckerTimeoutSeconds = 60,
    bool AutoMoveToGovtProcessing = true,
    bool AutoApplyApproval = true,
    bool AutoApplyPrinted = true,
    bool AutoApplyRejection = true
);

public sealed record VisaAgentSettingsResponse(
    bool PortalSyncEnabled,
    int PollIntervalMinutes,
    int PerVisaCooldownMinutes,
    int BatchSize,
    int DelayBetweenChecksMs,
    int LiveCheckerTimeoutSeconds,
    bool AutoMoveToGovtProcessing,
    bool AutoApplyApproval,
    bool AutoApplyPrinted,
    bool AutoApplyRejection,
    bool AgentEnabled,
    int OllamaTimeoutSeconds,
    int OllamaContextLength,
    int OllamaMaxConcurrentRequests,
    int MonitoringMaxRetries,
    bool IsCustomized,
    DateTime? UpdatedAtUtc,
    long? UpdatedByUserId,
    DateTime? ScheduledTurnOffAtUtc = null,
    bool DailyQuietHoursEnabled = false,
    string? QuietHoursStartBahrain = null,
    string? QuietHoursEndBahrain = null,
    bool IsCurrentlyInQuietHours = false,
    DateTime? QuietHoursResumeAtUtc = null,
    bool IsEffectivelyPaused = false
);

public sealed class UpdateVisaTrackingStateRequest
{
    public bool Enabled { get; set; }
    public DateTime? ScheduledTurnOffAtUtc { get; set; }
    public bool PreserveScheduledTurnOff { get; set; } = false;
}

public sealed class UpdateVisaAgentSettingsRequest
{
    public bool PortalSyncEnabled { get; set; }

    [Range(1, 1440)]
    public int PollIntervalMinutes { get; set; } = 5;

    [Range(5, 1440)]
    public int PerVisaCooldownMinutes { get; set; } = 120;

    [Range(1, 100)]
    public int BatchSize { get; set; } = 15;

    [Range(0, 10000)]
    public int DelayBetweenChecksMs { get; set; } = 1000;

    [Range(10, 300)]
    public int LiveCheckerTimeoutSeconds { get; set; } = 60;

    public bool AutoMoveToGovtProcessing { get; set; } = true;
    public bool AutoApplyApproval { get; set; } = true;
    public bool AutoApplyPrinted { get; set; } = true;
    public bool AutoApplyRejection { get; set; } = true;

    public bool AgentEnabled { get; set; }

    [Range(5, 600)]
    public int OllamaTimeoutSeconds { get; set; } = 120;

    [Range(512, 32768)]
    public int OllamaContextLength { get; set; } = 4096;

    [Range(1, 8)]
    public int OllamaMaxConcurrentRequests { get; set; } = 1;

    [Range(0, 10)]
    public int MonitoringMaxRetries { get; set; } = 3;

    public DateTime? ScheduledTurnOffAtUtc { get; set; }
    public bool DailyQuietHoursEnabled { get; set; }
    public string? QuietHoursStartBahrain { get; set; }
    public string? QuietHoursEndBahrain { get; set; }
}

public sealed record VisaAgentHealthResponse(
    bool AgentEnabled,
    bool OllamaReachable,
    string ConfiguredModel,
    bool ConfiguredModelAvailable,
    IReadOnlyList<string> AvailableModels,
    string Status,
    string? Message,
    DateTime CheckedAtUtc,
    VisaAgentMonitoringConfigSummaryDto Configuration
);

public sealed record VisaAgentTestConnectionResponse(
    bool Success,
    bool AgentEnabled,
    bool OllamaReachable,
    string ConfiguredModel,
    bool ConfiguredModelAvailable,
    IReadOnlyList<string> AvailableModels,
    long LatencyMs,
    string Message,
    DateTime CheckedAtUtc
);

public sealed record VisaAgentStatisticsResponse(
    bool AgentEnabled,
    long TotalRuns,
    long SuccessfulRuns,
    long FailedRuns,
    long PendingActionsCount,
    long ConfirmedActionsCount,
    long DismissedActionsCount,
    long ProcessedSourcesCount,
    long FailedTasksCount,
    long MonitoredApplicationsCount,
    long ApplicationsNeedingManualReviewCount,
    DateTime? LastRunAtUtc,
    string? LastRunStatus
);

public sealed record VisaAgentRunDto(
    long Id,
    string RunType,
    string Status,
    DateTime StartedAtUtc,
    DateTime? CompletedAtUtc,
    long? DurationMs,
    int ProcessedCount,
    int SuccessfulCount,
    int FailedCount,
    string? ErrorSummary,
    long? TriggeredByUserId,
    string CorrelationId
);

public sealed record VisaAgentActionDto(
    long Id,
    long RunId,
    string ServiceType,
    long EntityId,
    long? ApplicantId,
    string ActionType,
    string ProposedValue,
    string? PreviousValue,
    decimal ConfidenceScore,
    long? SourceId,
    string Status,
    DateTime CreatedAtUtc,
    DateTime? ReviewedAtUtc,
    long? ReviewedByUserId,
    string? ReviewRemarks,
    string IdempotencyKey
);

public sealed record VisaStatusHistoryItemDto(
    long Id,
    string ServiceType,
    long EntityId,
    long? ApplicantId,
    string? PreviousStatus,
    string NewStatus,
    string SourceType,
    long? SourceId,
    string VerificationStatus,
    DateTime? VerifiedAtUtc,
    long? VerifiedByUserId,
    DateTime CreatedAtUtc,
    string? Remarks
);

public sealed record VisaApplicantSummaryStatusDto(
    long ApplicantId,
    string FullName,
    string? MaskedPassportNumber,
    string? Nationality,
    string? GovApplicationNo,
    string GovernmentStatus,
    string FreshnessCategory,
    DateTime? LastCheckedAtUtc,
    bool RequiresManualReview,
    IReadOnlyList<string> MissingFields
);

public sealed record VisaAgentConsolidatedSummaryResponse(
    long EntityId,
    string ServiceType,
    string? DocumentNumber,
    string? ProcessingStatus,
    string? PaymentStatus,
    string? GovernmentApplicationNumber,
    string LatestVerifiedGovernmentStatus,
    string GovernmentStatusFreshness,
    DateTime? LastGovernmentCheckAtUtc,
    string? LastPortalCheckedByName,
    DateTime? NextScheduledPortalCheckAtUtc,
    bool MonitoringEnabled,
    bool RequiresManualReview,
    long? AssignedOperatorUserId,
    string? AssignedOperatorName,
    IReadOnlyList<string> MissingRequirements,
    IReadOnlyList<VisaApplicantSummaryStatusDto> Applicants,
    IReadOnlyList<VisaAgentActionDto> PendingActions,
    string? WhatsAppDraftSuggestion,
    bool HasAiSuggestions,
    string? DataNotice
);

public sealed record VisaAiInterpretationRequest(
    string ServiceType,
    long EntityId,
    long? ApplicantId,
    string SourceType,
    string UntrustedContent,
    string? ExistingGovApplicationNo = null,
    string? ExistingProcessingStatus = null
);

public sealed record VisaAiInterpretationResult(
    bool Success,
    bool AiUsed,
    string DetectedStatus,
    string RecommendedAction,
    string? GovApplicationNo,
    string? ApplicantName,
    decimal ConfidenceScore,
    string Summary,
    IReadOnlyList<string> MissingRequirements,
    string? FailureReason = null
);

public sealed record SystemTrackedVisaCountsDto(
    int TotalBahrainCount,
    int DueNowCount,
    int MonitoringActiveCount,
    int AwaitingPrintCount,
    int PrintedCount,
    int RejectedCount,
    int ManualReviewCount,
    int MissingDetailsCount = 0,
    int NeedsCorrectionCount = 0
);

public sealed record SystemTrackedVisaItemDto(
    long EntityId,
    string? DocumentNumber,
    string? SalesmanName,
    string? HeadName,
    string? VisaPackName,
    string? ApplicantNames,
    int ApplicantCount,
    string? GovtTrackingId,
    string ProcessingStatus,
    string PaymentStatus,
    string GovernmentStatus,
    string? GovernmentStatusSource,
    string? AssignedOperatorName,
    bool MonitoringEnabled,
    bool RequiresManualReview,
    int ConsecutiveFailures,
    bool IsDueNow,
    DateTime? LastAttemptAtUtc,
    DateTime? LastSuccessfulCheckAtUtc,
    DateTime? NextCheckAtUtc,
    DateTime? CreatedAtUtc,
    string? LastFailureOutcome = null,
    string? LastFailureMessage = null,
    string? VisaGroupId = null,
    int? GroupTotalCount = null,
    int? GroupSequence = null,
    bool IsGroupVisa = false
);

public sealed record SystemTrackedVisaListResponse(
    IReadOnlyList<SystemTrackedVisaItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    int TotalPages,
    SystemTrackedVisaCountsDto Counts,
    IReadOnlyList<string>? Salesmen = null
);
