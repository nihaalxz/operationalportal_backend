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

    public VisaAgentHealthService(
        IVisaAiService aiService,
        IOptionsMonitor<VisaAgentOptions> optionsMonitor)
    {
        _aiService = aiService;
        _optionsMonitor = optionsMonitor;
    }

    public async Task<VisaAgentHealthResponse> GetHealthAsync(CancellationToken ct = default)
    {
        var opts = _optionsMonitor.CurrentValue;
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
                MaxConcurrentRequests: opts.Ollama.MaxConcurrentRequests
            )
        );
    }

    public Task<VisaAgentTestConnectionResponse> TestConnectionAsync(CancellationToken ct = default) =>
        _aiService.CheckConnectivityAsync(ct);
}
