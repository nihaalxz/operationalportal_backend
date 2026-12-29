using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using TexasOperationalPortal.Contracts.Auth;
using TexasOperationalPortal.Contracts.Bookings;
using TexasOperationalPortal.Contracts.Common;
using TexasOperationalPortal.Contracts.VisaAgent;
using TexasOperationalPortal.Domain.Entities;
using TexasOperationalPortal.Infrastructure.Persistence;
using Xunit;

namespace TexasOperationalPortal.IntegrationTests;

[Collection("OperationalApi")]
public class VisaAgentEndpointsTests : IClassFixture<OperationalApiTestFactory>, IAsyncLifetime
{
    private readonly OperationalApiTestFactory _factory;
    private readonly HttpClient _client;

    public VisaAgentEndpointsTests(OperationalApiTestFactory factory)
    {
        _factory = factory;
        _client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            HandleCookies = false
        });
    }

    public async Task InitializeAsync()
    {
        await _factory.InitializeDatabaseAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();

        await db.Database.ExecuteSqlRawAsync(
            "DELETE FROM [visa_agent_settings]; DELETE FROM [visa_agent_actions]; DELETE FROM [visa_status_history]; DELETE FROM [visa_monitoring_states]; DELETE FROM [visa_agent_sources]; DELETE FROM [visa_agent_runs];");

        var opA = await EnsureUserAsync(db, "Operator Alpha", "op.alpha@texasconnect.site", UserType.Operations, "[\"visas\"]");
        await EnsureUserAsync(db, "Operator Beta", "op.beta@texasconnect.site", UserType.Operations, "[\"visas\"]");
        await EnsureUserAsync(db, "Operator NoVisa", "op.novisa@texasconnect.site", UserType.Operations, "[\"vfs\"]");

        db.OperationalAssignments.Add(new OperationalAssignment
        {
            EntityType = "Visa",
            EntityId = 101,
            EntityDocumentNumber = "TXSVISA-101",
            AssignedToUserId = opA.Id,
            Status = "Assigned",
            LastModifiedByUserId = opA.Id
        });

        var run = new AiVisaAgentRun
        {
            RunType = "IntegrationSeed",
            Status = "Completed",
            StartedAtUtc = DateTime.UtcNow.AddMinutes(-5),
            CompletedAtUtc = DateTime.UtcNow.AddMinutes(-4),
            DurationMs = 1200,
            ProcessedCount = 1,
            SuccessfulCount = 1,
            CorrelationId = "seed-run-1"
        };
        db.VisaAgentRuns.Add(run);
        await db.SaveChangesAsync();

        db.VisaAgentActions.Add(new AiVisaAgentAction
        {
            RunId = run.Id,
            ServiceType = "Visa",
            EntityId = 101,
            ApplicantId = 501,
            ActionType = "ProposeStatusUpdate",
            ProposedValue = "Approved",
            PreviousValue = "processing",
            ConfidenceScore = 0.91m,
            Status = "Pending",
            IdempotencyKey = "seed-action-101"
        });
        await db.SaveChangesAsync();

        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationDetailsAsync(101, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VisaApplicationDetailResponse
            {
                Id = 101,
                DocumentNumber = "TXSVISA-101",
                ProcessingStatus = "Operator Work Complete",
                PaymentStatus = "Paid",
                ClientType = "customer",
                CountryName = "Bahrain",
                Applicants = new List<VisaApplicantResponse>
                {
                    new(501, "Mr", "Ahmed", "Ali", new DateTime(1990, 1, 1), "Indian", null, null, null, "Z1234567", null, 50m, 30m, 20m, false, "Cash", "Paid", null, null, null, null, "p.png", null, "BH2026101")
                }
            });

        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationsAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(PagedResponse<VisaApplicationSummaryResponse>.Create(new List<VisaApplicationSummaryResponse>(), 0, 1, 10));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<OperationalUser> EnsureUserAsync(
        OperationalDbContext db,
        string name,
        string email,
        UserType role,
        string permissionsJson)
    {
        var existing = await db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (existing != null) return existing;

        var user = new OperationalUser
        {
            Name = name,
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("Operator@123"),
            UserType = role,
            IsActive = true,
            PermissionsJson = permissionsJson
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private async Task<string> LoginAndGetTokenAsync(string email, string password)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
        res.EnsureSuccessStatusCode();
        var auth = await res.Content.ReadFromJsonAsync<LoginResponse>();
        return auth!.AccessToken;
    }

    [Fact]
    public async Task Endpoints_EnforceAuthenticationAdminAuthorizationCrossUserIsolationAndVisaRegression()
    {
        // 1. Unauthenticated -> 401
        _client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/visa-agent/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsync("/api/visa-agent/test-connection", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/visa-agent/visas/101/summary")).StatusCode);

        // 2. Operator without visas permission -> 403 on visa-agent actions/summary
        var noVisaToken = await LoginAndGetTokenAsync("op.novisa@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", noVisaToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/visa-agent/actions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/visa-agent/visas/101/summary")).StatusCode);

        // 3. Operator Alpha (assigned to Visa 101) can read Visa 101 summary/actions, but gets 403 on Admin endpoints
        var alphaToken = await LoginAndGetTokenAsync("op.alpha@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", alphaToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/visa-agent/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/visa-agent/statistics")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/visa-agent/runs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/visa-agent/portal-sync/visas")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsync("/api/visa-agent/test-connection", null)).StatusCode);

        var alphaSummaryRes = await _client.GetAsync("/api/visa-agent/visas/101/summary");
        Assert.Equal(HttpStatusCode.OK, alphaSummaryRes.StatusCode);
        var alphaSummary = await alphaSummaryRes.Content.ReadFromJsonAsync<VisaAgentConsolidatedSummaryResponse>();
        Assert.Equal("TXSVISA-101", alphaSummary!.DocumentNumber);
        Assert.Equal("****4567", alphaSummary.Applicants[0].MaskedPassportNumber);

        var alphaActionsRes = await _client.GetAsync("/api/visa-agent/actions");
        Assert.Equal(HttpStatusCode.OK, alphaActionsRes.StatusCode);
        var alphaActions = await alphaActionsRes.Content.ReadFromJsonAsync<PagedResponse<VisaAgentActionDto>>();
        var seededAction = Assert.Single(alphaActions!.Items);

        // 4. Operator Beta (different operator with visas permission) cannot access Visa 101 summary/history/action
        var betaToken = await LoginAndGetTokenAsync("op.beta@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", betaToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/visa-agent/visas/101/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/visa-agent/visas/101/history")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync($"/api/visa-agent/actions/{seededAction.Id}")).StatusCode);

        var betaActions = await (await _client.GetAsync("/api/visa-agent/actions")).Content.ReadFromJsonAsync<PagedResponse<VisaAgentActionDto>>();
        Assert.Empty(betaActions!.Items);

        // 5. Admin accesses all monitoring/admin endpoints cleanly
        var adminToken = await LoginAndGetTokenAsync("admin@texasconnect.site", "Admin@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var healthRes = await _client.GetAsync("/api/visa-agent/health");
        Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
        var health = await healthRes.Content.ReadFromJsonAsync<VisaAgentHealthResponse>();
        Assert.False(health!.AgentEnabled);
        Assert.Equal("Disabled", health.Status);

        var statsRes = await _client.GetAsync("/api/visa-agent/statistics");
        Assert.Equal(HttpStatusCode.OK, statsRes.StatusCode);
        var stats = await statsRes.Content.ReadFromJsonAsync<VisaAgentStatisticsResponse>();
        Assert.Equal(1, stats!.TotalRuns);
        Assert.Equal(1, stats.PendingActionsCount);

        var runsRes = await _client.GetAsync("/api/visa-agent/runs");
        Assert.Equal(HttpStatusCode.OK, runsRes.StatusCode);

        // 6. Existing visa workflow regression check
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/visas")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/visas/101")).StatusCode);
    }

    [Fact]
    public async Task InternalProjectionEndpoints_RequireSalesKeyAndPerformZeroMutations()
    {
        // Unauthenticated / missing X-SALES-KEY -> 401
        _client.DefaultRequestHeaders.Authorization = null;
        _client.DefaultRequestHeaders.Remove("X-SALES-KEY");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/internal/visa-status/101")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/internal/visa-status/batch?ids=101")).StatusCode);

        // Wrong X-SALES-KEY -> 401
        _client.DefaultRequestHeaders.Add("X-SALES-KEY", "wrong-key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/internal/visa-status/101")).StatusCode);

        // Even legacy hardcoded key is rejected (never accepts fallback credentials)
        _client.DefaultRequestHeaders.Remove("X-SALES-KEY");
        _client.DefaultRequestHeaders.Add("X-SALES-KEY", "tx_ops_secure_888");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/internal/visa-status/101")).StatusCode);

        // Unconfigured key fails closed (503)
        using (var unconfiguredFactory = _factory.WithWebHostBuilder(b =>
            b.ConfigureAppConfiguration((_, cfg) =>
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["VisaAgent:InternalProjection:ApiKey"] = ""
                }))))
        {
            using var unconfClient = unconfiguredFactory.CreateClient();
            unconfClient.DefaultRequestHeaders.Add("X-SALES-KEY", "tx_ops_secure_888");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await unconfClient.GetAsync("/api/internal/visa-status/101")).StatusCode);
        }

        // Valid X-SALES-KEY -> 200 and strictly read-only at SQL command interceptor level
        _client.DefaultRequestHeaders.Remove("X-SALES-KEY");
        using var scopeBefore = _factory.Services.CreateScope();
        var dbBefore = scopeBefore.ServiceProvider.GetRequiredService<OperationalDbContext>();
        var runsBefore = await dbBefore.VisaAgentRuns.CountAsync();
        var actionsBefore = await dbBefore.VisaAgentActions.CountAsync();
        var historyBefore = await dbBefore.VisaStatusHistories.CountAsync();
        var logsBefore = await dbBefore.AuditLogs.CountAsync();
        var viewCheckBefore = await dbBefore.ApplicationViewSummaries
            .AsNoTracking()
            .Where(v => v.EntityId == 101)
            .Select(v => v.LastPortalCheckedAtUtc)
            .FirstOrDefaultAsync();

        _factory.SqlSpy.Clear();
        _client.DefaultRequestHeaders.Add("X-SALES-KEY", OperationalApiTestFactory.TestInternalProjectionApiKey);
        var projRes = await _client.GetAsync("/api/internal/visa-status/101");
        Assert.Equal(HttpStatusCode.OK, projRes.StatusCode);
        var proj = await projRes.Content.ReadFromJsonAsync<InternalVisaStatusProjectionDto>();
        Assert.NotNull(proj);
        Assert.Equal(101, proj!.EntityId);
        Assert.Equal("Operator Alpha", proj.AssignedOperatorDisplayName);
        Assert.True(proj.AwaitingOperatorConfirmation);
        Assert.Equal("AwaitingOperatorConfirmation", proj.FreshnessCategory);

        var batchRes = await _client.GetAsync("/api/internal/visa-status/batch?ids=101,202");
        Assert.Equal(HttpStatusCode.OK, batchRes.StatusCode);
        var batch = await batchRes.Content.ReadFromJsonAsync<List<InternalVisaStatusBatchItemDto>>();
        Assert.NotNull(batch);
        Assert.Equal(2, batch!.Count);

        var executedCommands = _factory.SqlSpy.Snapshot();
        Assert.NotEmpty(executedCommands);
        foreach (var sql in executedCommands)
        {
            Assert.False(StrictReadOnlySqlInterceptor.ContainsMutatingSql(sql), $"Mutating SQL detected during read-only request: {sql}");
        }

        using var scopeAfter = _factory.Services.CreateScope();
        var dbAfter = scopeAfter.ServiceProvider.GetRequiredService<OperationalDbContext>();
        Assert.Equal(runsBefore, await dbAfter.VisaAgentRuns.CountAsync());
        Assert.Equal(actionsBefore, await dbAfter.VisaAgentActions.CountAsync());
        Assert.Equal(historyBefore, await dbAfter.VisaStatusHistories.CountAsync());
        Assert.Equal(logsBefore, await dbAfter.AuditLogs.CountAsync());
        var viewCheckAfter = await dbAfter.ApplicationViewSummaries
            .AsNoTracking()
            .Where(v => v.EntityId == 101)
            .Select(v => v.LastPortalCheckedAtUtc)
            .FirstOrDefaultAsync();
        Assert.Equal(viewCheckBefore, viewCheckAfter);

        // Verify StrictReadOnlySqlInterceptor actively blocks DML/DDL/stored-proc commands on OperationalVisaReadOnlyDbContext
        var roDb = scopeAfter.ServiceProvider.GetRequiredService<OperationalVisaReadOnlyDbContext>();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            roDb.Database.ExecuteSqlRawAsync("UPDATE [ApplicationViewSummaries] SET [PortalCheckCount] = 999 WHERE [EntityId] = 101"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            roDb.Database.ExecuteSqlRawAsync("DELETE FROM [visa_agent_runs]"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            roDb.Database.ExecuteSqlRawAsync("EXEC dbo.sp_help"));

        // Verify ai-complete internal inference endpoint enforces auth + performs zero SQL mutations
        _factory.SqlSpy.Clear();
        _client.DefaultRequestHeaders.Remove("X-SALES-KEY");
        var aiReq = new InternalVisaAssistantCompletionRequest("sys", new[] { new InternalAssistantMessageDto("user", "hi") });
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/internal/visa-status/ai-complete", aiReq)).StatusCode);

        _client.DefaultRequestHeaders.Add("X-SALES-KEY", OperationalApiTestFactory.TestInternalProjectionApiKey);
        var aiRes = await _client.PostAsJsonAsync("/api/internal/visa-status/ai-complete", aiReq);
        Assert.Equal(HttpStatusCode.OK, aiRes.StatusCode);
        var aiBody = await aiRes.Content.ReadFromJsonAsync<InternalVisaAssistantCompletionResponse>();
        Assert.NotNull(aiBody);
        Assert.False(aiBody!.AiUsed); // disabled by default
        Assert.Empty(_factory.SqlSpy.Snapshot());
    }

    [Fact]
    public async Task SystemTrackedVisas_AdminOnly_ListsAndFiltersBahrainVisasAcrossSalesmen()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();
            await EnsureUserAsync(db, "Ops Admin", "ops.admin@texasconnect.site", UserType.Admin, "[\"visas\",\"vfs\",\"holidays\",\"manage_users\"]");
            db.VisaMonitoringStates.Add(new AiVisaMonitoringState
            {
                ServiceType = "Visa",
                EntityId = 102,
                ApplicantId = null,
                GovernmentStatus = "Printed",
                GovernmentStatusSource = "Bahrain eVisa AI Check",
                MonitoringEnabled = false,
                RequiresManualReview = true,
                ConsecutiveFailures = 2,
                LastFailureOutcome = "MissingApplicantData",
                LastFailureMessage = "Missing numeric Bahrain Govt Application Number.",
                LastAttemptAtUtc = DateTime.UtcNow.AddMinutes(-10),
                LastSuccessfulCheckAtUtc = DateTime.UtcNow.AddMinutes(-10)
            });
            await db.SaveChangesAsync();
        }

        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationsAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int p, int ps, string? status, string? search, CancellationToken _) =>
            {
                if (p > 1) return PagedResponse<VisaApplicationSummaryResponse>.Create(new List<VisaApplicationSummaryResponse>(), 0, p, ps);

                if (string.Equals(status, "approved", StringComparison.OrdinalIgnoreCase))
                {
                    return PagedResponse<VisaApplicationSummaryResponse>.Create(new List<VisaApplicationSummaryResponse>
                    {
                        new()
                        {
                            Id = 101,
                            DocumentNumber = "TXSVISA-101",
                            HeadName = "Head Alpha",
                            SalesmanName = "Salesman One",
                            VisaPackName = "Bahrain 14 Days",
                            CountryName = "Bahrain",
                            ApplicantNames = "Ahmed Ali",
                            ApplicantCount = 1,
                            GovtTrackingId = "BH2026101",
                            ClientType = "customer",
                            ProcessingStatus = "Approved",
                            PaymentStatus = "Paid"
                        },
                        new()
                        {
                            Id = 103,
                            DocumentNumber = "TXSVISA-103",
                            HeadName = "Head UAE",
                            SalesmanName = "Salesman Two",
                            VisaPackName = "UAE 30 Days",
                            CountryName = "United Arab Emirates",
                            ClientType = "customer",
                            ProcessingStatus = "Approved",
                            PaymentStatus = "Paid"
                        }
                    }, 2, 1, ps);
                }

                if (string.Equals(status, "printed", StringComparison.OrdinalIgnoreCase))
                {
                    return PagedResponse<VisaApplicationSummaryResponse>.Create(new List<VisaApplicationSummaryResponse>
                    {
                        new()
                        {
                            Id = 102,
                            DocumentNumber = "TXSVISA-102",
                            HeadName = "Head Beta",
                            SalesmanName = "Salesman Two",
                            VisaPackName = "Bahrain 2 Weeks",
                            CountryName = "Bahrain",
                            ApplicantNames = "Kashim Ansari",
                            ApplicantCount = 1,
                            GovtTrackingId = "9542229",
                            ClientType = "customer",
                            ProcessingStatus = "Printed",
                            PaymentStatus = "Paid"
                        }
                    }, 1, 1, ps);
                }

                return PagedResponse<VisaApplicationSummaryResponse>.Create(new List<VisaApplicationSummaryResponse>(), 0, 1, ps);
            });

        var adminToken = await LoginAndGetTokenAsync("ops.admin@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var allRes = await _client.GetAsync("/api/visa-agent/portal-sync/visas?filter=all");
        Assert.Equal(HttpStatusCode.OK, allRes.StatusCode);
        var allPayload = await allRes.Content.ReadFromJsonAsync<SystemTrackedVisaListResponse>();
        Assert.NotNull(allPayload);
        Assert.Equal(2, allPayload!.Counts.TotalBahrainCount);
        Assert.Equal(1, allPayload.Counts.AwaitingPrintCount);
        Assert.Equal(1, allPayload.Counts.PrintedCount);
        Assert.Equal(1, allPayload.Counts.DueNowCount);
        Assert.Equal(2, allPayload.Items.Count);
        Assert.DoesNotContain(allPayload.Items, i => i.EntityId == 103);

        var approvedRow = Assert.Single(allPayload.Items, i => i.EntityId == 101);
        Assert.Equal("Operator Alpha", approvedRow.AssignedOperatorName);
        Assert.Equal("Salesman One", approvedRow.SalesmanName);
        Assert.True(approvedRow.IsDueNow);

        var printedRes = await _client.GetAsync("/api/visa-agent/portal-sync/visas?filter=printed&search=Kashim");
        Assert.Equal(HttpStatusCode.OK, printedRes.StatusCode);
        var printedPayload = await printedRes.Content.ReadFromJsonAsync<SystemTrackedVisaListResponse>();
        var printedRow = Assert.Single(printedPayload!.Items);
        Assert.Equal(102, printedRow.EntityId);
        Assert.Equal("Printed", printedRow.GovernmentStatus);
        Assert.Equal("MissingApplicantData", printedRow.LastFailureOutcome);
        Assert.Equal("Missing numeric Bahrain Govt Application Number.", printedRow.LastFailureMessage);
        Assert.False(printedRow.IsDueNow);
        Assert.Equal(new[] { "Salesman One", "Salesman Two" }, allPayload.Salesmen);

        var salesmanRes = await _client.GetAsync("/api/visa-agent/portal-sync/visas?filter=all&salesman=Salesman%20One");
        Assert.Equal(HttpStatusCode.OK, salesmanRes.StatusCode);
        var salesmanPayload = await salesmanRes.Content.ReadFromJsonAsync<SystemTrackedVisaListResponse>();
        Assert.NotNull(salesmanPayload);
        var bySalesmanRow = Assert.Single(salesmanPayload!.Items);
        Assert.Equal(101, bySalesmanRow.EntityId);
        Assert.Equal(1, salesmanPayload.Counts.TotalBahrainCount);
        Assert.Equal(new[] { "Salesman One", "Salesman Two" }, salesmanPayload.Salesmen);
    }

    [Fact]
    public async Task SettingsEndpoints_EnforceAdminAuthorizationAndPersistManualOverrides()
    {
        var opToken = await LoginAndGetTokenAsync("op.alpha@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/visa-agent/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PutAsJsonAsync("/api/visa-agent/settings", new UpdateVisaAgentSettingsRequest())).StatusCode);

        var adminToken = await LoginAndGetTokenAsync("admin@texasconnect.site", "Admin@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var initialRes = await _client.GetAsync("/api/visa-agent/settings");
        Assert.Equal(HttpStatusCode.OK, initialRes.StatusCode);
        var initial = await initialRes.Content.ReadFromJsonAsync<VisaAgentSettingsResponse>();
        Assert.NotNull(initial);
        Assert.False(initial!.IsCustomized);

        var updateReq = new UpdateVisaAgentSettingsRequest
        {
            PortalSyncEnabled = true,
            PollIntervalMinutes = 10,
            PerVisaCooldownMinutes = 45,
            BatchSize = 25,
            DelayBetweenChecksMs = 500,
            LiveCheckerTimeoutSeconds = 90,
            AutoMoveToGovtProcessing = true,
            AutoApplyApproval = true,
            AutoApplyPrinted = false,
            AutoApplyRejection = false,
            AgentEnabled = true,
            OllamaTimeoutSeconds = 100,
            OllamaContextLength = 8192,
            OllamaMaxConcurrentRequests = 2,
            MonitoringMaxRetries = 4
        };

        var updateRes = await _client.PutAsJsonAsync("/api/visa-agent/settings", updateReq);
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var updated = await updateRes.Content.ReadFromJsonAsync<VisaAgentSettingsResponse>();
        Assert.NotNull(updated);
        Assert.True(updated!.IsCustomized);
        Assert.True(updated.PortalSyncEnabled);
        Assert.Equal(10, updated.PollIntervalMinutes);
        Assert.Equal(45, updated.PerVisaCooldownMinutes);
        Assert.Equal(25, updated.BatchSize);
        Assert.False(updated.AutoApplyPrinted);

        var healthRes = await _client.GetAsync("/api/visa-agent/health");
        Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
        var health = await healthRes.Content.ReadFromJsonAsync<VisaAgentHealthResponse>();
        Assert.True(health!.AgentEnabled);
        Assert.Equal(25, health.Configuration.PortalSyncBatchSize);
        Assert.Equal(10, health.Configuration.PortalSyncPollIntervalMinutes);

        var resetRes = await _client.PostAsync("/api/visa-agent/settings/reset", null);
        Assert.Equal(HttpStatusCode.OK, resetRes.StatusCode);
        var reset = await resetRes.Content.ReadFromJsonAsync<VisaAgentSettingsResponse>();
        Assert.False(reset!.IsCustomized);

        // Quick turn-on with scheduled turn-off + quick turn-off
        var scheduleOnRes = await _client.PostAsJsonAsync("/api/visa-agent/settings/tracking-state",
            new UpdateVisaTrackingStateRequest
            {
                Enabled = true,
                ScheduledTurnOffAtUtc = DateTime.UtcNow.AddHours(2),
                PreserveScheduledTurnOff = false
            });
        Assert.Equal(HttpStatusCode.OK, scheduleOnRes.StatusCode);
        var scheduleOn = await scheduleOnRes.Content.ReadFromJsonAsync<VisaAgentSettingsResponse>();
        Assert.True(scheduleOn!.PortalSyncEnabled);
        Assert.NotNull(scheduleOn.ScheduledTurnOffAtUtc);

        var turnOffRes = await _client.PostAsJsonAsync("/api/visa-agent/settings/tracking-state",
            new UpdateVisaTrackingStateRequest { Enabled = false });
        Assert.Equal(HttpStatusCode.OK, turnOffRes.StatusCode);
        var turnedOff = await turnOffRes.Content.ReadFromJsonAsync<VisaAgentSettingsResponse>();
        Assert.False(turnedOff!.PortalSyncEnabled);
        Assert.Null(turnedOff.ScheduledTurnOffAtUtc);
    }
}
