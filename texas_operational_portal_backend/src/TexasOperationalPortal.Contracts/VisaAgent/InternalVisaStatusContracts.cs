using System;
using System.Collections.Generic;

namespace TexasOperationalPortal.Contracts.VisaAgent;

public sealed record InternalApplicantGovernmentStatusDto(
    long ApplicantId,
    string GovernmentStatus,
    string? GovernmentStatusSource,
    string FreshnessCategory,
    DateTime? LastVerifiedAtUtc,
    bool RequiresManualReview,
    bool HasPendingProposal
);

public sealed record InternalVisaTimelineItemDto(
    DateTime TimestampUtc,
    string SourceType,
    string Status,
    string VerificationStatus
);

public sealed record InternalVisaStatusProjectionDto(
    long EntityId,
    string? AssignedOperatorDisplayName,
    string GovernmentStatus,
    string? GovernmentStatusSource,
    string FreshnessCategory,
    DateTime? LastGovernmentPortalCheckUtc,
    DateTime? LastVerifiedGovernmentStatusUtc,
    DateTime? NextScheduledCheckUtc,
    bool AwaitingOperatorConfirmation,
    bool RequiresManualReview,
    IReadOnlyList<InternalApplicantGovernmentStatusDto> Applicants,
    IReadOnlyList<InternalVisaTimelineItemDto> Timeline
);

public sealed record InternalVisaStatusBatchItemDto(
    long EntityId,
    string? AssignedOperatorDisplayName,
    string GovernmentStatus,
    string FreshnessCategory,
    DateTime? LastVerifiedGovernmentStatusUtc,
    bool AwaitingOperatorConfirmation,
    bool CheckedByAi = false,
    DateTime? NextScheduledCheckUtc = null,
    bool RequiresManualReview = false,
    DateTime? ApprovedAtUtc = null
);

public sealed record InternalAssistantMessageDto(
    string Role,
    string Content
);

public sealed record InternalVisaAssistantCompletionRequest(
    string SystemPrompt,
    IReadOnlyList<InternalAssistantMessageDto> Messages,
    bool ExpectJson = true
);

public sealed record InternalVisaAssistantCompletionResponse(
    bool Success,
    bool AiUsed,
    string ModelUsed,
    string Content,
    string? FailureReason,
    long LatencyMs
);
