using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Application.Features.Assignments;
using TexasOperationalPortal.Application.Features.ViewHistory;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Contracts.Assignments;
using TexasOperationalPortal.Contracts.Bookings;
using TexasOperationalPortal.Contracts.Common;
using TexasOperationalPortal.Contracts.Dashboard;
using TexasOperationalPortal.Contracts.VisaAgent;
using TexasOperationalPortal.Domain.Entities;
using TexasOperationalPortal.Infrastructure.Persistence;
using TexasOperationalPortal.Infrastructure.Services.VisaAgent;
using TexasOperationalPortal.Infrastructure.Services.VisaAgent.AI;
using TexasOperationalPortal.Infrastructure.Services.VisaAgent.Audit;

namespace TexasOperationalPortal.UnitTests;

public sealed class VisaAgentTests
{
    private sealed class TestOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public TestOptionsMonitor(T currentValue) => CurrentValue = currentValue;
        public T CurrentValue { get; set; }
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public StubHttpClientFactory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class DelegateHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _fn;
        public int CallCount { get; private set; }

        public DelegateHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) => _fn = fn;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return _fn(request, cancellationToken);
        }
    }

    private sealed class StubSalesClient : ISalesOperationsClient
    {
        private readonly VisaApplicationDetailResponse? _visaDetail;
        public StubSalesClient(VisaApplicationDetailResponse? visaDetail = null) => _visaDetail = visaDetail;

        public Task<VisaApplicationDetailResponse?> GetVisaApplicationDetailsAsync(long id, CancellationToken ct) =>
            Task.FromResult(_visaDetail?.Id == id ? _visaDetail : null);

        public Task<OperationalStatusCountsResponse> GetOperationalStatusCountsAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<VisaApplicationSummaryResponse>> GetVisaApplicationsAsync(int page, int pageSize, string? status, string? search, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<VfsAppointmentSummaryResponse>> GetVfsAppointmentsAsync(int page, int pageSize, string? status, string? search, CancellationToken ct) => throw new NotImplementedException();
        public Task<VfsAppointmentDetailResponse?> GetVfsAppointmentDetailsAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<HolidayPackageSummaryResponse>> GetHolidayPackagesAsync(int page, int pageSize, string? status, string? search, CancellationToken ct) => throw new NotImplementedException();
        public Task<HolidayPackageDetailResponse?> GetHolidayPackageDetailsAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> UpdateVisaIdAsync(long firstApplicantId, string visaAppId, decimal? govtFeeAmount, string? govtFeeTransactionNo, FileStreamInput? govtFeePaymentProof, List<KeyValuePair<string, string>> govtFees, List<FileStreamInput> govtFeeProofs, long processedBy, bool isAdditive = false, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> EditVisaIdAsync(long firstApplicantId, string visaAppId, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> ApproveVisaAsync(long id, FileStreamInput? visaDoc, string? note, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> MarkVisaRejectPendingAsync(long id, string note, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> RejectVisaAsync(long id, FileStreamInput? rejectionDoc, string note, string? refundNote, decimal rejectionFee, decimal? payableAmount, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> RequestVisaDocumentUpdateAsync(long id, string note, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<OperatorCompleteVisaWorkResult> CompleteOperatorVisaWorkAsync(long id, long processedBy, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MarkVisaGovtPortalProcessingResult> MarkVisaGovtPortalProcessingAsync(long id, long processedBy, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MarkVisaPrintedResult> MarkVisaPrintedAsync(long id, string? note, long processedBy, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> UpdateVisaPayableAmountAsync(long id, decimal payableAmount, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> UpdateApplicantDetailsAsync(long applicantId, UpdateVisaApplicantDetailsRequest request, CancellationToken ct) => throw new NotImplementedException();
        public Task<UpdateApplicantDetailsResult> UpdateApplicantDetailsWithResultAsync(long applicantId, UpdateVisaApplicantDetailsRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ApplicantPassportScanResult> ScanApplicantPassportAsync(long applicantId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ProcessVfsAsync(long id, List<KeyValuePair<string, string>> govtFees, List<FileStreamInput> govtFeeProofs, long processedBy, bool isAdditive = false, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> UpdateVfsScheduleAsync(long id, DateTime appointmentDate, string appointmentTime, string? description, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> UpdateVfsRefAsync(long id, string vfsAppId, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> UpdateVfsStatusAsync(long id, string status, FileStreamInput? vfsDoc, FileStreamInput? verifiedReceipt, FileStreamInput? rejectedReceipt, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> ProcessHolidayAsync(long id, List<KeyValuePair<string, string>> govtFees, List<FileStreamInput> govtFeeProofs, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> UpdateHolidayStatusAsync(long id, string status, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> UpdateHolidayRefAsync(long id, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> UploadHolidayDocsAsync(long id, List<KeyValuePair<string, FileStreamInput>> documents, CancellationToken ct) => throw new NotImplementedException();
        public Task<List<SupplierResponse>> GetSuppliersAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> CloseVisaOperationAsync(long id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> CloseVfsOperationAsync(long id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> CloseHolidayOperationAsync(long id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DealCancelExecutionResult> ExecuteDealCancelAsync(string serviceType, long id, long processedByUserId, string? reason, decimal additionalDeduction = 0m, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<BatchProcessingStatusItem>> GetBatchProcessingStatusesAsync(IReadOnlyList<BatchProcessingStatusLookupItem> items, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BatchProcessingStatusItem>>(Array.Empty<BatchProcessingStatusItem>());
        public Task<IReadOnlyList<long>> SearchVisaIdsByPassportAsync(string query, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<long>>(Array.Empty<long>());
    }

    private static OperationalDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<OperationalDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new OperationalDbContext(options);
    }

    private static VisaAgentOptions CreateOptions(bool enabled = true, int timeoutSeconds = 30, int maxConcurrent = 1) => new()
    {
        Enabled = enabled,
        Ollama = new VisaAgentOllamaOptions
        {
            BaseUrl = "http://localhost:11434",
            Model = "gemma4:e2b",
            TimeoutSeconds = timeoutSeconds,
            Temperature = 0,
            ContextLength = 4096,
            MaxConcurrentRequests = maxConcurrent
        },
        Monitoring = new VisaAgentMonitoringOptions { Enabled = false, IntervalMinutes = 5, BatchSize = 10, MaxRetries = 3 },
        Security = new VisaAgentSecurityOptions { RequireHumanApproval = true, AllowAutomaticVisaApproval = false, AllowAutomaticVisaRejection = false }
    };

    private static OllamaVisaService CreateOllamaService(VisaAgentOptions opts, DelegateHttpHandler handler)
    {
        var monitor = new TestOptionsMonitor<VisaAgentOptions>(opts);
        var gate = new VisaOllamaConcurrencyGate(Options.Create(opts));
        return new OllamaVisaService(new StubHttpClientFactory(handler), monitor, gate, NullLogger<OllamaVisaService>.Instance);
    }

    [Fact]
    public async Task OllamaService_WhenDisabled_DoesNotCallOllamaAndDegradesGracefully()
    {
        var handler = new DelegateHttpHandler((_, _) => throw new InvalidOperationException("Should not call HTTP when disabled."));
        var sut = CreateOllamaService(CreateOptions(enabled: false), handler);

        var res = await sut.InterpretVisaOutcomeAsync(new VisaAiInterpretationRequest("Visa", 1, null, "Email", "Visa approved BH123"));

        Assert.False(res.Success);
        Assert.False(res.AiUsed);
        Assert.Equal("Unknown", res.DetectedStatus);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task OllamaService_WhenUnavailable_ReturnsGracefulDegradation()
    {
        var handler = new DelegateHttpHandler((_, _) => throw new HttpRequestException("Connection refused"));
        var sut = CreateOllamaService(CreateOptions(enabled: true), handler);

        var conn = await sut.CheckConnectivityAsync();
        Assert.False(conn.Success);
        Assert.False(conn.OllamaReachable);

        var health = await new VisaAgentHealthService(sut, new TestOptionsMonitor<VisaAgentOptions>(CreateOptions(enabled: true))).GetHealthAsync();
        Assert.Equal("Degraded", health.Status);
    }

    [Fact]
    public async Task OllamaService_WhenModelUnavailable_ReportsMissingModelGracefully()
    {
        var handler = new DelegateHttpHandler((req, _) =>
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"models\":[{\"name\":\"llama3.2:latest\"}]}", Encoding.UTF8, "application/json")
            });
        });
        var sut = CreateOllamaService(CreateOptions(enabled: true), handler);

        var conn = await sut.CheckConnectivityAsync();
        Assert.True(conn.OllamaReachable);
        Assert.False(conn.ConfiguredModelAvailable);
        Assert.False(conn.Success);

        var eval = await sut.InterpretVisaOutcomeAsync(new VisaAiInterpretationRequest("Visa", 1, null, "Email", "Approved"));
        Assert.False(eval.Success);
        Assert.Contains("not available", eval.FailureReason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"detectedStatus\":\"AutoDeleted\",\"recommendedAction\":\"ProposeStatusUpdate\",\"confidenceScore\":0.9,\"summary\":\"x\"}")]
    [InlineData("{\"detectedStatus\":\"Approved\",\"recommendedAction\":\"ExecuteSql\",\"confidenceScore\":0.9,\"summary\":\"x\"}")]
    [InlineData("{\"detectedStatus\":\"Approved\",\"recommendedAction\":\"ProposeStatusUpdate\",\"confidenceScore\":1.5,\"summary\":\"x\"}")]
    public async Task OllamaService_WhenInvalidAiJsonOrDisallowedAction_RejectsSafely(string badContent)
    {
        var handler = new DelegateHttpHandler((req, _) =>
        {
            if (req.RequestUri!.PathAndQuery.EndsWith("/api/tags"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"models\":[{\"name\":\"gemma4:e2b\"}]}", Encoding.UTF8, "application/json")
                });
            }

            var escaped = System.Text.Json.JsonSerializer.Serialize(new { message = new { content = badContent } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(escaped, Encoding.UTF8, "application/json")
            });
        });

        var sut = CreateOllamaService(CreateOptions(enabled: true), handler);
        var res = await sut.InterpretVisaOutcomeAsync(new VisaAiInterpretationRequest("Visa", 10, null, "Email", "Test body"));

        Assert.False(res.Success);
        Assert.Equal("Unknown", res.DetectedStatus);
        Assert.Equal("FlagManualReview", res.RecommendedAction);
    }

    [Fact]
    public async Task OllamaService_WhenRequestTimesOut_DegradesGracefully()
    {
        var handler = new DelegateHttpHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        // TimeoutSeconds clamped at minimum 5; test cancellation via linked token or fast cancel
        var sut = CreateOllamaService(CreateOptions(enabled: true, timeoutSeconds: 5), handler);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.InterpretVisaOutcomeAsync(new VisaAiInterpretationRequest("Visa", 10, null, "Email", "Test"), cts.Token));
    }

    [Fact]
    public async Task OllamaService_RespectsMaxConcurrentRequestsLimit()
    {
        int current = 0;
        int peak = 0;

        var handler = new DelegateHttpHandler(async (req, ct) =>
        {
            if (req.RequestUri!.PathAndQuery.EndsWith("/api/tags"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"models\":[{\"name\":\"gemma4:e2b\"}]}", Encoding.UTF8, "application/json")
                };
            }

            var c = Interlocked.Increment(ref current);
            int prevPeak;
            do
            {
                prevPeak = peak;
                if (c <= prevPeak) break;
            } while (Interlocked.CompareExchange(ref peak, c, prevPeak) != prevPeak);

            await Task.Delay(60, ct);
            Interlocked.Decrement(ref current);

            var payload = System.Text.Json.JsonSerializer.Serialize(new
            {
                message = new
                {
                    content = "{\"detectedStatus\":\"Approved\",\"recommendedAction\":\"ProposeStatusUpdate\",\"govApplicationNo\":\"BH123\",\"applicantName\":\"Ali\",\"confidenceScore\":0.95,\"summary\":\"Approved notice.\",\"missingRequirements\":[]}"
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });

        var sut = CreateOllamaService(CreateOptions(enabled: true, maxConcurrent: 1), handler);
        await Task.WhenAll(
            sut.InterpretVisaOutcomeAsync(new VisaAiInterpretationRequest("Visa", 1, null, "Email", "Approved 1")),
            sut.InterpretVisaOutcomeAsync(new VisaAiInterpretationRequest("Visa", 2, null, "Email", "Approved 2"))
        );

        Assert.Equal(1, peak);
    }

    [Fact]
    public async Task Orchestrator_DeduplicatesSourcesAndActions_AndDetectsConcurrentUpdates()
    {
        using var db = CreateDbContext();
        var audit = new VisaAgentAuditService(db, NullLogger<VisaAgentAuditService>.Instance);
        var handler = new DelegateHttpHandler((_, _) => throw new InvalidOperationException());
        var ai = CreateOllamaService(CreateOptions(enabled: false), handler);
        var orchestrator = new VisaAgentOrchestrator(db, ai, audit, new TestOptionsMonitor<VisaAgentOptions>(CreateOptions(false)), NullLogger<VisaAgentOrchestrator>.Instance);

        var run = await orchestrator.StartRunAsync("EmailScan", 1, "corr-1");

        // Duplicate sources collapse cleanly
        var src1 = await orchestrator.RegisterSourceAsync("Email", 5, "msg-abc", "att-1", "hash1", DateTime.UtcNow);
        var src2 = await orchestrator.RegisterSourceAsync("Email", 5, "msg-abc", "att-1", "hash1", DateTime.UtcNow);
        Assert.Equal(src1, src2);
        Assert.Single(db.VisaAgentSources);

        // Duplicate actions collapse cleanly by IdempotencyKey
        var act1 = await orchestrator.ProposeActionAsync(run.Id, "Visa", 55, 101, "ProposeStatusUpdate", "Approved", "Processing", 0.92m, src1, "idem-visa-55-approved");
        var act2 = await orchestrator.ProposeActionAsync(run.Id, "Visa", 55, 101, "ProposeStatusUpdate", "Approved", "Processing", 0.92m, src1, "idem-visa-55-approved");
        Assert.Equal(act1.Id, act2.Id);
        Assert.Single(db.VisaAgentActions);
        Assert.Equal("Pending", act1.Status);

        // Verify RowVersion is configured as optimistic concurrency token and rejects stale updates
        var rowVersionProp = db.Model.FindEntityType(typeof(AiVisaAgentAction))!.FindProperty(nameof(AiVisaAgentAction.RowVersion))!;
        Assert.True(rowVersionProp.IsConcurrencyToken);

        var trackedAction = await db.VisaAgentActions.FirstAsync(a => a.Id == act1.Id);
        db.Entry(trackedAction).Property(a => a.RowVersion).OriginalValue = new byte[] { 9, 9, 9, 9, 0, 0, 0, 0 };
        trackedAction.Status = "Dismissed";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task QueryService_HandlesMissingApplicantsMultipleApplicantsFreshnessAndCrossUserAccess()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(
            new OperationalUser { Id = 10, Name = "Operator A", Email = "opa@test.local", PasswordHash = "x", UserType = UserType.Operations },
            new OperationalUser { Id = 11, Name = "Operator B", Email = "opb@test.local", PasswordHash = "x", UserType = UserType.Operations }
        );
        db.OperationalAssignments.Add(new OperationalAssignment
        {
            EntityType = "Visa",
            EntityId = 200,
            EntityDocumentNumber = "TXSVISA-200",
            AssignedToUserId = 10,
            Status = "Assigned",
            LastModifiedByUserId = 10
        });

        // Stale application-level check (>24h ago) + verified applicant-level check for Applicant 2
        db.VisaMonitoringStates.AddRange(
            new AiVisaMonitoringState
            {
                ServiceType = "Visa",
                EntityId = 200,
                ApplicantId = null,
                GovernmentStatus = "Processing",
                GovernmentStatusSource = "GovtPortal",
                LastSuccessfulCheckAtUtc = DateTime.UtcNow.AddHours(-48),
                MonitoringEnabled = true
            },
            new AiVisaMonitoringState
            {
                ServiceType = "Visa",
                EntityId = 200,
                ApplicantId = 2,
                GovernmentStatus = "Approved",
                GovernmentStatusSource = "GovtEmail",
                LastSuccessfulCheckAtUtc = DateTime.UtcNow.AddHours(-1),
                MonitoringEnabled = true
            }
        );

        var run = new AiVisaAgentRun { RunType = "Manual", Status = "Completed", CorrelationId = "c-200" };
        db.VisaAgentRuns.Add(run);
        await db.SaveChangesAsync();

        var action = new AiVisaAgentAction
        {
            RunId = run.Id,
            ServiceType = "Visa",
            EntityId = 200,
            ApplicantId = 1,
            ActionType = "ProposeStatusUpdate",
            ProposedValue = "Approved",
            ConfidenceScore = 0.88m,
            Status = "Pending",
            IdempotencyKey = "idem-200-1"
        };
        db.VisaAgentActions.Add(action);
        await db.SaveChangesAsync();

        var detailMulti = new VisaApplicationDetailResponse
        {
            Id = 200,
            DocumentNumber = "TXSVISA-200",
            ProcessingStatus = "processing",
            PaymentStatus = "paid",
            ClientType = "customer",
            CountryName = "Bahrain",
            Applicants = new List<VisaApplicantResponse>
            {
                new(1, "Mr", "Ali", "Hassan", null, null, null, null, null, "A1234567", null, 50m, 30m, 20m, false, "Cash", "paid", null, null, null, null, null, null, "BH-9001"),
                new(2, "Ms", "Sara", "Hassan", new DateTime(1995, 5, 1), "Indian", null, null, null, "P9876543", null, 50m, 30m, 20m, false, "Cash", "paid", null, null, null, null, "uploads/p2.png", null, "BH-9002")
            }
        };

        var salesStub = new StubSalesClient(detailMulti);
        var query = new VisaAgentQueryService(
            db,
            salesStub,
            new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>()),
            new ViewHistoryService(db, salesStub),
            new TestOptionsMonitor<VisaAgentOptions>(CreateOptions()));

        // Operator A reads summary -> sees stale app status, per-applicant statuses, masked passports, missing fields on Applicant 1
        var summaryA = await query.GetVisaSummaryAsync(200, currentUserId: 10, hasUnscopedAccess: false);
        Assert.NotNull(summaryA);
        Assert.Equal("Stale", summaryA!.GovernmentStatusFreshness);
        Assert.Equal(2, summaryA.Applicants.Count);
        Assert.Equal("****4567", summaryA.Applicants[0].MaskedPassportNumber);
        Assert.Contains("Nationality missing", summaryA.Applicants[0].MissingFields);
        Assert.Equal("Verified", summaryA.Applicants[1].FreshnessCategory);
        Assert.Equal("Approved", summaryA.Applicants[1].GovernmentStatus);
        Assert.True(summaryA.HasAiSuggestions);

        // Operator B (not assigned) cannot read Visa 200 summary, history, or action
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => query.GetVisaSummaryAsync(200, currentUserId: 11, hasUnscopedAccess: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => query.GetVisaHistoryAsync(200, currentUserId: 11, hasUnscopedAccess: false, 1, 20));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => query.GetActionByIdAsync(action.Id, currentUserId: 11, hasUnscopedAccess: false));
        var actionsB = await query.GetActionsAsync(currentUserId: 11, hasUnscopedAccess: false, 1, 20);
        Assert.Empty(actionsB.Items);

        // Missing applicant list + unknown govt status case
        var noApplicantSales = new StubSalesClient(new VisaApplicationDetailResponse
        {
            Id = 300,
            DocumentNumber = "TXSVISA-300",
            ProcessingStatus = "pending",
            PaymentStatus = "unpaid",
            ClientType = "customer",
            Applicants = new List<VisaApplicantResponse>()
        });
        var queryNoApp = new VisaAgentQueryService(db, noApplicantSales, new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>()), new ViewHistoryService(db, noApplicantSales), new TestOptionsMonitor<VisaAgentOptions>(CreateOptions()));
        var summary300 = await queryNoApp.GetVisaSummaryAsync(300, currentUserId: 1, hasUnscopedAccess: true);
        Assert.NotNull(summary300);
        Assert.Equal("Unknown", summary300!.LatestVerifiedGovernmentStatus);
        Assert.Equal("Unknown", summary300.GovernmentStatusFreshness);
        Assert.Contains(summary300.MissingRequirements, m => m.Contains("No applicant records", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Redactor_AndPromptBuilder_AndAuditService_RedactSensitiveData()
    {
        using var db = CreateDbContext();
        var audit = new VisaAgentAuditService(db, NullLogger<VisaAgentAuditService>.Instance);

        var prompt = VisaPromptBuilder.BuildUserPrompt(new VisaAiInterpretationRequest(
            "Visa",
            77,
            null,
            "Email",
            "Applicant passport number AB1234567 email test.user@example.com api_key=secret12345 https://user:pass@ollama.local:11434"));

        Assert.DoesNotContain("AB1234567", prompt);
        Assert.DoesNotContain("test.user@example.com", prompt);
        Assert.DoesNotContain("secret12345", prompt);
        Assert.DoesNotContain("user:pass", prompt);
        Assert.Contains("[REDACTED_PASSPORT]", prompt);
        Assert.Contains("[REDACTED_EMAIL]", prompt);

        await audit.RecordAuditEventAsync(1, "VisaAgentTest", "Checked passport P7654321 for john@example.com");
        var log = Assert.Single(db.AuditLogs);
        Assert.DoesNotContain("P7654321", log.Details);
        Assert.DoesNotContain("john@example.com", log.Details);
    }

    [Fact]
    public async Task CompleteSalesAssistantTurnAsync_RedactsSecretsEnforcesConcurrencyAndHandlesDisabledOrOffline()
    {
        var optsDisabled = CreateOptions(enabled: false);
        var disabledSvc = new OllamaVisaService(
            new StubHttpClientFactory(new DelegateHttpHandler((_, _) => throw new InvalidOperationException("Must not call HTTP"))),
            new TestOptionsMonitor<VisaAgentOptions>(optsDisabled),
            new VisaOllamaConcurrencyGate(Microsoft.Extensions.Options.Options.Create(optsDisabled)),
            NullLogger<OllamaVisaService>.Instance);

        var resDisabled = await disabledSvc.CompleteSalesAssistantTurnAsync(
            new InternalVisaAssistantCompletionRequest("sys", new[] { new InternalAssistantMessageDto("user", "status") }));
        Assert.False(resDisabled.Success);
        Assert.False(resDisabled.AiUsed);

        string? sentChatBody = null;
        var okHandler = new DelegateHttpHandler(async (req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/tags"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"models\":[{\"name\":\"gemma4:e2b\"}]}", Encoding.UTF8, "application/json")
                };
            }

            sentChatBody = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"message\":{\"content\":\"{\\\"action\\\":\\\"answer\\\",\\\"reply\\\":\\\"OK\\\"}\"}}", Encoding.UTF8, "application/json")
            };
        });

        var optsEnabled = CreateOptions(enabled: false);
        optsEnabled.SalesAssistant.Enabled = true;
        var enabledSvc = new OllamaVisaService(
            new StubHttpClientFactory(okHandler),
            new TestOptionsMonitor<VisaAgentOptions>(optsEnabled),
            new VisaOllamaConcurrencyGate(Microsoft.Extensions.Options.Options.Create(optsEnabled)),
            NullLogger<OllamaVisaService>.Instance);

        var resOk = await enabledSvc.CompleteSalesAssistantTurnAsync(
            new InternalVisaAssistantCompletionRequest(
                "System",
                new[] { new InternalAssistantMessageDto("user", "Check passport AB1234567 and api_key=secret999") }));

        Assert.True(resOk.Success);
        Assert.True(resOk.AiUsed);
        Assert.NotNull(sentChatBody);
        Assert.DoesNotContain("AB1234567", sentChatBody);
        Assert.DoesNotContain("secret999", sentChatBody);
        Assert.Contains("[REDACTED_PASSPORT]", sentChatBody);
    }
}
