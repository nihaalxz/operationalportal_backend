using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Contracts.VisaAgent;

namespace TexasOperationalPortal.Infrastructure.Services.VisaAgent;

public sealed class VisaAgentHealthService : IVisaAgentHealthService
{
    private readonly IVisaAiService _aiService;
    private readonly IOptionsMonitor<VisaAgentOptions> _optionsMonitor;
    private readonly IVisaAgentSettingsService? _settingsService;

    public VisaAgentHealthService(
        IVisaAiService aiService,
        IOptionsMonitor<VisaAgentOptions> optionsMonitor,
        IVisaAgentSettingsService? settingsService = null)
    {
        _aiService = aiService;
        _optionsMonitor = optionsMonitor;
        _settingsService = settingsService;
    }

    public async Task<VisaAgentHealthResponse> GetHealthAsync(CancellationToken ct = default)
    {
        var opts = _settingsService != null
            ? await _settingsService.GetEffectiveOptionsAsync(ct)
            : _optionsMonitor.CurrentValue;
        var conn = await _aiService.CheckConnectivityAsync(ct);

        var status = !opts.Enabled
            ? "Disabled"
            : (conn.OllamaReachable && conn.ConfiguredModelAvailable)
                ? "Healthy"
                : "Degraded";

        return new VisaAgentHealthResponse(
            AgentEnabled: opts.Enabled,
            OllamaReachable: conn.OllamaReachable,
            ConfiguredModel: conn.ConfiguredModel,
            ConfiguredModelAvailable: conn.ConfiguredModelAvailable,
            AvailableModels: conn.AvailableModels,
            Status: status,
            Message: conn.Message,
            CheckedAtUtc: DateTime.UtcNow,
            Configuration: new VisaAgentMonitoringConfigSummaryDto(
                MonitoringEnabled: opts.Monitoring.Enabled,
                IntervalMinutes: opts.Monitoring.IntervalMinutes,
                BatchSize: opts.Monitoring.BatchSize,
                MaxRetries: opts.Monitoring.MaxRetries,
                RequireHumanApproval: opts.Security.RequireHumanApproval,
                AllowAutomaticVisaApproval: opts.Security.AllowAutomaticVisaApproval,
                AllowAutomaticVisaRejection: opts.Security.AllowAutomaticVisaRejection,
                TimeoutSeconds: opts.Ollama.TimeoutSeconds,
                ContextLength: opts.Ollama.ContextLength,
                MaxConcurrentRequests: opts.Ollama.MaxConcurrentRequests,
                PortalSyncEnabled: opts.PortalSync.Enabled,
                PortalSyncPollIntervalMinutes: opts.PortalSync.PollIntervalMinutes,
                PortalSyncCooldownMinutes: opts.PortalSync.PerVisaCooldownMinutes,
                PortalSyncBatchSize: opts.PortalSync.BatchSize,
                PortalSyncDelayMs: opts.PortalSync.DelayBetweenChecksMs,
                LiveCheckerTimeoutSeconds: opts.PortalSync.LiveCheckerTimeoutSeconds,
                AutoMoveToGovtProcessing: opts.PortalSync.AutoMoveToGovtProcessing,
                AutoApplyApproval: opts.PortalSync.AutoApplyApproval,
                AutoApplyPrinted: opts.PortalSync.AutoApplyPrinted,
                AutoApplyRejection: opts.PortalSync.AutoApplyRejection
            )
        );
    }

    public async Task<VisaAgentTestConnectionResponse> TestConnectionAsync(CancellationToken ct = default)
    {
        var res = await _aiService.CheckConnectivityAsync(ct);
        if (_settingsService == null)
        {
            return res;
        }

        var opts = await _settingsService.GetEffectiveOptionsAsync(ct);
        return res with { AgentEnabled = opts.Enabled };
    }
}
