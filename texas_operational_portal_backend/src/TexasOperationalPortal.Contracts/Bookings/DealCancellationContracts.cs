using System;
using System.Collections.Generic;

namespace TexasOperationalPortal.Contracts.Bookings;

public sealed record CreateDealCancellationRequest(
    string ServiceType,
    long EntityId,
    string? Reason = null
);

public sealed record ReviewDealCancellationRequest(
    string? ReviewNote = null,
    decimal AdditionalDeduction = 0m
);

public sealed record DealCancellationResponse(
    long Id,
    string ServiceType,
    long EntityId,
    string? DocumentNumber,
    string ClientType,
    long? HeadId,
    long? AgentId,
    string RecipientName,
    decimal PayableAmount,
    decimal ApprovedSupplierCost,
    decimal AdditionalDeduction,
    decimal RecreditAmount,
    string? Reason,
    string Status,
    long RequestedByUserId,
    string RequestedByName,
    DateTime RequestedAt,
    long? ReviewedByUserId,
    string? ReviewedByName,
    DateTime? ReviewedAt,
    string? ReviewNote,
    string? SalesmanName = null
);

public sealed record DealCancellationSummaryCounts(
    int PendingCount,
    decimal PendingTotalAmount,
    int ApprovedCount,
    int RejectedCount
);

public sealed record DealCancellationListResponse(
    IReadOnlyList<DealCancellationResponse> Items,
    int TotalCount,
    int Page,
    int PageSize,
    DealCancellationSummaryCounts Summary
);
