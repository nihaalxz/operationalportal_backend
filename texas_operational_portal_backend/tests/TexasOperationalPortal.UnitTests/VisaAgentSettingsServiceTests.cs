using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Contracts.VisaAgent;
using TexasOperationalPortal.Infrastructure.Persistence;
using TexasOperationalPortal.Infrastructure.Services.VisaAgent;
using Xunit;

namespace TexasOperationalPortal.UnitTests;

public sealed class VisaAgentSettingsServiceTests
{
    private sealed class TestOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T>
    {
        public T CurrentValue => currentValue;
        public T Get(string? name) => currentValue;
        public IDisposable OnChange(Action<T, string?> listener) => NoopDisposable.Instance;

        private sealed class NoopDisposable : IDisposable
        {
            public static readonly NoopDisposable Instance = new();
            public void Dispose() { }
        }
    }

    private static OperationalDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<OperationalDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        return new OperationalDbContext(options);
    }

    [Fact]
    public async Task GetSettingsAsync_WhenNoRowExists_ReturnsAppSettingsDefaults()
    {
        using var db = CreateDbContext();
        var baseOpts = new TestOptionsMonitor<VisaAgentOptions>(new VisaAgentOptions
        {
            Enabled = false,
            PortalSync = new VisaPortalSyncOptions
            {
                Enabled = true,
                PollIntervalMinutes = 7,
                PerVisaCooldownMinutes = 90,
                BatchSize = 25,
                DelayBetweenChecksMs = 500,
                LiveCheckerTimeoutSeconds = 45
            }
        });

        var sut = new VisaAgentSettingsService(db, baseOpts);
        var res = await sut.GetSettingsAsync();

        Assert.False(res.IsCustomized);
        Assert.True(res.PortalSyncEnabled);
        Assert.Equal(7, res.PollIntervalMinutes);
        Assert.Equal(90, res.PerVisaCooldownMinutes);
        Assert.Equal(25, res.BatchSize);
        Assert.Equal(500, res.DelayBetweenChecksMs);
        Assert.Equal(45, res.LiveCheckerTimeoutSeconds);
    }

    [Fact]
    public async Task UpdateAndResetSettingsAsync_PersistsOverridesAndWakesWorkerSignal()
    {
        using var db = CreateDbContext();
        var baseOpts = new TestOptionsMonitor<VisaAgentOptions>(new VisaAgentOptions());
        var signal = new VisaPortalWorkerWakeSignal();

        var sut = new VisaAgentSettingsService(db, baseOpts, signal);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var waitTask = signal.WaitOrStopAsync(TimeSpan.FromMinutes(30), cts.Token);

        var updated = await sut.UpdateSettingsAsync(new UpdateVisaAgentSettingsRequest
        {
            PortalSyncEnabled = true,
            PollIntervalMinutes = 12,
            PerVisaCooldownMinutes = 180,
            BatchSize = 40,
            DelayBetweenChecksMs = 1500,
            LiveCheckerTimeoutSeconds = 75,
            AutoMoveToGovtProcessing = false,
            AutoApplyApproval = true,
            AutoApplyPrinted = false,
            AutoApplyRejection = true,
            AgentEnabled = true,
            OllamaTimeoutSeconds = 90,
            OllamaContextLength = 8192,
            OllamaMaxConcurrentRequests = 2,
            MonitoringMaxRetries = 5
        }, updatedByUserId: 99);

        await waitTask; // Must complete promptly when NotifyChanged fires

        Assert.True(updated.IsCustomized);
        Assert.True(updated.PortalSyncEnabled);
        Assert.Equal(12, updated.PollIntervalMinutes);
        Assert.Equal(180, updated.PerVisaCooldownMinutes);
        Assert.Equal(40, updated.BatchSize);
        Assert.Equal(1500, updated.DelayBetweenChecksMs);
        Assert.Equal(75, updated.LiveCheckerTimeoutSeconds);
        Assert.False(updated.AutoMoveToGovtProcessing);
        Assert.False(updated.AutoApplyPrinted);
        Assert.True(updated.AgentEnabled);
        Assert.Equal(8192, updated.OllamaContextLength);
        Assert.Equal(99, updated.UpdatedByUserId);

        var effective = await sut.GetEffectiveOptionsAsync();
        Assert.True(effective.PortalSync.Enabled);
        Assert.Equal(40, effective.PortalSync.BatchSize);
        Assert.Equal(5, effective.Monitoring.MaxRetries);

        var reset = await sut.ResetToDefaultsAsync(updatedByUserId: 99);
        Assert.False(reset.IsCustomized);
        Assert.False(reset.PortalSyncEnabled);
        Assert.Equal(15, reset.BatchSize);
    }

    [Fact]
    public async Task ScheduledTurnOff_And_DailyQuietHours_PauseAutomaticallyAtConfiguredTimes()
    {
        using var db = CreateDbContext();
        var baseOpts = new TestOptionsMonitor<VisaAgentOptions>(new VisaAgentOptions());
        var nowUtc = new DateTime(2026, 12, 24, 14, 0, 0, DateTimeKind.Utc); // 17:00 Bahrain

        var sut = new VisaAgentSettingsService(db, baseOpts, wakeSignal: null, utcNowProvider: () => nowUtc);

        // 1. Daily overnight quiet hours: 18:00 -> 08:00 Bahrain
        await sut.UpdateSettingsAsync(new UpdateVisaAgentSettingsRequest
        {
            PortalSyncEnabled = true,
            PollIntervalMinutes = 5,
            PerVisaCooldownMinutes = 120,
            BatchSize = 15,
            DelayBetweenChecksMs = 1000,
            LiveCheckerTimeoutSeconds = 60,
            DailyQuietHoursEnabled = true,
            QuietHoursStartBahrain = "18:00",
            QuietHoursEndBahrain = "08:00"
        }, updatedByUserId: 1);

        // At 17:00 Bahrain -> active
        var decisionBefore = await sut.GetWorkerDecisionAsync();
        Assert.True(decisionBefore.ShouldRunNow);
        Assert.False(decisionBefore.IsInQuietHours);

        // Advance to 19:00 Bahrain (16:00 UTC) -> inside quiet hours
        nowUtc = new DateTime(2026, 12, 24, 16, 0, 0, DateTimeKind.Utc);
        var decisionQuiet = await sut.GetWorkerDecisionAsync();
        Assert.False(decisionQuiet.ShouldRunNow);
        Assert.True(decisionQuiet.IsInQuietHours);
        Assert.Equal(new DateTime(2026, 12, 25, 5, 0, 0, DateTimeKind.Utc), decisionQuiet.QuietHoursResumeAtUtc);

        // Advance to 08:30 Bahrain next morning (05:30 UTC) -> active again
        nowUtc = new DateTime(2026, 12, 25, 5, 30, 0, DateTimeKind.Utc);
        var decisionMorning = await sut.GetWorkerDecisionAsync();
        Assert.True(decisionMorning.ShouldRunNow);
        Assert.False(decisionMorning.IsInQuietHours);

        // 2. One-time scheduled turn-off at 06:00 UTC (09:00 Bahrain)
        await sut.SetTrackingStateAsync(
            enabled: true,
            scheduledTurnOffAtUtc: new DateTime(2026, 12, 25, 6, 0, 0, DateTimeKind.Utc),
            preserveScheduledTurnOff: false,
            updatedByUserId: 1);

        var beforeOff = await sut.GetSettingsAsync();
        Assert.True(beforeOff.PortalSyncEnabled);
        Assert.NotNull(beforeOff.ScheduledTurnOffAtUtc);

        // Advance past 06:00 UTC -> automatically flips PortalSyncEnabled to false
        nowUtc = new DateTime(2026, 12, 25, 6, 1, 0, DateTimeKind.Utc);
        var afterOff = await sut.GetSettingsAsync();
        Assert.False(afterOff.PortalSyncEnabled);
        Assert.Null(afterOff.ScheduledTurnOffAtUtc);

        var decisionAfterOff = await sut.GetWorkerDecisionAsync();
        Assert.False(decisionAfterOff.ShouldRunNow);
    }
}
