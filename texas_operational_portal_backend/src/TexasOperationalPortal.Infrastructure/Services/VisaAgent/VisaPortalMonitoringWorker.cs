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
    private readonly VisaPortalWorkerWakeSignal? _wakeSignal;
    private readonly SemaphoreSlim _cycleLock = new(1, 1);

    public VisaPortalMonitoringWorker(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<VisaAgentOptions> options,
        ILogger<VisaPortalMonitoringWorker> logger,
        VisaPortalWorkerWakeSignal? wakeSignal = null)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
        _wakeSignal = wakeSignal;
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
            var decision = await ResolveScheduleDecisionAsync(stoppingToken);
            if (decision.ShouldRunNow)
            {
                await RunSingleCycleSafeAsync(stoppingToken);
                decision = await ResolveScheduleDecisionAsync(stoppingToken);
            }

            var delay = ComputeNextDelay(decision, DateTime.UtcNow);
            try
            {
                if (_wakeSignal != null)
                {
                    await _wakeSignal.WaitOrStopAsync(delay, stoppingToken);
                }
                else
                {
                    await Task.Delay(delay, stoppingToken);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static TimeSpan ComputeNextDelay(VisaPortalWorkerScheduleDecision decision, DateTime nowUtc)
    {
        var delay = TimeSpan.FromMinutes(Math.Clamp(decision.PollIntervalMinutes, 1, 1440));

        if (decision.ScheduledTurnOffAtUtc.HasValue)
        {
            var untilTurnOff = decision.ScheduledTurnOffAtUtc.Value - nowUtc + TimeSpan.FromSeconds(1);
            if (untilTurnOff > TimeSpan.Zero && untilTurnOff < delay)
            {
                delay = untilTurnOff;
            }
        }

        if (decision.IsInQuietHours && decision.QuietHoursResumeAtUtc.HasValue)
        {
            var untilResume = decision.QuietHoursResumeAtUtc.Value - nowUtc + TimeSpan.FromSeconds(1);
            if (untilResume > TimeSpan.FromSeconds(15) && untilResume < TimeSpan.FromMinutes(15))
            {
                delay = untilResume;
            }
            else if (untilResume >= TimeSpan.FromMinutes(15))
            {
                delay = TimeSpan.FromMinutes(15);
            }
        }

        return delay < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delay;
    }

    private async Task<VisaPortalWorkerScheduleDecision> ResolveScheduleDecisionAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var settingsSvc = scope.ServiceProvider.GetService<IVisaAgentSettingsService>();
            if (settingsSvc != null)
            {
                return await settingsSvc.GetWorkerDecisionAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falling back to static PortalSync schedule.");
        }

        var staticOpts = _options.CurrentValue.PortalSync;
        return new VisaPortalWorkerScheduleDecision(
            ShouldRunNow: staticOpts.Enabled,
            PollIntervalMinutes: Math.Clamp(staticOpts.PollIntervalMinutes, 1, 1440),
            IsInQuietHours: false,
            ScheduledTurnOffAtUtc: null,
            QuietHoursResumeAtUtc: null);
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
