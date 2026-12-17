using System;
using System.Collections.Generic;

namespace TexasOperationalPortal.Domain.Entities;

public sealed class ApplicationViewSummary
{
    public long Id { get; set; }

    /// <summary>
    /// Normalized service module: "Visa", "VFS", or "Holiday".
    /// </summary>
    public string ServiceType { get; set; } = null!;

    /// <summary>
    /// Foreign booking entity ID in Sales Portal.
    /// </summary>
    public long EntityId { get; set; }

    public string? DocumentNumber { get; set; }
    public string? CustomerName { get; set; }
    public string? LastProcessingStatus { get; set; }

    public long ViewerUserId { get; set; }
    public string ViewerName { get; set; } = null!;
    public string ViewerRole { get; set; } = null!;

    public int VisitCount { get; set; } = 1;
    public int PortalCheckCount { get; set; } = 0;
    public DateTime FirstViewedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastViewedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastPortalCheckedAtUtc { get; set; }

    public OperationalUser ViewerUser { get; set; } = null!;
    public ICollection<ApplicationViewEvent> Events { get; set; } = new List<ApplicationViewEvent>();
}
