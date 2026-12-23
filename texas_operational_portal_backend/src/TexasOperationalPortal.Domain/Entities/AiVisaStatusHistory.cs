using System;

namespace TexasOperationalPortal.Domain.Entities;

public sealed class AiVisaStatusHistory
{
    public long Id { get; set; }
    public string ServiceType { get; set; } = "Visa";
    public long EntityId { get; set; }
    public long? ApplicantId { get; set; }
    public string? PreviousStatus { get; set; }
    public string NewStatus { get; set; } = null!;
    public string SourceType { get; set; } = null!;
    public long? SourceId { get; set; }
    public string VerificationStatus { get; set; } = "Unverified";
    public DateTime? VerifiedAtUtc { get; set; }
    public long? VerifiedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string? Remarks { get; set; }

    public AiVisaAgentSource? Source { get; set; }
}
