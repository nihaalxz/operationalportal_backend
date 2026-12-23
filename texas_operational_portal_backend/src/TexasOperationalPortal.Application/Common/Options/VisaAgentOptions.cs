using System.ComponentModel.DataAnnotations;

namespace TexasOperationalPortal.Application.Common.Options;

public sealed class VisaAgentOptions
{
    public const string SectionName = "VisaAgent";

    public bool Enabled { get; set; } = false;
    public VisaAgentOllamaOptions Ollama { get; set; } = new();
    public VisaAgentMonitoringOptions Monitoring { get; set; } = new();
    public VisaAgentSecurityOptions Security { get; set; } = new();
    public VisaReadOnlyDatabaseOptions ReadOnlyDatabase { get; set; } = new();
    public VisaInternalProjectionOptions InternalProjection { get; set; } = new();
    public VisaSalesAssistantOptions SalesAssistant { get; set; } = new();
    public VisaPortalSyncOptions PortalSync { get; set; } = new();
}

public sealed class VisaPortalSyncOptions
{
    public bool Enabled { get; set; } = false;

    [Range(1, 1440)]
    public int PollIntervalMinutes { get; set; } = 5;

    [Range(5, 1440)]
    public int PerVisaCooldownMinutes { get; set; } = 120;

    [Range(1, 100)]
    public int BatchSize { get; set; } = 15;

    [Range(0, 10000)]
    public int DelayBetweenChecksMs { get; set; } = 1000;

    public bool AutoMoveToGovtProcessing { get; set; } = true;
    public bool AutoApplyApproval { get; set; } = true;
    public bool AutoApplyPrinted { get; set; } = true;
    public bool AutoApplyRejection { get; set; } = true;

    public string? LiveCheckerBaseUrl { get; set; }
    public string? LiveCheckerApiKey { get; set; }

    [Range(10, 300)]
    public int LiveCheckerTimeoutSeconds { get; set; } = 60;

    public long SystemActorUserId { get; set; } = 0;
}

public sealed class VisaSalesAssistantOptions
{
    public bool Enabled { get; set; } = false;

    [Range(5, 180)]
    public int TimeoutSeconds { get; set; } = 60;

    [Range(500, 16000)]
    public int MaxPromptChars { get; set; } = 6000;
}

public sealed class VisaReadOnlyDatabaseOptions
{
    /// <summary>
    /// When true, self-service projection queries fail closed if ConnectionStrings:OperationalReadOnlyConnection
    /// is missing or matches the writable OperationalConnection string.
    /// </summary>
    public bool StrictReadOnlyMode { get; set; } = false;

    public string? ConnectionString { get; set; }
}

public sealed class VisaInternalProjectionOptions
{
    /// <summary>
    /// Internal shared key expected in X-SALES-KEY header. Must be supplied via environment/secrets.
    /// </summary>
    public string? ApiKey { get; set; }
}

public sealed class VisaAgentOllamaOptions
{
    [Required]
    public string BaseUrl { get; set; } = "http://localhost:11434";

    [Required]
    public string Model { get; set; } = "gemma4:e2b";

    [Range(5, 600)]
    public int TimeoutSeconds { get; set; } = 120;

    [Range(0.0, 2.0)]
    public double Temperature { get; set; } = 0.0;

    [Range(512, 32768)]
    public int ContextLength { get; set; } = 4096;

    [Range(1, 8)]
    public int MaxConcurrentRequests { get; set; } = 1;
}

public sealed class VisaAgentMonitoringOptions
{
    public bool Enabled { get; set; } = false;

    [Range(1, 1440)]
    public int IntervalMinutes { get; set; } = 5;

    [Range(1, 100)]
    public int BatchSize { get; set; } = 10;

    [Range(0, 10)]
    public int MaxRetries { get; set; } = 3;
}

public sealed class VisaAgentSecurityOptions
{
    public bool RequireHumanApproval { get; set; } = true;
    public bool AllowAutomaticVisaApproval { get; set; } = false;
    public bool AllowAutomaticVisaRejection { get; set; } = false;
}
