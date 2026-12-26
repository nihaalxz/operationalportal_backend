using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TexasOperationalPortal.Domain.Entities;
using TexasOperationalPortal.Infrastructure;
using TexasOperationalPortal.Infrastructure.Persistence;
using TexasOperationalPortal.Infrastructure.Services.VisaAgent;

namespace TexasOperationalPortal.UnitTests;

public sealed class InternalVisaStatusProjectionTests
{
    private static (OperationalDbContext WriteDb, OperationalVisaReadOnlyDbContext ReadDb) CreateInMemoryDbs()
    {
        var dbName = Guid.NewGuid().ToString();
        var writeOpts = new DbContextOptionsBuilder<OperationalDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        var readOpts = new DbContextOptionsBuilder<OperationalVisaReadOnlyDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        return (new OperationalDbContext(writeOpts), new OperationalVisaReadOnlyDbContext(readOpts));
    }

    [Fact]
    public async Task PortalCheckTimestampAlone_DoesNotClaimVerifiedApprovalOrProcessing()
    {
        var (db, readDb) = CreateInMemoryDbs();
        using var _1 = db;
        using var _2 = readDb;
        var opUser = new OperationalUser
        {
            Id = 10,
            Name = "Operator Nadia",
            Email = "nadia@texasconnect.site",
            PasswordHash = "hash",
            UserType = UserType.Operations,
            IsActive = true
        };
        db.Users.Add(opUser);
        db.OperationalAssignments.Add(new OperationalAssignment
        {
            EntityType = "Visa",
            EntityId = 400,
            EntityDocumentNumber = "TXSVISA-400",
            AssignedToUserId = 10,
            AssignedToUser = opUser,
            Status = "Assigned",
            AssignedAt = DateTime.UtcNow.AddDays(-1)
        });
        db.ApplicationViewSummaries.Add(new ApplicationViewSummary
        {
            ServiceType = "Visa",
            EntityId = 400,
            ViewerUserId = 10,
            ViewerName = "Operator Nadia",
            ViewerRole = "Operations",
            PortalCheckCount = 3,
            LastPortalCheckedAtUtc = DateTime.UtcNow.AddMinutes(-10)
        });
        await db.SaveChangesAsync();

        var service = new InternalVisaStatusProjectionService(readDb);
        var dto = await service.GetVisaStatusProjectionAsync(400);

        Assert.NotNull(dto.LastGovernmentPortalCheckUtc);
        Assert.Equal("Unknown", dto.GovernmentStatus);
        Assert.Equal("Unknown", dto.FreshnessCategory);
        Assert.Null(dto.LastVerifiedGovernmentStatusUtc);
        Assert.Equal("Operator Nadia", dto.AssignedOperatorDisplayName);
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task MultipleApplicantsAndStalePendingStates_AreProjectedAccuratelyReadOnly()
    {
        var (db, readDb) = CreateInMemoryDbs();
        using var _1 = db;
        using var _2 = readDb;
        var opUser = new OperationalUser
        {
            Id = 11,
            Name = "Operator Ali",
            Email = "ali@texasconnect.site",
            PasswordHash = "hash",
            UserType = UserType.Operations,
            IsActive = true
        };
        db.Users.Add(opUser);

        var run = new AiVisaAgentRun
        {
            Id = 1,
            RunType = "Seed",
            Status = "Completed",
            StartedAtUtc = DateTime.UtcNow.AddHours(-30),
            CorrelationId = "c1"
        };
        db.VisaAgentRuns.Add(run);

        // Stale verified application-level monitoring state (> 24h)
        db.VisaMonitoringStates.Add(new AiVisaMonitoringState
        {
            ServiceType = "Visa",
            EntityId = 500,
            ApplicantId = null,
            GovernmentStatus = "Under Processing",
            GovernmentStatusSource = "NPRA Portal",
            LastSuccessfulCheckAtUtc = DateTime.UtcNow.AddHours(-36),
            NextCheckAtUtc = DateTime.UtcNow.AddHours(2),
            RequiresManualReview = false
        });

        // Applicant 1: Fresh verified
        db.VisaMonitoringStates.Add(new AiVisaMonitoringState
        {
            ServiceType = "Visa",
            EntityId = 500,
            ApplicantId = 1001,
            GovernmentStatus = "Approved",
            GovernmentStatusSource = "Government Email",
            LastSuccessfulCheckAtUtc = DateTime.UtcNow.AddHours(-2)
        });

        // Applicant 2: Pending operator confirmation
        db.VisaMonitoringStates.Add(new AiVisaMonitoringState
        {
            ServiceType = "Visa",
            EntityId = 500,
            ApplicantId = 1002,
            GovernmentStatus = "Processing",
            GovernmentStatusSource = "NPRA Portal",
            LastSuccessfulCheckAtUtc = DateTime.UtcNow.AddHours(-4),
            RequiresManualReview = true
        });

        db.VisaAgentActions.Add(new AiVisaAgentAction
        {
            RunId = 1,
            ServiceType = "Visa",
            EntityId = 500,
            ApplicantId = 1002,
            ActionType = "ProposeStatusUpdate",
            ProposedValue = "Approved",
            Status = "Pending",
            IdempotencyKey = "k-1002"
        });

        db.VisaStatusHistories.Add(new AiVisaStatusHistory
        {
            ServiceType = "Visa",
            EntityId = 500,
            ApplicantId = null,
            NewStatus = "Under Processing",
            SourceType = "NPRA Portal",
            VerificationStatus = "Verified",
            VerifiedAtUtc = DateTime.UtcNow.AddHours(-36),
            CreatedAtUtc = DateTime.UtcNow.AddHours(-36)
        });

        await db.SaveChangesAsync();

        var beforeRuns = await db.VisaAgentRuns.CountAsync();
        var beforeActions = await db.VisaAgentActions.CountAsync();
        var beforeHistories = await db.VisaStatusHistories.CountAsync();
        var beforeMonitoring = await db.VisaMonitoringStates.CountAsync();
        var beforeLogs = await db.AuditLogs.CountAsync();

        var service = new InternalVisaStatusProjectionService(readDb);
        var dto = await service.GetVisaStatusProjectionAsync(500);
        var batch = await service.GetVisaStatusBatchAsync(new long[] { 500, 999 });

        Assert.Equal("AwaitingOperatorConfirmation", dto.FreshnessCategory);
        Assert.True(dto.AwaitingOperatorConfirmation);
        Assert.Equal(2, dto.Applicants.Count);

        var a1 = Assert.Single(dto.Applicants, x => x.ApplicantId == 1001);
        Assert.Equal("Approved", a1.GovernmentStatus);
        Assert.Equal("Verified", a1.FreshnessCategory);

        var a2 = Assert.Single(dto.Applicants, x => x.ApplicantId == 1002);
        Assert.Equal("AwaitingOperatorConfirmation", a2.FreshnessCategory);
        Assert.True(a2.RequiresManualReview);

        Assert.Equal(2, batch.Count);
        var b500 = Assert.Single(batch, x => x.EntityId == 500);
        Assert.Equal("Under Processing", b500.GovernmentStatus);
        var b999 = Assert.Single(batch, x => x.EntityId == 999);
        Assert.Equal("Unknown", b999.FreshnessCategory);

        // Strict Read-Only Guarantee: zero mutations anywhere
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.False(readDb.ChangeTracker.HasChanges());
        Assert.Equal(beforeRuns, await db.VisaAgentRuns.CountAsync());
        Assert.Equal(beforeActions, await db.VisaAgentActions.CountAsync());
        Assert.Equal(beforeHistories, await db.VisaStatusHistories.CountAsync());
        Assert.Equal(beforeMonitoring, await db.VisaMonitoringStates.CountAsync());
        Assert.Equal(beforeLogs, await db.AuditLogs.CountAsync());
    }

    [Fact]
    public async Task StrictReadOnlyControls_FailClosedWithoutReadOnlyConn_AndBlockWriteSqlOrSaveChanges()
    {
        var (_, readDb) = CreateInMemoryDbs();
        using var _ = readDb;

        await Assert.ThrowsAsync<InvalidOperationException>(() => readDb.SaveChangesAsync());
        Assert.Throws<InvalidOperationException>(() => readDb.SaveChanges());

        var missingConnConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:OperationalConnection"] = "Server=prod;Database=Ops;User Id=writer;",
                ["VisaAgent:ReadOnlyDatabase:StrictReadOnlyMode"] = "true"
            })
            .Build();
        Assert.Throws<InvalidOperationException>(() => DependencyInjection.ResolveOperationalReadOnlyConnectionString(missingConnConfig));

        var sameConnConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:OperationalConnection"] = "Server=prod;Database=Ops;User Id=writer;",
                ["ConnectionStrings:OperationalReadOnlyConnection"] = "Server=prod;Database=Ops;User Id=writer;",
                ["VisaAgent:ReadOnlyDatabase:StrictReadOnlyMode"] = "true"
            })
            .Build();
        Assert.Throws<InvalidOperationException>(() => DependencyInjection.ResolveOperationalReadOnlyConnectionString(sameConnConfig));

        Assert.True(StrictReadOnlySqlInterceptor.ContainsMutatingSql("INSERT INTO [visa_agent_runs] VALUES (1)"));
        Assert.True(StrictReadOnlySqlInterceptor.ContainsMutatingSql("UPDATE [ApplicationViewSummaries] SET [LastPortalCheckedAtUtc] = GETUTCDATE()"));
        Assert.True(StrictReadOnlySqlInterceptor.ContainsMutatingSql("DELETE FROM [visa_agent_actions]"));
        Assert.True(StrictReadOnlySqlInterceptor.ContainsMutatingSql("MERGE [visa_monitoring_states] AS t USING s ON 1=1 WHEN MATCHED THEN UPDATE SET t.x = 1;"));
        Assert.True(StrictReadOnlySqlInterceptor.ContainsMutatingSql("EXEC dbo.sp_UpdateSomething"));
        Assert.True(StrictReadOnlySqlInterceptor.ContainsMutatingSql("ALTER TABLE [visa_agent_runs] ADD x INT"));
        Assert.False(StrictReadOnlySqlInterceptor.ContainsMutatingSql("SELECT [Id], [LastPortalCheckedAtUtc], [UpdatedAt] FROM [ApplicationViewSummaries] WHERE [EntityId] = @p0"));
    }

    [Fact]
    public async Task GetVisaStatusBatchAsync_ReturnsEarliestVerifiedApprovedTimestampAsApprovedAtUtc()
    {
        var (db, readDb) = CreateInMemoryDbs();
        using var _ = db;
        using var __ = readDb;

        var initialApproved = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
        var laterRecheck = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

        db.VisaMonitoringStates.Add(new AiVisaMonitoringState
        {
            ServiceType = "Visa",
            EntityId = 777,
            ApplicantId = null,
            GovernmentStatus = "Approved",
            GovernmentStatusSource = "Bahrain eVisa AI Check",
            LastSuccessfulCheckAtUtc = laterRecheck,
            MonitoringEnabled = true
        });

        db.VisaStatusHistories.AddRange(
            new AiVisaStatusHistory
            {
                ServiceType = "Visa",
                EntityId = 777,
                NewStatus = "Approved",
                SourceType = "BahrainPortal",
                VerificationStatus = "Verified",
                VerifiedAtUtc = laterRecheck,
                CreatedAtUtc = laterRecheck
            },
            new AiVisaStatusHistory
            {
                ServiceType = "Visa",
                EntityId = 777,
                NewStatus = "Approved",
                SourceType = "BahrainPortal",
                VerificationStatus = "Verified",
                VerifiedAtUtc = initialApproved,
                CreatedAtUtc = initialApproved
            });

        await db.SaveChangesAsync();

        var service = new InternalVisaStatusProjectionService(readDb);
        var batch = await service.GetVisaStatusBatchAsync(new long[] { 777 });

        var item = Assert.Single(batch);
        Assert.Equal("Approved", item.GovernmentStatus);
        Assert.Equal(laterRecheck, item.LastVerifiedGovernmentStatusUtc);
        Assert.Equal(initialApproved, item.ApprovedAtUtc);
    }
}
