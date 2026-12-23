using System;

namespace TexasOperationalPortal.Domain.Entities;

public sealed class AiVisaAgentAction
{
    public long Id { get; set; }
    public long RunId { get; set; }
    public string ServiceType { get; set; } = "Visa";
    public long EntityId { get; set; }
    public long? ApplicantId { get; set; }
    public string ActionType { get; set; } = null!;
    public string ProposedValue { get; set; } = null!;
    public string? PreviousValue { get; set; }
    public decimal ConfidenceScore { get; set; }
    public long? SourceId { get; set; }
    public string Status { get; set; } = "Pending";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ReviewedAtUtc { get; set; }
    public long? ReviewedByUserId { get; set; }
    public string? ReviewRemarks { get; set; }
    public string IdempotencyKey { get; set; } = null!;
    public byte[] RowVersion { get; set; } = new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 };

    public AiVisaAgentRun Run { get; set; } = null!;
    public AiVisaAgentSource? Source { get; set; }
}
