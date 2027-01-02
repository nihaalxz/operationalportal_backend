using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Features.Assignments;
using TexasOperationalPortal.Contracts.Bookings;
using TexasOperationalPortal.Domain.Common;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Api.Controllers;

[ApiController]
[Route("api/deal-cancellations")]
[Authorize(Policy = "OperationalPortalAccess")]
[Produces("application/json")]
public sealed class DealCancellationsController : ControllerBase
{
    private readonly IOperationalDbContext _db;
    private readonly ISalesOperationsClient _salesClient;
    private readonly IAssignmentService _assignmentService;
    private readonly IConfiguration? _config;

    public DealCancellationsController(
        IOperationalDbContext db,
        ISalesOperationsClient salesClient,
        IAssignmentService assignmentService,
        IConfiguration? config = null)
    {
        _db = db;
        _salesClient = salesClient;
        _assignmentService = assignmentService;
        _config = config;
    }

    private bool IsAuthorizedSyncKey()
    {
        if (!Request.Headers.TryGetValue("X-SYNC-KEY", out var syncKeyHeader) || string.IsNullOrWhiteSpace(syncKeyHeader))
            return false;

        var expectedKey = _config?["StaffSync:SyncKey"] ?? "730f173df8e40c2284961c1b7e1333610f4158e2a2954fc3c2cfd908b43ffb5b";
        var providedBytes = Encoding.UTF8.GetBytes(syncKeyHeader.ToString());
        var expectedBytes = Encoding.UTF8.GetBytes(expectedKey);
        return providedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }

    [HttpPost]
    [Authorize(Policy = "CanModifyOperations")]
    [ProducesResponseType(typeof(DealCancellationResponse), 201)]
    [ProducesResponseType(400), ProducesResponseType(404), ProducesResponseType(409)]
    public async Task<IActionResult> CreateRequest(
        [FromBody] CreateDealCancellationRequest request,
        CancellationToken ct)
    {
        var canonicalType = NormalizeServiceType(request.ServiceType);
        if (canonicalType is null || request.EntityId <= 0)
        {
            return BadRequest(new { message = "Valid serviceType (Visa, VFS, Holiday) and entityId are required." });
        }

        var existingActive = await _db.DealCancellationRequests
            .AsNoTracking()
            .FirstOrDefaultAsync(r =>
                r.ServiceType == canonicalType &&
                r.EntityId == request.EntityId &&
                (r.Status == "Pending" || r.Status == "Approved"), ct);

        if (existingActive != null)
        {
            return Conflict(new
            {
                message = existingActive.Status == "Approved"
                    ? "This booking has already been deal cancelled."
                    : "A deal cancellation request is already pending Admin approval for this booking."
            });
        }

        BookingDealSnapshot? booking = canonicalType switch
        {
            "Visa" => await LoadVisaSnapshotAsync(request.EntityId, ct),
            "VFS" => await LoadVfsSnapshotAsync(request.EntityId, ct),
            "Holiday" => await LoadHolidaySnapshotAsync(request.EntityId, ct),
            _ => null
        };

        if (booking == null)
        {
            return NotFound(new { message = $"{canonicalType} booking #{request.EntityId} not found." });
        }

        if (booking.OperationClosed)
        {
            return BadRequest(new { message = "Cannot request deal cancellation on a closed application." });
        }

        var isCancellableStatus =
            string.Equals(booking.ProcessingStatus, "pending", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "under review", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "under_review", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "document update requested", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "document_update_requested", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "documents resubmitted", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "documents_resubmitted", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "operator work complete", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "operator_work_complete", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "govt portal processing", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "govt_portal_processing", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(booking.ProcessingStatus, "approved", StringComparison.OrdinalIgnoreCase);

        if (!isCancellableStatus)
        {
            return BadRequest(new { message = $"Deal cancellation is only allowed while processing status is pending, under review, document update requested, operator work complete, govt portal processing, or approved (current: {booking.ProcessingStatus})." });
        }

        var payStatus = (booking.PaymentStatus ?? string.Empty).Trim().ToLowerInvariant();
        if (payStatus is not ("success" or "paid" or "verified"))
        {
            return BadRequest(new { message = "Payment must be verified before requesting a deal cancellation." });
        }

        bool isAgent = string.Equals(booking.ClientType, "agent", StringComparison.OrdinalIgnoreCase) ||
                       (!booking.HeadId.HasValue && booking.AgentId.HasValue);

        if (!isAgent && !booking.HeadId.HasValue)
        {
            return BadRequest(new { message = "Deal cancellation is only enabled when a Customer Head or Agent is linked to the booking." });
        }

        if (isAgent && !booking.AgentId.HasValue)
        {
            return BadRequest(new { message = "Linked Agent ID is missing on this booking." });
        }

        var userId = GetCurrentUserId();
        var userName = await ResolveUserNameAsync(userId, ct);

        var estimatedRecredit = Math.Max(0m, booking.PayableAmount - booking.ApprovedSupplierCost);

        var entity = new DealCancellationRequest
        {
            ServiceType = canonicalType,
            EntityId = request.EntityId,
            DocumentNumber = booking.DocumentNumber,
            ClientType = isAgent ? "agent" : "customer",
            HeadId = isAgent ? null : booking.HeadId,
            AgentId = isAgent ? booking.AgentId : null,
            RecipientName = booking.RecipientName,
            SalesmanName = string.IsNullOrWhiteSpace(booking.SalesmanName) ? null : booking.SalesmanName.Trim(),
            PayableAmount = booking.PayableAmount,
            ApprovedSupplierCost = booking.ApprovedSupplierCost,
            RecreditAmount = estimatedRecredit,
            Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
            Status = "Pending",
            RequestedByUserId = userId,
            RequestedByName = userName,
            RequestedAt = DateTime.UtcNow
        };

        _db.DealCancellationRequests.Add(entity);
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "DealCancellationRequested",
            Details = $"{canonicalType} #{request.EntityId} ({booking.DocumentNumber}) requested by {userName}. Payable: {booking.PayableAmount:N3} BHD, Approved Cost: {booking.ApprovedSupplierCost:N3} BHD, Net Recredit: {estimatedRecredit:N3} BHD."
        });

        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(
            nameof(GetByEntity),
            new { serviceType = canonicalType, entityId = request.EntityId },
            MapToResponse(entity));
    }

    [HttpGet("entity")]
    [ProducesResponseType(typeof(DealCancellationResponse), 200)]
    public async Task<IActionResult> GetByEntity(
        [FromQuery] string serviceType,
        [FromQuery] long entityId,
        CancellationToken ct)
    {
        var canonicalType = NormalizeServiceType(serviceType);
        if (canonicalType is null || entityId <= 0)
        {
            return BadRequest(new { message = "Valid serviceType and entityId are required." });
        }

        var latest = await _db.DealCancellationRequests
            .AsNoTracking()
            .Where(r => r.ServiceType == canonicalType && r.EntityId == entityId)
            .OrderByDescending(r => r.Id)
            .FirstOrDefaultAsync(ct);

        if (latest != null && string.IsNullOrWhiteSpace(latest.SalesmanName))
        {
            await PopulateMissingSalesmanNamesAsync(new List<DealCancellationRequest> { latest }, ct);
        }

        return Ok(new { request = latest is null ? null : MapToResponse(latest) });
    }

    [HttpGet]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(DealCancellationListResponse), 200)]
    public async Task<IActionResult> GetList(
        [FromQuery] string? status = "Pending",
        [FromQuery] string? serviceType = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTime? startDate = null,
        [FromQuery] DateTime? endDate = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 100)
        {
            return BadRequest(new { message = "Invalid paging parameters." });
        }

        var response = await BuildListResponseAsync(status, serviceType, search, startDate, endDate, page, pageSize, ct);
        return Ok(response);
    }

    /// <summary>
    /// Internal read endpoint used by Accounts Portal (X-SYNC-KEY) to include Operations Visa deal cancellations
    /// in /pending-approvals history and read-only views.
    /// </summary>
    [HttpGet("internal")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(DealCancellationListResponse), 200)]
    [ProducesResponseType(401)]
    public async Task<IActionResult> GetInternalList(
        [FromQuery] string? status = "Pending",
        [FromQuery] string? serviceType = "Visa",
        [FromQuery] string? search = null,
        [FromQuery] DateTime? startDate = null,
        [FromQuery] DateTime? endDate = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 250,
        CancellationToken ct = default)
    {
        if (!IsAuthorizedSyncKey())
        {
            return Unauthorized(new { message = "Missing or invalid X-SYNC-KEY header." });
        }

        if (page < 1 || pageSize is < 1 or > 500)
        {
            return BadRequest(new { message = "Invalid paging parameters." });
        }

        var response = await BuildListResponseAsync(status, serviceType, search, startDate, endDate, page, pageSize, ct);
        return Ok(response);
    }

    private async Task<DealCancellationListResponse> BuildListResponseAsync(
        string? status,
        string? serviceType,
        string? search,
        DateTime? startDate,
        DateTime? endDate,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        var allBase = _db.DealCancellationRequests.AsNoTracking();

        var canonicalType = !string.IsNullOrWhiteSpace(serviceType) && !string.Equals(serviceType, "All", StringComparison.OrdinalIgnoreCase)
            ? NormalizeServiceType(serviceType)
            : null;
        if (!string.IsNullOrWhiteSpace(serviceType) &&
            !string.Equals(serviceType, "All", StringComparison.OrdinalIgnoreCase) &&
            canonicalType == null)
        {
            return new DealCancellationListResponse(
                Items: Array.Empty<DealCancellationResponse>(),
                TotalCount: 0,
                Page: page,
                PageSize: pageSize,
                Summary: new DealCancellationSummaryCounts(0, 0m, 0, 0));
        }

        var summaryBase = canonicalType != null
            ? allBase.Where(r => r.ServiceType == canonicalType)
            : allBase;

        var pendingCount = await summaryBase.CountAsync(r => r.Status == "Pending", ct);
        var pendingTotalAmount = await summaryBase
            .Where(r => r.Status == "Pending")
            .SumAsync(r => (decimal?)r.RecreditAmount, ct) ?? 0m;
        var approvedCount = await summaryBase.CountAsync(r => r.Status == "Approved", ct);
        var rejectedCount = await summaryBase.CountAsync(r => r.Status == "Rejected", ct);

        var query = summaryBase;
        var normStatus = status?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(normStatus) && normStatus != "all")
        {
            var matchedStatus = normStatus switch
            {
                "pending" => "Pending",
                "approved" => "Approved",
                "rejected" => "Rejected",
                _ => status!.Trim()
            };
            query = query.Where(r => r.Status == matchedStatus);
        }

        var (startUtc, endUtc) = BahrainTime.GetUtcRange(startDate, endDate);
        if (startUtc.HasValue)
        {
            query = normStatus is "approved" or "rejected"
                ? query.Where(r => (r.ReviewedAt ?? r.RequestedAt) >= startUtc.Value)
                : normStatus == "all"
                    ? query.Where(r => (r.Status == "Pending" ? r.RequestedAt : (r.ReviewedAt ?? r.RequestedAt)) >= startUtc.Value)
                    : query.Where(r => r.RequestedAt >= startUtc.Value);
        }

        if (endUtc.HasValue)
        {
            query = normStatus is "approved" or "rejected"
                ? query.Where(r => (r.ReviewedAt ?? r.RequestedAt) <= endUtc.Value)
                : normStatus == "all"
                    ? query.Where(r => (r.Status == "Pending" ? r.RequestedAt : (r.ReviewedAt ?? r.RequestedAt)) <= endUtc.Value)
                    : query.Where(r => r.RequestedAt <= endUtc.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(r =>
                (r.DocumentNumber != null && r.DocumentNumber.ToLower().Contains(term)) ||
                r.RecipientName.ToLower().Contains(term) ||
                (r.SalesmanName != null && r.SalesmanName.ToLower().Contains(term)) ||
                r.RequestedByName.ToLower().Contains(term) ||
                (r.Reason != null && r.Reason.ToLower().Contains(term)));
        }

        var totalCount = await query.CountAsync(ct);

        var orderedQuery = normStatus is "approved" or "rejected"
            ? query.OrderByDescending(r => r.ReviewedAt ?? r.RequestedAt).ThenByDescending(r => r.Id)
            : query.OrderByDescending(r => r.Status == "Pending")
                   .ThenByDescending(r => r.Status == "Pending" ? r.RequestedAt : (r.ReviewedAt ?? r.RequestedAt))
                   .ThenByDescending(r => r.Id);

        var items = await orderedQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        await PopulateMissingSalesmanNamesAsync(items, ct);

        return new DealCancellationListResponse(
            Items: items.Select(MapToResponse).ToList(),
            TotalCount: totalCount,
            Page: page,
            PageSize: pageSize,
            Summary: new DealCancellationSummaryCounts(
                PendingCount: pendingCount,
                PendingTotalAmount: pendingTotalAmount,
                ApprovedCount: approvedCount,
                RejectedCount: rejectedCount)
        );
    }

    [HttpGet("pending-count")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetPendingCount(CancellationToken ct)
    {
        var count = await _db.DealCancellationRequests
            .AsNoTracking()
            .CountAsync(r => r.Status == "Pending", ct);
        return Ok(new { count });
    }

    [HttpPost("{id:long}/approve")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(DealCancellationResponse), 200)]
    [ProducesResponseType(400), ProducesResponseType(404), ProducesResponseType(409)]
    public async Task<IActionResult> Approve(
        [FromRoute] long id,
        [FromBody] ReviewDealCancellationRequest? request,
        CancellationToken ct)
    {
        var entity = await _db.DealCancellationRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (entity == null)
        {
            return NotFound(new { message = $"Deal cancellation request #{id} not found." });
        }

        if (!string.Equals(entity.Status, "Pending", StringComparison.OrdinalIgnoreCase))
        {
            return Conflict(new { message = $"Request #{id} has already been {entity.Status.ToLowerInvariant()}." });
        }

        var additionalDeduction = request?.AdditionalDeduction ?? 0m;
        if (additionalDeduction < 0m)
        {
            return BadRequest(new { message = "Additional deduction cannot be negative." });
        }

        if (additionalDeduction > 0m && !string.Equals(entity.ServiceType, "Visa", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "Additional deduction is currently supported for Visa deal cancellations only." });
        }

        var maxAllowedDeduction = Math.Max(0m, entity.PayableAmount - entity.ApprovedSupplierCost);
        if (additionalDeduction > maxAllowedDeduction)
        {
            return BadRequest(new { message = $"Additional deduction ({additionalDeduction:N3} BHD) cannot exceed the remaining refundable amount ({maxAllowedDeduction:N3} BHD)." });
        }

        var adminUserId = GetCurrentUserId();
        var adminName = await ResolveUserNameAsync(adminUserId, ct);
        var effectiveReason = !string.IsNullOrWhiteSpace(request?.ReviewNote)
            ? request.ReviewNote.Trim()
            : entity.Reason;

        var execResult = await _salesClient.ExecuteDealCancelAsync(
            entity.ServiceType,
            entity.EntityId,
            adminUserId,
            effectiveReason,
            additionalDeduction,
            ct);

        if (!execResult.Success)
        {
            return StatusCode(execResult.StatusCode > 0 ? execResult.StatusCode : 500, new
            {
                message = execResult.Message ?? "Failed to recredit and cancel deal in Sales Portal."
            });
        }

        entity.Status = "Approved";
        entity.ApprovedSupplierCost = execResult.ApprovedSupplierCost;
        entity.AdditionalDeduction = execResult.AdditionalDeduction;
        entity.RecreditAmount = execResult.RecreditedAmount;
        entity.ReviewedByUserId = adminUserId;
        entity.ReviewedByName = adminName;
        entity.ReviewedAt = DateTime.UtcNow;
        entity.ReviewNote = string.IsNullOrWhiteSpace(request?.ReviewNote) ? null : request.ReviewNote.Trim();

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminUserId,
            Action = "DealCancellationApproved",
            Details = $"Approved {entity.ServiceType} #{entity.EntityId} ({entity.DocumentNumber}). Recredited {execResult.RecreditedAmount:N3} BHD (Payable {entity.PayableAmount:N3} BHD - Approved Cost {execResult.ApprovedSupplierCost:N3} BHD - Additional Deduction {execResult.AdditionalDeduction:N3} BHD) to {entity.ClientType} '{entity.RecipientName}'."
        });

        await _db.SaveChangesAsync(ct);

        try
        {
            await _assignmentService.CompleteOperationAsync(entity.ServiceType, entity.EntityId, adminUserId, ct);
        }
        catch { }

        return Ok(MapToResponse(entity));
    }

    [HttpPost("{id:long}/reject")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(DealCancellationResponse), 200)]
    [ProducesResponseType(404), ProducesResponseType(409)]
    public async Task<IActionResult> Reject(
        [FromRoute] long id,
        [FromBody] ReviewDealCancellationRequest? request,
        CancellationToken ct)
    {
        var entity = await _db.DealCancellationRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (entity == null)
        {
            return NotFound(new { message = $"Deal cancellation request #{id} not found." });
        }

        if (!string.Equals(entity.Status, "Pending", StringComparison.OrdinalIgnoreCase))
        {
            return Conflict(new { message = $"Request #{id} has already been {entity.Status.ToLowerInvariant()}." });
        }

        var adminUserId = GetCurrentUserId();
        var adminName = await ResolveUserNameAsync(adminUserId, ct);

        entity.Status = "Rejected";
        entity.ReviewedByUserId = adminUserId;
        entity.ReviewedByName = adminName;
        entity.ReviewedAt = DateTime.UtcNow;
        entity.ReviewNote = string.IsNullOrWhiteSpace(request?.ReviewNote) ? null : request.ReviewNote.Trim();

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminUserId,
            Action = "DealCancellationRejected",
            Details = $"Rejected deal cancellation for {entity.ServiceType} #{entity.EntityId} ({entity.DocumentNumber}) by {adminName}."
        });

        await _db.SaveChangesAsync(ct);

        return Ok(MapToResponse(entity));
    }

    private sealed record BookingDealSnapshot(
        string? DocumentNumber,
        string? ClientType,
        long? HeadId,
        long? AgentId,
        string RecipientName,
        string? SalesmanName,
        decimal PayableAmount,
        decimal ApprovedSupplierCost,
        string? ProcessingStatus,
        string? PaymentStatus,
        bool OperationClosed
    );

    private static decimal ComputeApprovedSupplierCost(IEnumerable<GovtFeeDetailResponse>? fees)
    {
        if (fees is null) return 0m;
        return fees
            .Where(f =>
                f.AccountsPaymentId.HasValue ||
                string.Equals(f.Status, "verified", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(f.Status, "paid", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(f.Status, "approved", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(f.Status, "posted", StringComparison.OrdinalIgnoreCase))
            .Sum(f => f.Amount);
    }

    private static BookingDealSnapshot BuildSnapshot(
        long id,
        string? docNumber,
        string? clientType,
        long? headId,
        long? agentId,
        string? headName,
        string? agentName,
        string? salesmanName,
        decimal payableAmount,
        string? processingStatus,
        string? paymentStatus,
        bool operationClosed,
        IEnumerable<GovtFeeDetailResponse>? govtFees)
    {
        var recipient = !string.IsNullOrWhiteSpace(headName)
            ? headName
            : (!string.IsNullOrWhiteSpace(agentName) ? agentName : $"Client #{id}");
        return new BookingDealSnapshot(
            docNumber,
            clientType,
            headId,
            agentId,
            recipient,
            string.IsNullOrWhiteSpace(salesmanName) ? null : salesmanName.Trim(),
            payableAmount,
            ComputeApprovedSupplierCost(govtFees),
            processingStatus,
            paymentStatus,
            operationClosed);
    }

    private async Task<BookingDealSnapshot?> LoadVisaSnapshotAsync(long id, CancellationToken ct)
    {
        var d = await _salesClient.GetVisaApplicationDetailsAsync(id, ct);
        return d == null ? null : BuildSnapshot(id, d.DocumentNumber, d.ClientType, d.HeadId, d.AgentId, d.HeadName, d.Agent, d.SalesmanName, d.PayableAmount, d.ProcessingStatus, d.PaymentStatus, d.OperationClosed, d.GovtFees);
    }

    private async Task<BookingDealSnapshot?> LoadVfsSnapshotAsync(long id, CancellationToken ct)
    {
        var d = await _salesClient.GetVfsAppointmentDetailsAsync(id, ct);
        return d == null ? null : BuildSnapshot(id, d.DocumentNumber, d.ClientType, d.HeadId, d.AgentId, d.HeadName, d.Agent, d.SalesmanName, d.PayableAmount, d.ProcessingStatus, d.PaymentStatus, d.OperationClosed, d.GovtFees);
    }

    private async Task<BookingDealSnapshot?> LoadHolidaySnapshotAsync(long id, CancellationToken ct)
    {
        var d = await _salesClient.GetHolidayPackageDetailsAsync(id, ct);
        return d == null ? null : BuildSnapshot(id, d.DocumentNumber, d.ClientType, d.HeadId, d.AgentId, d.HeadName, d.Agent, d.SalesmanName, d.PayableAmount, d.ProcessingStatus, d.PaymentStatus, d.OperationClosed, d.GovtFees);
    }

    private async Task PopulateMissingSalesmanNamesAsync(List<DealCancellationRequest> items, CancellationToken ct)
    {
        var missing = items.Where(r => string.IsNullOrWhiteSpace(r.SalesmanName)).ToList();
        if (missing.Count == 0) return;

        var keys = missing
            .Select(r => (r.ServiceType, r.EntityId))
            .Distinct()
            .ToList();

        var resolvedPairs = await Task.WhenAll(keys.Select(async k =>
        {
            try
            {
                BookingDealSnapshot? snap = k.ServiceType switch
                {
                    "Visa" => await LoadVisaSnapshotAsync(k.EntityId, ct),
                    "VFS" => await LoadVfsSnapshotAsync(k.EntityId, ct),
                    "Holiday" => await LoadHolidaySnapshotAsync(k.EntityId, ct),
                    _ => null
                };
                return (k, Name: snap?.SalesmanName);
            }
            catch
            {
                return (k, Name: (string?)null);
            }
        }));

        var nameMap = resolvedPairs
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .ToDictionary(x => x.k, x => x.Name!);

        if (nameMap.Count == 0) return;

        var updatedIds = new Dictionary<long, string>();
        foreach (var item in missing)
        {
            if (nameMap.TryGetValue((item.ServiceType, item.EntityId), out var salesmanName))
            {
                item.SalesmanName = salesmanName;
                updatedIds[item.Id] = salesmanName;
            }
        }

        if (updatedIds.Count > 0)
        {
            try
            {
                var ids = updatedIds.Keys.ToList();
                var tracked = await _db.DealCancellationRequests
                    .Where(r => ids.Contains(r.Id))
                    .ToListAsync(ct);
                foreach (var entity in tracked)
                {
                    if (updatedIds.TryGetValue(entity.Id, out var name) && string.IsNullOrWhiteSpace(entity.SalesmanName))
                    {
                        entity.SalesmanName = name;
                    }
                }
                await _db.SaveChangesAsync(ct);
            }
            catch
            {
                // Non-fatal: already populated on response items
            }
        }
    }

    private static string? NormalizeServiceType(string? serviceType)
    {
        if (string.IsNullOrWhiteSpace(serviceType)) return null;
        return serviceType.Trim().ToLowerInvariant() switch
        {
            "visa" or "visas" or "visa_application" => "Visa",
            "vfs" or "vfs_appointment" or "vfs_appointments" => "VFS",
            "holiday" or "holidays" or "holiday_package" or "holiday_packages" => "Holiday",
            _ => null
        };
    }

    private long GetCurrentUserId()
    {
        var subClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                       ?? User.FindFirst("sub")?.Value
                       ?? User.FindFirst("id")?.Value
                       ?? User.FindFirst("userId")?.Value;
        return long.TryParse(subClaim, out var userId) ? userId : 0;
    }

    private async Task<string> ResolveUserNameAsync(long userId, CancellationToken ct)
    {
        if (userId > 0)
        {
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user != null && !string.IsNullOrWhiteSpace(user.Name))
            {
                return user.Name;
            }
        }

        return User.FindFirst(ClaimTypes.Name)?.Value
               ?? User.FindFirst("name")?.Value
               ?? User.FindFirst(ClaimTypes.Email)?.Value
               ?? "Staff";
    }

    private static DealCancellationResponse MapToResponse(DealCancellationRequest r) => new(
        Id: r.Id,
        ServiceType: r.ServiceType,
        EntityId: r.EntityId,
        DocumentNumber: r.DocumentNumber,
        ClientType: r.ClientType,
        HeadId: r.HeadId,
        AgentId: r.AgentId,
        RecipientName: r.RecipientName,
        PayableAmount: r.PayableAmount,
        ApprovedSupplierCost: r.ApprovedSupplierCost,
        AdditionalDeduction: r.AdditionalDeduction,
        RecreditAmount: r.RecreditAmount,
        Reason: r.Reason,
        Status: r.Status,
        RequestedByUserId: r.RequestedByUserId,
        RequestedByName: r.RequestedByName,
        RequestedAt: r.RequestedAt,
        ReviewedByUserId: r.ReviewedByUserId,
        ReviewedByName: r.ReviewedByName,
        ReviewedAt: r.ReviewedAt,
        ReviewNote: r.ReviewNote,
        SalesmanName: r.SalesmanName
    );
}
