using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Contracts.VisaAgent;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Services.VisaAgent;

public sealed class VisaPortalWorkerWakeSignal
{
    private readonly object _lock = new();
    private CancellationTokenSource _cts = new();

    public void NotifyChanged()
    {
        CancellationTokenSource oldCts;
        lock (_lock)
        {
            oldCts = _cts;
            _cts = new CancellationTokenSource();
        }

        try
        {
            oldCts.Cancel();
        }
        catch
        {
            // Ignore cancellation race
        }
        finally
        {
            oldCts.Dispose();
        }
    }

    public async Task WaitOrStopAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        CancellationToken wakeupToken;
        lock (_lock)
        {
            wakeupToken = _cts.Token;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, wakeupToken);
        try
        {
            await Task.Delay(delay, linked.Token);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // Config changed: wake early cleanly without aborting the worker
        }
    }
}

public sealed class VisaAgentSettingsService : IVisaAgentSettingsService
{
    private static readonly TimeSpan BahrainUtcOffset = TimeSpan.FromHours(3);

    private readonly IOperationalDbContext _db;
    private readonly IOptionsMonitor<VisaAgentOptions> _baseOptions;
    private readonly VisaPortalWorkerWakeSignal? _wakeSignal;
    private readonly Func<DateTime> _utcNow;

    public VisaAgentSettingsService(
        IOperationalDbContext db,
        IOptionsMonitor<VisaAgentOptions> baseOptions,
        VisaPortalWorkerWakeSignal? wakeSignal = null,
        Func<DateTime>? utcNowProvider = null)
    {
        _db = db;
        _baseOptions = baseOptions;
        _wakeSignal = wakeSignal;
        _utcNow = utcNowProvider ?? (() => DateTime.UtcNow);
    }

    public async Task<VisaAgentOptions> GetEffectiveOptionsAsync(CancellationToken ct = default)
    {
        var nowUtc = _utcNow();
        var baseOpts = CloneOptions(_baseOptions.CurrentValue);
        var row = await LoadAndEnforceDueTurnOffAsync(nowUtc, ct);

        if (row == null)
        {
            return baseOpts;
        }

        ApplyRowToOptions(row, baseOpts);
        return baseOpts;
    }

    public async Task<VisaAgentSettingsResponse> GetSettingsAsync(CancellationToken ct = default)
    {
        var nowUtc = _utcNow();
        var baseOpts = CloneOptions(_baseOptions.CurrentValue);
        var row = await LoadAndEnforceDueTurnOffAsync(nowUtc, ct);

        if (row == null)
        {
            return MapResponse(baseOpts, row: null, nowUtc, isCustomized: false, updatedAtUtc: null, updatedByUserId: null);
        }

        ApplyRowToOptions(row, baseOpts);
        return MapResponse(
            baseOpts,
            row,
            nowUtc,
            isCustomized: true,
            updatedAtUtc: DateTime.SpecifyKind(row.UpdatedAtUtc, DateTimeKind.Utc),
            updatedByUserId: row.UpdatedByUserId);
    }

    public async Task<VisaPortalWorkerScheduleDecision> GetWorkerDecisionAsync(CancellationToken ct = default)
    {
        var nowUtc = _utcNow();
        var baseOpts = CloneOptions(_baseOptions.CurrentValue);
        var row = await LoadAndEnforceDueTurnOffAsync(nowUtc, ct);

        if (row != null)
        {
            ApplyRowToOptions(row, baseOpts);
        }

        var (inQuiet, resumeUtc) = EvaluateQuietHours(
            row?.DailyQuietHoursEnabled ?? false,
            row?.QuietHoursStartBahrain,
            row?.QuietHoursEndBahrain,
            nowUtc);

        var scheduledOffUtc = row?.ScheduledTurnOffAtUtc is DateTime sched
            ? DateTime.SpecifyKind(sched, DateTimeKind.Utc)
            : (DateTime?)null;

        var shouldRun = baseOpts.PortalSync.Enabled && !inQuiet;
        return new VisaPortalWorkerScheduleDecision(
            ShouldRunNow: shouldRun,
            PollIntervalMinutes: Math.Clamp(baseOpts.PortalSync.PollIntervalMinutes, 1, 1440),
            IsInQuietHours: inQuiet,
            ScheduledTurnOffAtUtc: scheduledOffUtc,
            QuietHoursResumeAtUtc: resumeUtc);
    }

    public async Task<VisaAgentSettingsResponse> UpdateSettingsAsync(
        UpdateVisaAgentSettingsRequest request,
        long? updatedByUserId,
        CancellationToken ct = default)
    {
        var nowUtc = _utcNow();
        var normalizedTurnOffUtc = NormalizeOptionalUtc(request.ScheduledTurnOffAtUtc);
        if (request.PortalSyncEnabled && normalizedTurnOffUtc.HasValue && normalizedTurnOffUtc.Value <= nowUtc)
        {
            throw new ArgumentException("Scheduled turn-off time must be in the future.");
        }

        var (cleanStart, cleanEnd) = ValidateAndNormalizeQuietHours(
            request.DailyQuietHoursEnabled,
            request.QuietHoursStartBahrain,
            request.QuietHoursEndBahrain);

        var row = await _db.VisaAgentSettings
            .OrderBy(s => s.Id)
            .FirstOrDefaultAsync(ct);

        if (row == null)
        {
            row = new AiVisaAgentSettings();
            _db.VisaAgentSettings.Add(row);
        }

        row.PortalSyncEnabled = request.PortalSyncEnabled;
        row.PollIntervalMinutes = Math.Clamp(request.PollIntervalMinutes, 1, 1440);
        row.PerVisaCooldownMinutes = Math.Clamp(request.PerVisaCooldownMinutes, 5, 1440);
        row.PortalSyncBatchSize = Math.Clamp(request.BatchSize, 1, 100);
        row.DelayBetweenChecksMs = Math.Clamp(request.DelayBetweenChecksMs, 0, 10000);
        row.LiveCheckerTimeoutSeconds = Math.Clamp(request.LiveCheckerTimeoutSeconds, 10, 300);

        row.AutoMoveToGovtProcessing = request.AutoMoveToGovtProcessing;
        row.AutoApplyApproval = request.AutoApplyApproval;
        row.AutoApplyPrinted = request.AutoApplyPrinted;
        row.AutoApplyRejection = request.AutoApplyRejection;

        row.AgentEnabled = request.AgentEnabled;
        row.OllamaTimeoutSeconds = Math.Clamp(request.OllamaTimeoutSeconds, 5, 600);
        row.OllamaContextLength = Math.Clamp(request.OllamaContextLength, 512, 32768);
        row.OllamaMaxConcurrentRequests = Math.Clamp(request.OllamaMaxConcurrentRequests, 1, 8);
        row.MonitoringMaxRetries = Math.Clamp(request.MonitoringMaxRetries, 0, 10);

        row.ScheduledTurnOffAtUtc = request.PortalSyncEnabled ? normalizedTurnOffUtc : null;
        row.DailyQuietHoursEnabled = request.DailyQuietHoursEnabled;
        row.QuietHoursStartBahrain = cleanStart;
        row.QuietHoursEndBahrain = cleanEnd;

        row.UpdatedAtUtc = nowUtc;
        row.UpdatedByUserId = updatedByUserId > 0 ? updatedByUserId : null;

        await _db.SaveChangesAsync(ct);
        _wakeSignal?.NotifyChanged();

        var effective = CloneOptions(_baseOptions.CurrentValue);
        ApplyRowToOptions(row, effective);

        return MapResponse(
            effective,
            row,
            nowUtc,
            isCustomized: true,
            updatedAtUtc: DateTime.SpecifyKind(row.UpdatedAtUtc, DateTimeKind.Utc),
            updatedByUserId: row.UpdatedByUserId);
    }

    public async Task<VisaAgentSettingsResponse> SetTrackingStateAsync(
        bool enabled,
        DateTime? scheduledTurnOffAtUtc,
        bool preserveScheduledTurnOff,
        long? updatedByUserId,
        CancellationToken ct = default)
    {
        var nowUtc = _utcNow();
        var normalizedTurnOffUtc = NormalizeOptionalUtc(scheduledTurnOffAtUtc);
        if (enabled && normalizedTurnOffUtc.HasValue && normalizedTurnOffUtc.Value <= nowUtc)
        {
            throw new ArgumentException("Scheduled turn-off time must be in the future.");
        }

        var row = await _db.VisaAgentSettings
            .OrderBy(s => s.Id)
            .FirstOrDefaultAsync(ct);

        if (row == null)
        {
            var baseOpts = _baseOptions.CurrentValue;
            row = new AiVisaAgentSettings
            {
                PollIntervalMinutes = baseOpts.PortalSync.PollIntervalMinutes,
                PerVisaCooldownMinutes = baseOpts.PortalSync.PerVisaCooldownMinutes,
                PortalSyncBatchSize = baseOpts.PortalSync.BatchSize,
                DelayBetweenChecksMs = baseOpts.PortalSync.DelayBetweenChecksMs,
                LiveCheckerTimeoutSeconds = baseOpts.PortalSync.LiveCheckerTimeoutSeconds,
                AutoMoveToGovtProcessing = baseOpts.PortalSync.AutoMoveToGovtProcessing,
                AutoApplyApproval = baseOpts.PortalSync.AutoApplyApproval,
                AutoApplyPrinted = baseOpts.PortalSync.AutoApplyPrinted,
                AutoApplyRejection = baseOpts.PortalSync.AutoApplyRejection,
                AgentEnabled = baseOpts.Enabled,
                OllamaTimeoutSeconds = baseOpts.Ollama.TimeoutSeconds,
                OllamaContextLength = baseOpts.Ollama.ContextLength,
                OllamaMaxConcurrentRequests = baseOpts.Ollama.MaxConcurrentRequests,
                MonitoringMaxRetries = baseOpts.Monitoring.MaxRetries
            };
            _db.VisaAgentSettings.Add(row);
        }

        row.PortalSyncEnabled = enabled;
        if (!enabled)
        {
            row.ScheduledTurnOffAtUtc = null;
        }
        else if (!preserveScheduledTurnOff)
        {
            row.ScheduledTurnOffAtUtc = normalizedTurnOffUtc;
        }
        else if (row.ScheduledTurnOffAtUtc.HasValue &&
                 DateTime.SpecifyKind(row.ScheduledTurnOffAtUtc.Value, DateTimeKind.Utc) <= nowUtc)
        {
            row.ScheduledTurnOffAtUtc = null;
        }

        row.UpdatedAtUtc = nowUtc;
        row.UpdatedByUserId = updatedByUserId > 0 ? updatedByUserId : null;

        await _db.SaveChangesAsync(ct);
        _wakeSignal?.NotifyChanged();

        var effective = CloneOptions(_baseOptions.CurrentValue);
        ApplyRowToOptions(row, effective);

        return MapResponse(
            effective,
            row,
            nowUtc,
            isCustomized: true,
            updatedAtUtc: DateTime.SpecifyKind(row.UpdatedAtUtc, DateTimeKind.Utc),
            updatedByUserId: row.UpdatedByUserId);
    }

    public async Task<VisaAgentSettingsResponse> ResetToDefaultsAsync(
        long? updatedByUserId,
        CancellationToken ct = default)
    {
        var nowUtc = _utcNow();
        var rows = await _db.VisaAgentSettings.ToListAsync(ct);
        if (rows.Count > 0)
        {
            _db.VisaAgentSettings.RemoveRange(rows);
            await _db.SaveChangesAsync(ct);
            _wakeSignal?.NotifyChanged();
        }

        var baseOpts = CloneOptions(_baseOptions.CurrentValue);
        return MapResponse(
            baseOpts,
            row: null,
            nowUtc,
            isCustomized: false,
            updatedAtUtc: nowUtc,
            updatedByUserId: updatedByUserId > 0 ? updatedByUserId : null);
    }

    private async Task<AiVisaAgentSettings?> LoadAndEnforceDueTurnOffAsync(DateTime nowUtc, CancellationToken ct)
    {
        var row = await _db.VisaAgentSettings
            .AsNoTracking()
            .OrderBy(s => s.Id)
            .FirstOrDefaultAsync(ct);

        if (row == null)
        {
            return null;
        }

        if (row.ScheduledTurnOffAtUtc.HasValue &&
            DateTime.SpecifyKind(row.ScheduledTurnOffAtUtc.Value, DateTimeKind.Utc) <= nowUtc)
        {
            var tracked = await _db.VisaAgentSettings
                .OrderBy(s => s.Id)
                .FirstOrDefaultAsync(ct);

            if (tracked != null &&
                tracked.ScheduledTurnOffAtUtc.HasValue &&
                DateTime.SpecifyKind(tracked.ScheduledTurnOffAtUtc.Value, DateTimeKind.Utc) <= nowUtc)
            {
                tracked.PortalSyncEnabled = false;
                tracked.ScheduledTurnOffAtUtc = null;
                tracked.UpdatedAtUtc = nowUtc;
                await _db.SaveChangesAsync(ct);
                return tracked;
            }
        }

        return row;
    }

    internal static (bool InQuietHours, DateTime? ResumeAtUtc) EvaluateQuietHours(
        bool enabled,
        string? startStr,
        string? endStr,
        DateTime nowUtc)
    {
        if (!enabled ||
            !TryParseTimeOfDay(startStr, out var start) ||
            !TryParseTimeOfDay(endStr, out var end) ||
            start == end)
        {
            return (false, null);
        }

        var utcTime = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        var bahrainNow = utcTime.Add(BahrainUtcOffset);
        var current = TimeOnly.FromDateTime(bahrainNow);

        if (start < end)
        {
            if (current >= start && current < end)
            {
                var resumeBahrain = bahrainNow.Date.Add(end.ToTimeSpan());
                return (true, DateTime.SpecifyKind(resumeBahrain.Subtract(BahrainUtcOffset), DateTimeKind.Utc));
            }
            return (false, null);
        }

        // Overnight window (e.g., 18:00 to 08:00)
        if (current >= start || current < end)
        {
            var resumeDate = current >= start ? bahrainNow.Date.AddDays(1) : bahrainNow.Date;
            var resumeBahrain = resumeDate.Add(end.ToTimeSpan());
            return (true, DateTime.SpecifyKind(resumeBahrain.Subtract(BahrainUtcOffset), DateTimeKind.Utc));
        }

        return (false, null);
    }

    private static (string? Start, string? End) ValidateAndNormalizeQuietHours(
        bool enabled,
        string? startStr,
        string? endStr)
    {
        var hasStart = TryParseTimeOfDay(startStr, out var start);
        var hasEnd = TryParseTimeOfDay(endStr, out var end);

        if (enabled)
        {
            if (!hasStart || !hasEnd)
            {
                throw new ArgumentException("Please set both the daily turn-off time and turn-on time.");
            }

            if (start == end)
            {
                throw new ArgumentException("Daily turn-off time and turn-on time cannot be the same.");
            }
        }

        return (
            hasStart ? start.ToString("HH:mm", CultureInfo.InvariantCulture) : "18:00",
            hasEnd ? end.ToString("HH:mm", CultureInfo.InvariantCulture) : "08:00");
    }

    private static bool TryParseTimeOfDay(string? value, out TimeOnly time)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            var trimmed = value.Trim();
            if (TimeOnly.TryParseExact(trimmed, new[] { "HH:mm", "H:mm", "HH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
            {
                return true;
            }
        }

        time = default;
        return false;
    }

    private static DateTime? NormalizeOptionalUtc(DateTime? value)
    {
        if (!value.HasValue) return null;
        return value.Value.Kind switch
        {
            DateTimeKind.Utc => value.Value,
            DateTimeKind.Local => value.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
        };
    }

    private static void ApplyRowToOptions(AiVisaAgentSettings row, VisaAgentOptions opts)
    {
        opts.Enabled = row.AgentEnabled;
        opts.Ollama.TimeoutSeconds = Math.Clamp(row.OllamaTimeoutSeconds, 5, 600);
        opts.Ollama.ContextLength = Math.Clamp(row.OllamaContextLength, 512, 32768);
        opts.Ollama.MaxConcurrentRequests = Math.Clamp(row.OllamaMaxConcurrentRequests, 1, 8);
        opts.Monitoring.MaxRetries = Math.Clamp(row.MonitoringMaxRetries, 0, 10);

        opts.PortalSync.Enabled = row.PortalSyncEnabled;
        opts.PortalSync.PollIntervalMinutes = Math.Clamp(row.PollIntervalMinutes, 1, 1440);
        opts.PortalSync.PerVisaCooldownMinutes = Math.Clamp(row.PerVisaCooldownMinutes, 5, 1440);
        opts.PortalSync.BatchSize = Math.Clamp(row.PortalSyncBatchSize, 1, 100);
        opts.PortalSync.DelayBetweenChecksMs = Math.Clamp(row.DelayBetweenChecksMs, 0, 10000);
        opts.PortalSync.LiveCheckerTimeoutSeconds = Math.Clamp(row.LiveCheckerTimeoutSeconds, 10, 300);

        opts.PortalSync.AutoMoveToGovtProcessing = row.AutoMoveToGovtProcessing;
        opts.PortalSync.AutoApplyApproval = row.AutoApplyApproval;
        opts.PortalSync.AutoApplyPrinted = row.AutoApplyPrinted;
        opts.PortalSync.AutoApplyRejection = row.AutoApplyRejection;
    }

    private static VisaAgentSettingsResponse MapResponse(
        VisaAgentOptions opts,
        AiVisaAgentSettings? row,
        DateTime nowUtc,
        bool isCustomized,
        DateTime? updatedAtUtc,
        long? updatedByUserId)
    {
        var dailyQuietEnabled = row?.DailyQuietHoursEnabled ?? false;
        var quietStart = row?.QuietHoursStartBahrain ?? "18:00";
        var quietEnd = row?.QuietHoursEndBahrain ?? "08:00";
        var (inQuiet, resumeUtc) = EvaluateQuietHours(dailyQuietEnabled, quietStart, quietEnd, nowUtc);
        var scheduledTurnOff = row?.ScheduledTurnOffAtUtc is DateTime s
            ? DateTime.SpecifyKind(s, DateTimeKind.Utc)
            : (DateTime?)null;

        return new VisaAgentSettingsResponse(
            PortalSyncEnabled: opts.PortalSync.Enabled,
            PollIntervalMinutes: opts.PortalSync.PollIntervalMinutes,
            PerVisaCooldownMinutes: opts.PortalSync.PerVisaCooldownMinutes,
            BatchSize: opts.PortalSync.BatchSize,
            DelayBetweenChecksMs: opts.PortalSync.DelayBetweenChecksMs,
            LiveCheckerTimeoutSeconds: opts.PortalSync.LiveCheckerTimeoutSeconds,
            AutoMoveToGovtProcessing: opts.PortalSync.AutoMoveToGovtProcessing,
            AutoApplyApproval: opts.PortalSync.AutoApplyApproval,
            AutoApplyPrinted: opts.PortalSync.AutoApplyPrinted,
            AutoApplyRejection: opts.PortalSync.AutoApplyRejection,
            AgentEnabled: opts.Enabled,
            OllamaTimeoutSeconds: opts.Ollama.TimeoutSeconds,
            OllamaContextLength: opts.Ollama.ContextLength,
            OllamaMaxConcurrentRequests: opts.Ollama.MaxConcurrentRequests,
            MonitoringMaxRetries: opts.Monitoring.MaxRetries,
            IsCustomized: isCustomized,
            UpdatedAtUtc: updatedAtUtc,
            UpdatedByUserId: updatedByUserId,
            ScheduledTurnOffAtUtc: scheduledTurnOff,
            DailyQuietHoursEnabled: dailyQuietEnabled,
            QuietHoursStartBahrain: quietStart,
            QuietHoursEndBahrain: quietEnd,
            IsCurrentlyInQuietHours: inQuiet,
            QuietHoursResumeAtUtc: resumeUtc,
            IsEffectivelyPaused: !opts.PortalSync.Enabled || inQuiet
        );
    }

    private static VisaAgentOptions CloneOptions(VisaAgentOptions src) => new()
    {
        Enabled = src.Enabled,
        Ollama = new VisaAgentOllamaOptions
        {
            BaseUrl = src.Ollama.BaseUrl,
            Model = src.Ollama.Model,
            TimeoutSeconds = src.Ollama.TimeoutSeconds,
            Temperature = src.Ollama.Temperature,
            ContextLength = src.Ollama.ContextLength,
            MaxConcurrentRequests = src.Ollama.MaxConcurrentRequests
        },
        Monitoring = new VisaAgentMonitoringOptions
        {
            Enabled = src.Monitoring.Enabled,
            IntervalMinutes = src.Monitoring.IntervalMinutes,
            BatchSize = src.Monitoring.BatchSize,
            MaxRetries = src.Monitoring.MaxRetries
        },
        Security = new VisaAgentSecurityOptions
        {
            RequireHumanApproval = src.Security.RequireHumanApproval,
            AllowAutomaticVisaApproval = src.Security.AllowAutomaticVisaApproval,
            AllowAutomaticVisaRejection = src.Security.AllowAutomaticVisaRejection
        },
        ReadOnlyDatabase = new VisaReadOnlyDatabaseOptions
        {
            StrictReadOnlyMode = src.ReadOnlyDatabase.StrictReadOnlyMode,
            ConnectionString = src.ReadOnlyDatabase.ConnectionString
        },
        InternalProjection = new VisaInternalProjectionOptions
        {
            ApiKey = src.InternalProjection.ApiKey
        },
        SalesAssistant = new VisaSalesAssistantOptions
        {
            Enabled = src.SalesAssistant.Enabled,
            TimeoutSeconds = src.SalesAssistant.TimeoutSeconds,
            MaxPromptChars = src.SalesAssistant.MaxPromptChars
        },
        PortalSync = new VisaPortalSyncOptions
        {
            Enabled = src.PortalSync.Enabled,
            PollIntervalMinutes = src.PortalSync.PollIntervalMinutes,
            PerVisaCooldownMinutes = src.PortalSync.PerVisaCooldownMinutes,
            BatchSize = src.PortalSync.BatchSize,
            DelayBetweenChecksMs = src.PortalSync.DelayBetweenChecksMs,
            AutoMoveToGovtProcessing = src.PortalSync.AutoMoveToGovtProcessing,
            AutoApplyApproval = src.PortalSync.AutoApplyApproval,
            AutoApplyPrinted = src.PortalSync.AutoApplyPrinted,
            AutoApplyRejection = src.PortalSync.AutoApplyRejection,
            LiveCheckerBaseUrl = src.PortalSync.LiveCheckerBaseUrl,
            LiveCheckerApiKey = src.PortalSync.LiveCheckerApiKey,
            LiveCheckerTimeoutSeconds = src.PortalSync.LiveCheckerTimeoutSeconds,
            SystemActorUserId = src.PortalSync.SystemActorUserId
        }
    };
}
