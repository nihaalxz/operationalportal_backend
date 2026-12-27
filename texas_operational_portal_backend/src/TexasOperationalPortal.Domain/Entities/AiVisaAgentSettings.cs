using System;

namespace TexasOperationalPortal.Domain.Entities;

public sealed class AiVisaAgentSettings
{
    public long Id { get; set; }

    public bool PortalSyncEnabled { get; set; }
    public int PollIntervalMinutes { get; set; } = 5;
    public int PerVisaCooldownMinutes { get; set; } = 120;
    public int PortalSyncBatchSize { get; set; } = 15;
    public int DelayBetweenChecksMs { get; set; } = 1000;
    public int LiveCheckerTimeoutSeconds { get; set; } = 60;

    public bool AutoMoveToGovtProcessing { get; set; } = true;
    public bool AutoApplyApproval { get; set; } = true;
    public bool AutoApplyPrinted { get; set; } = true;
    public bool AutoApplyRejection { get; set; } = true;

    public bool AgentEnabled { get; set; }
    public int OllamaTimeoutSeconds { get; set; } = 120;
    public int OllamaContextLength { get; set; } = 4096;
    public int OllamaMaxConcurrentRequests { get; set; } = 1;
    public int MonitoringMaxRetries { get; set; } = 3;

    public DateTime? ScheduledTurnOffAtUtc { get; set; }
    public bool DailyQuietHoursEnabled { get; set; }
    public string? QuietHoursStartBahrain { get; set; }
    public string? QuietHoursEndBahrain { get; set; }

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public long? UpdatedByUserId { get; set; }
}
