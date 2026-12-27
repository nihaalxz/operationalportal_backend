using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TexasOperationalPortal.Application.Features.VisaAgent;

public sealed record OperationsVisaCheckRequest(
    string ApplicationReference,
    string PassportNumber,
    string Nationality,
    DateTime DateOfBirth,
    string GovernmentApplicationNo,
    bool AllowAutomatedSubmission
);

public sealed record OperationsVisaCheckResponse(
    bool Success,
    string LookupOutcome,
    string? GovernmentStatus,
    string? GovernmentStatusText,
    string Source,
    DateTime CheckedAtUtc,
    long ProcessingDurationMs,
    bool VerificationRequired,
    bool IdentityMatched,
    string? ErrorCode,
    string UserFriendlyMessage
);

public sealed record VisaPortalSyncItemResult(
    long EntityId,
    string? DocumentNumber,
    string Outcome,
    string? DetectedGovernmentStatus,
    string? AppliedProcessingStatus,
    string Message
);

public sealed record VisaPortalSyncBatchResult(
    bool Executed,
    int CandidateCount,
    int CheckedCount,
    int ApprovedCount,
    int RejectedCount,
    int MovedToGovtProcessingCount,
    int ManualReviewCount,
    bool StoppedEarlyDueToPortalLimit,
    string? SummaryMessage,
    IReadOnlyList<VisaPortalSyncItemResult> Items
);

public interface IOperationsVisaCheckerClient
{
    Task<OperationsVisaCheckResponse> CheckLiveAsync(
        OperationsVisaCheckRequest request,
        CancellationToken ct = default);
}

public interface IVisaPortalSyncService
{
    Task<VisaPortalSyncBatchResult> RunDueBatchAsync(
        int? maxBatchSize = null,
        long? triggeredByUserId = null,
        CancellationToken ct = default);

    Task<VisaPortalSyncItemResult?> SyncSingleVisaAsync(
        long entityId,
        long? triggeredByUserId = null,
        CancellationToken ct = default);

    Task<int> ResetMonitoringCooldownForVisaAsync(
        long visaApplicationId,
        long? applicantId = null,
        CancellationToken ct = default);
}
