using System;

namespace TexasOperationalPortal.Domain.Entities;

public sealed class AiVisaAgentSource
{
    public long Id { get; set; }
    public string SourceType { get; set; } = null!;
    public long? MailboxAccountId { get; set; }
    public string? ExternalMessageId { get; set; }
    public string? ExternalAttachmentId { get; set; }
    public string ContentHash { get; set; } = null!;
    public string DedupKey { get; set; } = null!;
    public string ProcessingStatus { get; set; } = "Received";
    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAtUtc { get; set; }
    public int RetryCount { get; set; }
    public string? ErrorSummary { get; set; }
}
