using System;
using System.Collections.Generic;

namespace TexasOperationalPortal.Domain.Entities;

public sealed class AiVisaAgentRun
{
    public long Id { get; set; }
    public string RunType { get; set; } = null!;
    public string Status { get; set; } = "Running";
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAtUtc { get; set; }
    public long? DurationMs { get; set; }
    public int ProcessedCount { get; set; }
    public int SuccessfulCount { get; set; }
    public int FailedCount { get; set; }
    public string? ErrorSummary { get; set; }
    public long? TriggeredByUserId { get; set; }
    public string CorrelationId { get; set; } = null!;

    public ICollection<AiVisaAgentAction> Actions { get; set; } = new List<AiVisaAgentAction>();
}
