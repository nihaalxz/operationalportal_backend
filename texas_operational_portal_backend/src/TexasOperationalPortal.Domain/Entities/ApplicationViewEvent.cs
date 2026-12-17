using System;

namespace TexasOperationalPortal.Domain.Entities;

public sealed class ApplicationViewEvent
{
    public long Id { get; set; }
    public long SummaryId { get; set; }

    public string ServiceType { get; set; } = null!;
    public long EntityId { get; set; }
    public long ViewerUserId { get; set; }
    public string ViewerName { get; set; } = null!;
    public string ViewerRole { get; set; } = null!;

    public string? DocumentNumber { get; set; }
    public string? CustomerName { get; set; }
    public string? ProcessingStatusAtView { get; set; }
    public string EventType { get; set; } = "PageView";

    public DateTime ViewedAtUtc { get; set; } = DateTime.UtcNow;

    public ApplicationViewSummary Summary { get; set; } = null!;
}
