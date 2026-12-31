using System;

namespace TexasOperationalPortal.Contracts.Assignments;

public sealed record ClaimAssignmentRequest(
    string EntityType,
    long EntityId,
    string? EntityDocumentNumber,
    string? Remarks
);

public sealed record ReassignAssignmentRequest(
    long TargetUserId,
    string? Reason
);

public sealed record ReleaseAssignmentRequest(
    string? Reason
);

public sealed record OperationalAssignmentResponse(
    long Id,
    string EntityType,
    long EntityId,
    string? EntityDocumentNumber,
    long AssignedToUserId,
    string AssignedToUserName,
    DateTime AssignedAt,
    long? CompletedByUserId,
    string? CompletedByUserName,
    DateTime? CompletedAt,
    string Status,
    long LastModifiedByUserId,
    string LastModifiedByUserName,
    DateTime LastModifiedAt,
    string? Remarks,
    System.Collections.Generic.IReadOnlyList<OperationalAssignmentResponse>? GroupClaimedAssignments = null
);

public sealed record OperationalAssignmentHistoryResponse(
    long Id,
    long AssignmentId,
    string Action,
    long PerformedByUserId,
    string PerformedByUserName,
    DateTime PerformedAt,
    long? OldAssignedUserId,
    string? OldAssignedUserName,
    long? NewAssignedUserId,
    string? NewAssignedUserName,
    string? Reason
);

public sealed record MyAssignmentsSummaryResponse(
    int TotalActiveCount,
    System.Collections.Generic.IReadOnlyList<OperationalAssignmentResponse> Assignments
);

public sealed record AdminAssignRequest(
    string EntityType,
    long EntityId,
    string? EntityDocumentNumber,
    long TargetUserId,
    string? Remarks
);

public sealed record OperatorActiveItemResponse(
    long AssignmentId,
    string EntityType,
    long EntityId,
    string? EntityDocumentNumber,
    DateTime AssignedAt,
    string? Remarks
);

public sealed record OperatorWorkloadOverviewResponse(
    long UserId,
    string Name,
    string Email,
    string UserType,
    bool IsActive,
    int VisaActive,
    int VisaLimit,
    int VfsActive,
    int VfsLimit,
    int HolidayActive,
    int HolidayLimit,
    int CompletedTodayCount,
    System.Collections.Generic.IReadOnlyList<OperatorActiveItemResponse> ActiveItems
);
