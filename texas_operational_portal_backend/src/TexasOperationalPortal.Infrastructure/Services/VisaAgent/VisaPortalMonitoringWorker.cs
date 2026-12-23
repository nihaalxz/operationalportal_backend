using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Application.Features.VisaAgent;

namespace TexasOperationalPortal.Infrastructure.Services.VisaAgent;

public sealed class VisaPortalMonitoringWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<VisaAgentOptions> _options;
    private readonly ILogger<VisaPortalMonitoringWorker> _logger;
    private readonly SemaphoreSlim _cycleLock = new(1, 1);

    public VisaPortalMonitoringWorker(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<VisaAgentOptions> options,
        ILogger<VisaPortalMonitoringWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Initial settle delay so app startup finishes before first poll
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var opts = _options.CurrentValue.PortalSync;
            if (opts.Enabled)
            {
                await RunSingleCycleSafeAsync(stoppingToken);
            }

            var delayMinutes = Math.Clamp(opts.PollIntervalMinutes, 1, 1440);
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(delayMinutes), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunSingleCycleSafeAsync(CancellationToken ct)
    {
        if (!await _cycleLock.WaitAsync(0, ct))
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var syncService = scope.ServiceProvider.GetRequiredService<IVisaPortalSyncService>();
            var result = await syncService.RunDueBatchAsync(null, null, ct);
            if (result.CheckedCount > 0)
            {
                _logger.LogInformation("VisaPortalMonitoringWorker cycle: {Summary}", result.SummaryMessage);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Expected during shutdown
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "VisaPortalMonitoringWorker cycle encountered an error.");
        }
        finally
        {
            _cycleLock.Release();
        }
    }
}
