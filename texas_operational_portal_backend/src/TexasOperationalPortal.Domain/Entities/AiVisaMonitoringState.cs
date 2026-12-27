using System;

namespace TexasOperationalPortal.Domain.Entities;

public sealed class AiVisaMonitoringState
{
    public long Id { get; set; }
    public string ServiceType { get; set; } = "Visa";
    public long EntityId { get; set; }
    public long? ApplicantId { get; set; }
    public string? GovernmentStatus { get; set; }
    public string? GovernmentStatusSource { get; set; }
    public DateTime? LastSuccessfulCheckAtUtc { get; set; }
    public DateTime? LastAttemptAtUtc { get; set; }
    public DateTime? NextCheckAtUtc { get; set; }
    public bool MonitoringEnabled { get; set; } = false;
    public bool RequiresManualReview { get; set; } = false;
    public int ConsecutiveFailures { get; set; }
    public string? LastFailureOutcome { get; set; }
    public string? LastFailureMessage { get; set; }
    public byte[] RowVersion { get; set; } = new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 };
}
