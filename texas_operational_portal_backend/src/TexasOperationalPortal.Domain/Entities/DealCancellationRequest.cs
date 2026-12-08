using System;

namespace TexasOperationalPortal.Domain.Entities;

public sealed class DealCancellationRequest
{
    public long Id { get; set; }

    /// <summary>
    /// Service module: "Visa", "VFS", or "Holiday".
    /// </summary>
    public string ServiceType { get; set; } = null!;

    /// <summary>
    /// Foreign Id of booking entity in Sales Portal.
    /// </summary>
    public long EntityId { get; set; }

    /// <summary>
    /// Booking document number (e.g. TXSVISA-..., TXSVFS-..., TXSHOL-...).
    /// </summary>
    public string? DocumentNumber { get; set; }

    /// <summary>
    /// Client type on the booking: "customer" or "agent".
    /// </summary>
    public string ClientType { get; set; } = null!;

    /// <summary>
    /// Linked Customer Head ID when ClientType is customer.
    /// </summary>
    public long? HeadId { get; set; }

    /// <summary>
    /// Linked Agent ID when ClientType is agent.
    /// </summary>
    public long? AgentId { get; set; }

    /// <summary>
    /// Display name of the Head or Agent to recredit.
    /// </summary>
    public string RecipientName { get; set; } = null!;

    /// <summary>
    /// Display name of the Salesman who created the booking.
    /// </summary>
    public string? SalesmanName { get; set; }

    /// <summary>
    /// Payable sale amount on the booking.
    /// </summary>
    public decimal PayableAmount { get; set; }

    /// <summary>
    /// Total approved/paid supplier cost &amp; govt fees to deduct before recredit.
    /// </summary>
    public decimal ApprovedSupplierCost { get; set; }

    /// <summary>
    /// Additional amount deducted at Admin approval (retained as salesman profit on Visas).
    /// </summary>
    public decimal AdditionalDeduction { get; set; }

    /// <summary>
    /// Net amount recredited to the Customer Head or Agent Wallet (max(0, PayableAmount - ApprovedSupplierCost - AdditionalDeduction)).
    /// </summary>
    public decimal RecreditAmount { get; set; }

    /// <summary>
    /// Operator-supplied reason for deal cancellation.
    /// </summary>
    public string? Reason { get; set; }

    /// <summary>
    /// Workflow status: "Pending", "Approved", or "Rejected".
    /// </summary>
    public string Status { get; set; } = "Pending";

    public long RequestedByUserId { get; set; }
    public string RequestedByName { get; set; } = null!;
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;

    public long? ReviewedByUserId { get; set; }
    public string? ReviewedByName { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
}
