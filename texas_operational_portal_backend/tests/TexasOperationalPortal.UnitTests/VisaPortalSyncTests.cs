using System;
using System.Collections.Generic;
using System.Linq;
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
using TexasOperationalPortal.Contracts.ViewHistory;
using TexasOperationalPortal.Domain.Entities;
using TexasOperationalPortal.Infrastructure.Persistence;
using TexasOperationalPortal.Infrastructure.Services.VisaAgent;

namespace TexasOperationalPortal.UnitTests;

public sealed class VisaPortalSyncTests
{
    private sealed class TestOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public TestOptionsMonitor(T currentValue) => CurrentValue = currentValue;
        public T CurrentValue { get; set; }
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class NoopAssignmentService : IAssignmentService
    {
        public List<(string Type, long EntityId)> Completed { get; } = new();
        public Task<OperationalAssignmentResponse> ClaimOperationAsync(ClaimAssignmentRequest request, long userId, CancellationToken ct) => throw new NotImplementedException();
        public Task<OperationalAssignmentResponse> ReleaseOperationAsync(long assignmentId, string? reason, long performedByUserId, bool isAdminOrAccounts, CancellationToken ct) => throw new NotImplementedException();
        public Task<OperationalAssignmentResponse> ReassignOperationAsync(long assignmentId, long targetUserId, string? reason, long performedByUserId, bool isAdminOrAccounts, CancellationToken ct) => throw new NotImplementedException();
        public Task CompleteOperationAsync(string entityType, long entityId, long completedByUserId, CancellationToken ct)
        {
            Completed.Add((entityType, entityId));
            return Task.CompletedTask;
        }
        public Task<MyAssignmentsSummaryResponse> GetMyAssignmentsAsync(long userId, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<OperationalAssignmentResponse>> GetAllActiveAssignmentsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<OperationalAssignmentResponse>>(Array.Empty<OperationalAssignmentResponse>());
        public Task<IReadOnlyList<OperationalAssignmentResponse>> GetAssignmentsWithCompletedAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<OperationalAssignmentResponse>>(Array.Empty<OperationalAssignmentResponse>());
        public Task<IReadOnlyList<OperationalAssignmentHistoryResponse>> GetAssignmentHistoryAsync(long assignmentId, CancellationToken ct) => Task.FromResult<IReadOnlyList<OperationalAssignmentHistoryResponse>>(Array.Empty<OperationalAssignmentHistoryResponse>());
        public Task<IReadOnlyList<OperationalAssignmentResponse>> GetActiveAssignmentsForEntitiesAsync(string entityType, IEnumerable<long> entityIds, CancellationToken ct) => Task.FromResult<IReadOnlyList<OperationalAssignmentResponse>>(Array.Empty<OperationalAssignmentResponse>());
        public Task<IReadOnlyList<OperationalAssignmentResponse>> GetCompletedAssignmentsAsync(long userId, CancellationToken ct) => Task.FromResult<IReadOnlyList<OperationalAssignmentResponse>>(Array.Empty<OperationalAssignmentResponse>());
        public Task<IReadOnlyList<OperationalAssignmentResponse>> GetCompletedAssignmentsAsync(long? userId, bool isAdmin, CancellationToken ct) => Task.FromResult<IReadOnlyList<OperationalAssignmentResponse>>(Array.Empty<OperationalAssignmentResponse>());
        public Task<IReadOnlyList<OperatorWorkloadOverviewResponse>> GetOperatorsWorkloadOverviewAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<OperatorWorkloadOverviewResponse>>(Array.Empty<OperatorWorkloadOverviewResponse>());
        public Task<OperationalAssignmentResponse> AdminAssignOperationAsync(AdminAssignRequest request, long performedByUserId, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<WorkloadLimitResponse>> GetWorkloadLimitsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<WorkloadLimitResponse>>(Array.Empty<WorkloadLimitResponse>());
        public Task<IReadOnlyList<WorkloadLimitResponse>> UpdateWorkloadLimitsAsync(UpdateWorkloadLimitsBatchRequest request, long performedByUserId, CancellationToken ct) => Task.FromResult<IReadOnlyList<WorkloadLimitResponse>>(Array.Empty<WorkloadLimitResponse>());
        public Task<OperatorWorkloadSummaryResponse> GetOperatorWorkloadSummaryAsync(long userId, CancellationToken ct) => throw new NotImplementedException();
    }

    private sealed class NoopViewHistoryService : IViewHistoryService
    {
        public Task<TrackApplicationViewResponse> TrackViewAsync(long userId, TrackApplicationViewRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ViewHistorySummaryListResponse> GetSummaryListAsync(ViewHistoryQueryFilter filter, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ViewHistoryEventsListResponse> GetTimelineEventsAsync(ViewHistoryQueryFilter filter, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ViewHistoryDetailEventsResponse?> GetSummaryEventsAsync(long summaryId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PortalCheckStatusDto> GetLatestPortalCheckAsync(string serviceType, long entityId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RecordPortalCheckResult> RecordPortalCheckAsync(long userId, string serviceType, long entityId, string? documentNumber = null, string? customerName = null, string? processingStatus = null, bool bypassCooldown = false, CancellationToken ct = default) => Task.FromResult(new RecordPortalCheckResult(true, 200, null, 1, 0, DateTime.UtcNow, null, "ok"));
        public Task RecordActionAsync(long userId, string serviceType, long entityId, string eventType, string? documentNumber = null, string? customerName = null, string? processingStatus = null, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeSalesClient : ISalesOperationsClient
    {
        public List<VisaApplicationSummaryResponse> Summaries { get; } = new();
        public Dictionary<long, VisaApplicationDetailResponse> Details { get; } = new();
        public List<long> ApprovedIds { get; } = new();
        public List<long> PrintedIds { get; } = new();
        public List<long> RejectedPendingIds { get; } = new();
        public List<long> MovedGovtProcessingIds { get; } = new();
        public List<long> NeedsCorrectionIds { get; } = new();

        public Task<PagedResponse<VisaApplicationSummaryResponse>> GetVisaApplicationsAsync(int page, int pageSize, string? status, string? search, CancellationToken ct)
        {
            var norm = (status ?? "").Trim().ToLowerInvariant();
            var filtered = page == 1
                ? Summaries.Where(s => s.ProcessingStatus.Trim().ToLowerInvariant() == norm).ToList()
                : new List<VisaApplicationSummaryResponse>();
            return Task.FromResult(PagedResponse<VisaApplicationSummaryResponse>.Create(filtered, filtered.Count, page, pageSize));
        }

        public Task<VisaApplicationDetailResponse?> GetVisaApplicationDetailsAsync(long id, CancellationToken ct)
            => Task.FromResult(Details.TryGetValue(id, out var d) ? d : null);

        public Task<bool> ApproveVisaAsync(long id, FileStreamInput? visaDoc, string? note, long processedBy, CancellationToken ct)
        {
            ApprovedIds.Add(id);
            return Task.FromResult(true);
        }

        public Task<bool> MarkVisaRejectPendingAsync(long id, string note, long processedBy, CancellationToken ct)
        {
            RejectedPendingIds.Add(id);
            return Task.FromResult(true);
        }

        public Task<MarkVisaGovtPortalProcessingResult> MarkVisaGovtPortalProcessingAsync(long id, long processedBy, CancellationToken ct = default)
        {
            MovedGovtProcessingIds.Add(id);
            return Task.FromResult(new MarkVisaGovtPortalProcessingResult(true, 200, "ok"));
        }

        public Task<MarkVisaPrintedResult> MarkVisaPrintedAsync(long id, string? note, long processedBy, CancellationToken ct = default)
        {
            PrintedIds.Add(id);
            return Task.FromResult(new MarkVisaPrintedResult(true, 200, "ok"));
        }

        public Task<MarkVisaNeedsCorrectionResult> MarkVisaNeedsCorrectionAsync(long id, string? note, long processedBy, CancellationToken ct = default)
        {
            NeedsCorrectionIds.Add(id);
            if (Summaries.FirstOrDefault(s => s.Id == id) is { } sum)
            {
                Summaries.Remove(sum);
                Summaries.Add(sum with { ProcessingStatus = "Needs Correction" });
            }
            if (Details.TryGetValue(id, out var det))
            {
                Details[id] = det with { ProcessingStatus = "Needs Correction" };
            }
            return Task.FromResult(new MarkVisaNeedsCorrectionResult(true, 200, "ok"));
        }

        public Task<OperationalStatusCountsResponse> GetOperationalStatusCountsAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<VfsAppointmentSummaryResponse>> GetVfsAppointmentsAsync(int page, int pageSize, string? status, string? search, CancellationToken ct) => throw new NotImplementedException();
        public Task<VfsAppointmentDetailResponse?> GetVfsAppointmentDetailsAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<HolidayPackageSummaryResponse>> GetHolidayPackagesAsync(int page, int pageSize, string? status, string? search, CancellationToken ct) => throw new NotImplementedException();
        public Task<HolidayPackageDetailResponse?> GetHolidayPackageDetailsAsync(long id, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> UpdateVisaIdAsync(long firstApplicantId, string visaAppId, decimal? govtFeeAmount, string? govtFeeTransactionNo, FileStreamInput? govtFeePaymentProof, List<KeyValuePair<string, string>> govtFees, List<FileStreamInput> govtFeeProofs, long processedBy, bool isAdditive = false, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> EditVisaIdAsync(long firstApplicantId, string visaAppId, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> RejectVisaAsync(long id, FileStreamInput? rejectionDoc, string note, string? refundNote, decimal rejectionFee, decimal? payableAmount, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> RequestVisaDocumentUpdateAsync(long id, string note, long processedBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<OperatorCompleteVisaWorkResult> CompleteOperatorVisaWorkAsync(long id, long processedBy, CancellationToken ct = default) => throw new NotImplementedException();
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
        public Task<IReadOnlyList<BatchProcessingStatusItem>> GetBatchProcessingStatusesAsync(IReadOnlyList<BatchProcessingStatusLookupItem> items, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<long>> SearchVisaIdsByPassportAsync(string query, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class StubCheckerClient : IOperationsVisaCheckerClient
    {
        public Func<OperationsVisaCheckRequest, OperationsVisaCheckResponse> Handler { get; set; } =
            _ => new OperationsVisaCheckResponse(true, "Success", "Under Review", "Under Review", "url", DateTime.UtcNow, 50, false, true, null, "ok");

        public List<string> CheckedRefs { get; } = new();

        public Task<OperationsVisaCheckResponse> CheckLiveAsync(OperationsVisaCheckRequest request, CancellationToken ct = default)
        {
            CheckedRefs.Add(request.GovernmentApplicationNo);
            return Task.FromResult(Handler(request));
        }
    }

    private static (OperationalDbContext WriteDb, OperationalVisaReadOnlyDbContext ReadDb) CreateDbs()
    {
        var dbName = Guid.NewGuid().ToString();
        return (
            new OperationalDbContext(new DbContextOptionsBuilder<OperationalDbContext>().UseInMemoryDatabase(dbName).Options),
            new OperationalVisaReadOnlyDbContext(new DbContextOptionsBuilder<OperationalVisaReadOnlyDbContext>().UseInMemoryDatabase(dbName).Options));
    }

    private static VisaApplicantResponse MakeApplicant(long id, string passport, string nat, string appNo) => new(
        id, "Mr.", "Test", $"User{id}", new DateTime(1992, 5, 10), nat, null, null, null, passport,
        null, 13m, 10m, 3m, false, "wallet", "paid", null, null, null, null, null, null, appNo);

    [Fact]
    public async Task BatchSync_FiltersBahrainOnly_AutoApproves_AutoRejects_MovesUnderReview_AndRespectsMultiApplicant()
    {
        var (db, readDb) = CreateDbs();
        await using var _write = db;
        await using var _read = readDb;
        var sales = new FakeSalesClient();
        var checker = new StubCheckerClient
        {
            Handler = req => req.GovernmentApplicationNo switch
            {
                "900001" => new OperationsVisaCheckResponse(true, "Success", "Approved", "Pay for Application", "url", DateTime.UtcNow, 20, false, true, null, "Approved"),
                "900002" => new OperationsVisaCheckResponse(true, "Success", "Rejected", "Cannot complete", "url", DateTime.UtcNow, 20, false, true, null, "Rejected"),
                "900003" => new OperationsVisaCheckResponse(true, "Success", "Under Review", "Not yet approved", "url", DateTime.UtcNow, 20, false, true, null, "Under Review"),
                "900004" => new OperationsVisaCheckResponse(true, "Success", "Approved", "Approved", "url", DateTime.UtcNow, 20, false, true, null, "Approved"),
                "900005" => new OperationsVisaCheckResponse(true, "Success", "Under Review", "Not yet approved", "url", DateTime.UtcNow, 20, false, true, null, "Under Review"),
                _ => new OperationsVisaCheckResponse(false, "IdentityMismatch", null, null, "url", DateTime.UtcNow, 20, false, false, "MISMATCH", "Mismatch")
            }
        };

        // #1 Bahrain Approved -> auto ApproveVisa
        sales.Summaries.Add(new VisaApplicationSummaryResponse { Id = 1, DocumentNumber = "TXS-BH-1", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Operator Work Complete", PaymentStatus = "success" });
        sales.Details[1] = new VisaApplicationDetailResponse { Id = 1, DocumentNumber = "TXS-BH-1", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Operator Work Complete", PaymentStatus = "success", Applicants = { MakeApplicant(101, "P10001", "Indian", "900001") } };

        // #2 Bahrain Rejected -> auto Reject Pending
        sales.Summaries.Add(new VisaApplicationSummaryResponse { Id = 2, DocumentNumber = "TXS-BH-2", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Govt Portal Processing", PaymentStatus = "success" });
        sales.Details[2] = new VisaApplicationDetailResponse { Id = 2, DocumentNumber = "TXS-BH-2", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Govt Portal Processing", PaymentStatus = "success", Applicants = { MakeApplicant(102, "P10002", "Indian", "900002") } };

        // #3 Bahrain Under Review -> move Operator Work Complete -> Govt Portal Processing
        sales.Summaries.Add(new VisaApplicationSummaryResponse { Id = 3, DocumentNumber = "TXS-BH-3", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Operator Work Complete", PaymentStatus = "success" });
        sales.Details[3] = new VisaApplicationDetailResponse { Id = 3, DocumentNumber = "TXS-BH-3", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Operator Work Complete", PaymentStatus = "success", Applicants = { MakeApplicant(103, "P10003", "Indian", "900003") } };

        // #4 Bahrain multi-applicant mixed (Approved + Under Review) -> MUST NOT auto-approve!
        sales.Summaries.Add(new VisaApplicationSummaryResponse { Id = 4, DocumentNumber = "TXS-BH-4", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Operator Work Complete", PaymentStatus = "success" });
        sales.Details[4] = new VisaApplicationDetailResponse { Id = 4, DocumentNumber = "TXS-BH-4", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Operator Work Complete", PaymentStatus = "success", Applicants = { MakeApplicant(104, "P10004", "Indian", "900004"), MakeApplicant(105, "P10005", "Indian", "900005") } };

        // #5 Non-Bahrain (Dubai) -> MUST BE IGNORED
        sales.Summaries.Add(new VisaApplicationSummaryResponse { Id = 5, DocumentNumber = "TXS-AE-5", CountryName = "United Arab Emirates", VisaPackName = "Dubai 30D", ClientType = "customer", ProcessingStatus = "Operator Work Complete", PaymentStatus = "success" });

        // #6 Bahrain IdentityMismatch -> zero ERP status change, RequiresManualReview = true
        sales.Summaries.Add(new VisaApplicationSummaryResponse { Id = 6, DocumentNumber = "TXS-BH-6", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Govt Portal Processing", PaymentStatus = "success" });
        sales.Details[6] = new VisaApplicationDetailResponse { Id = 6, DocumentNumber = "TXS-BH-6", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Govt Portal Processing", PaymentStatus = "success", Applicants = { MakeApplicant(106, "P10006", "Indian", "900006") } };

        var opts = new TestOptionsMonitor<VisaAgentOptions>(new VisaAgentOptions
        {
            PortalSync = new VisaPortalSyncOptions
            {
                Enabled = true,
                BatchSize = 20,
                DelayBetweenChecksMs = 0,
                AutoMoveToGovtProcessing = true,
                AutoApplyApproval = true,
                AutoApplyRejection = true
            }
        });

        var svc = new VisaPortalSyncService(db, sales, checker, new NoopAssignmentService(), new NoopViewHistoryService(), opts, NullLogger<VisaPortalSyncService>.Instance);
        var res = await svc.RunDueBatchAsync(null, null, CancellationToken.None);

        Assert.Equal(5, res.CandidateCount); // UAE #5 excluded
        Assert.Equal(5, res.CheckedCount);
        Assert.Equal(new[] { 1L }, sales.ApprovedIds);
        Assert.Equal(new[] { 2L }, sales.RejectedPendingIds);
        Assert.Equal(new[] { 3L, 4L }, sales.MovedGovtProcessingIds.OrderBy(x => x));
        Assert.DoesNotContain(5L, sales.ApprovedIds);
        Assert.DoesNotContain(6L, sales.ApprovedIds);
        Assert.DoesNotContain(6L, sales.RejectedPendingIds);

        var mon6 = await db.VisaMonitoringStates.FirstAsync(m => m.EntityId == 6 && m.ApplicantId == null);
        Assert.True(mon6.RequiresManualReview);
        Assert.Equal("IdentityMismatch", mon6.LastFailureOutcome);
        Assert.Equal("Mismatch", mon6.LastFailureMessage);

        // #1 is Approved (payment-required stage), so monitoring MUST remain enabled with NextCheckAtUtc scheduled until Printed
        var mon1 = await db.VisaMonitoringStates.FirstAsync(m => m.EntityId == 1 && m.ApplicantId == null);
        Assert.True(mon1.MonitoringEnabled);
        Assert.Null(mon1.LastFailureMessage);
        Assert.NotNull(mon1.NextCheckAtUtc);

        // Verify InternalVisaStatusProjectionService sets CheckedByAi = true for batch items
        var projSvc = new InternalVisaStatusProjectionService(readDb);
        var batchProj = await projSvc.GetVisaStatusBatchAsync(new[] { 1L, 2L, 3L }, CancellationToken.None);
        Assert.All(batchProj, b => Assert.True(b.CheckedByAi));
        Assert.Equal("Approved", batchProj.Single(b => b.EntityId == 1).GovernmentStatus);
        Assert.Equal("Rejected", batchProj.Single(b => b.EntityId == 2).GovernmentStatus);
    }

    [Fact]
    public async Task PrintedTransition_MonitorsApprovedUntilPrinted_RespectsMultiApplicant_AndStopsMonitoringWhenPrinted()
    {
        var (db, _) = CreateDbs();
        await using var _write = db;
        var sales = new FakeSalesClient();
        var checker = new StubCheckerClient
        {
            Handler = req => req.GovernmentApplicationNo switch
            {
                "910001" => new OperationsVisaCheckResponse(true, "Success", "Printed", "Please print your Visa.", "url", DateTime.UtcNow, 20, false, true, null, "Printed"),
                "910002" => new OperationsVisaCheckResponse(true, "Success", "Printed", "Please print your Visa.", "url", DateTime.UtcNow, 20, false, true, null, "Printed"),
                "910003" => new OperationsVisaCheckResponse(true, "Success", "Approved", "Pay for Application", "url", DateTime.UtcNow, 20, false, true, null, "Approved"),
                _ => new OperationsVisaCheckResponse(true, "Success", "Printed", "Please print your Visa.", "url", DateTime.UtcNow, 20, false, true, null, "Printed")
            }
        };

        // #10 Already Approved in Sales, now Printed in portal -> MarkVisaPrinted & stop monitoring
        sales.Summaries.Add(new VisaApplicationSummaryResponse { Id = 10, DocumentNumber = "TXS-BH-10", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Approved", PaymentStatus = "success" });
        sales.Details[10] = new VisaApplicationDetailResponse { Id = 10, DocumentNumber = "TXS-BH-10", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Approved", PaymentStatus = "success", Applicants = { MakeApplicant(201, "P20001", "Indian", "910001") } };

        // #11 Multi-applicant mixed Printed + Approved -> stay Approved, keep monitoring
        sales.Summaries.Add(new VisaApplicationSummaryResponse { Id = 11, DocumentNumber = "TXS-BH-11", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Approved", PaymentStatus = "success" });
        sales.Details[11] = new VisaApplicationDetailResponse { Id = 11, DocumentNumber = "TXS-BH-11", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Approved", PaymentStatus = "success", Applicants = { MakeApplicant(202, "P20002", "Indian", "910002"), MakeApplicant(203, "P20003", "Indian", "910003") } };

        var opts = new TestOptionsMonitor<VisaAgentOptions>(new VisaAgentOptions
        {
            PortalSync = new VisaPortalSyncOptions
            {
                Enabled = true,
                BatchSize = 20,
                DelayBetweenChecksMs = 0,
                AutoApplyApproval = true,
                AutoApplyPrinted = true,
                AutoApplyRejection = true
            }
        });

        var svc = new VisaPortalSyncService(db, sales, checker, new NoopAssignmentService(), new NoopViewHistoryService(), opts, NullLogger<VisaPortalSyncService>.Instance);
        var res = await svc.RunDueBatchAsync(null, null, CancellationToken.None);

        Assert.Equal(2, res.CheckedCount);
        Assert.Equal(new[] { 10L }, sales.PrintedIds);
        Assert.DoesNotContain(11L, sales.PrintedIds);

        var mon10 = await db.VisaMonitoringStates.FirstAsync(m => m.EntityId == 10 && m.ApplicantId == null);
        Assert.Equal("Printed", mon10.GovernmentStatus);
        Assert.False(mon10.MonitoringEnabled);
        Assert.Null(mon10.NextCheckAtUtc);

        var mon11 = await db.VisaMonitoringStates.FirstAsync(m => m.EntityId == 11 && m.ApplicantId == null);
        Assert.Equal("Approved", mon11.GovernmentStatus);
        Assert.True(mon11.MonitoringEnabled);
        Assert.NotNull(mon11.NextCheckAtUtc);

        // Next cycle must skip #10 because GovernmentStatus == Printed (terminal)
        checker.CheckedRefs.Clear();
        await svc.RunDueBatchAsync(null, null, CancellationToken.None);
        Assert.DoesNotContain("910001", checker.CheckedRefs);
    }

    [Fact]
    public async Task MissingDetailsFilterAndResetCooldown_FiltersMissingDetailsAndResetsNextCheck()
    {
        var (db, readDb) = CreateDbs();
        await using var _write = db;
        await using var _read = readDb;
        var sales = new FakeSalesClient();
        var checker = new StubCheckerClient
        {
            Handler = _ => new OperationsVisaCheckResponse(true, "Success", "Under Review", "Submitted", "url", DateTime.UtcNow, 15, false, true, null, "Under Review")
        };

        // #20 missing DOB/Nationality -> MissingApplicantData
        sales.Summaries.Add(new VisaApplicationSummaryResponse { Id = 20, DocumentNumber = "TXS-BH-20", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Govt Portal Processing", PaymentStatus = "success" });
        sales.Details[20] = new VisaApplicationDetailResponse
        {
            Id = 20,
            DocumentNumber = "TXS-BH-20",
            CountryName = "Bahrain",
            VisaPackName = "Bahrain 14D",
            ClientType = "customer",
            ProcessingStatus = "Govt Portal Processing",
            PaymentStatus = "success",
            Applicants = { MakeApplicant(301, "P30001", "Indian", "920001") with { Nationality = null, Dob = null } }
        };

        // #21 valid Under Review visa
        sales.Summaries.Add(new VisaApplicationSummaryResponse { Id = 21, DocumentNumber = "TXS-BH-21", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Govt Portal Processing", PaymentStatus = "success" });
        sales.Details[21] = new VisaApplicationDetailResponse
        {
            Id = 21,
            DocumentNumber = "TXS-BH-21",
            CountryName = "Bahrain",
            VisaPackName = "Bahrain 14D",
            ClientType = "customer",
            ProcessingStatus = "Govt Portal Processing",
            PaymentStatus = "success",
            Applicants = { MakeApplicant(302, "P30002", "Indian", "920002") }
        };

        var opts = new TestOptionsMonitor<VisaAgentOptions>(new VisaAgentOptions
        {
            PortalSync = new VisaPortalSyncOptions { Enabled = true, BatchSize = 20, DelayBetweenChecksMs = 0, PerVisaCooldownMinutes = 120 }
        });

        var svc = new VisaPortalSyncService(db, sales, checker, new NoopAssignmentService(), new NoopViewHistoryService(), opts, NullLogger<VisaPortalSyncService>.Instance);
        await svc.RunDueBatchAsync(null, null, CancellationToken.None);

        var querySvc = new VisaAgentQueryService(readDb, sales, new NoopAssignmentService(), new NoopViewHistoryService(), opts);
        var missingRes = await querySvc.GetSystemTrackedVisasAsync(filter: "missing", search: null, page: 1, pageSize: 20, CancellationToken.None);
        Assert.Equal(1, missingRes.Counts.MissingDetailsCount);
        Assert.Single(missingRes.Items);
        Assert.Equal(20L, missingRes.Items[0].EntityId);
        Assert.Equal("MissingApplicantData", missingRes.Items[0].LastFailureOutcome);
        Assert.False(missingRes.Items[0].IsDueNow);

        // Operator fills details and saves with Reset Next Check
        var resetCount = await svc.ResetMonitoringCooldownForVisaAsync(20L, 301L, CancellationToken.None);
        Assert.True(resetCount >= 1);

        var afterMissing = await querySvc.GetSystemTrackedVisasAsync(filter: "missing", search: null, page: 1, pageSize: 20, CancellationToken.None);
        Assert.Equal(0, afterMissing.Counts.MissingDetailsCount);
        Assert.Empty(afterMissing.Items);

        var dueRes = await querySvc.GetSystemTrackedVisasAsync(filter: "due", search: null, page: 1, pageSize: 20, CancellationToken.None);
        Assert.Contains(dueRes.Items, x => x.EntityId == 20L && x.IsDueNow && !x.RequiresManualReview && x.ConsecutiveFailures == 0);
    }

    [Fact]
    public async Task DealClosed_BahrainApprovedVisa_RemainsVisibleAndTracked_UntilOperationClosed()
    {
        var (db, readDb) = CreateDbs();
        await using var _write = db;
        await using var _read = readDb;
        var sales = new FakeSalesClient();
        var checker = new StubCheckerClient
        {
            Handler = _ => new OperationsVisaCheckResponse(
                true, "Success", "Printed", "Please print your Visa.",
                "https://www.evisa.gov.bh/VISA/visaInput?nav=E01&E01=e",
                DateTime.UtcNow, 95, true, true, null, "Printed")
        };

        // #30 Deal-closed but Approved Bahrain visa (must remain visible and polled until Printed)
        sales.Summaries.Add(new VisaApplicationSummaryResponse
        {
            Id = 30,
            DocumentNumber = "TXSVISA217199",
            CountryName = "BAHRAIN",
            VisaPackName = "Bahrain 14D",
            ClientType = "customer",
            ProcessingStatus = "Approved",
            PaymentStatus = "success",
            IsDealClosed = true,
            OperationClosed = false
        });
        sales.Details[30] = new VisaApplicationDetailResponse
        {
            Id = 30,
            DocumentNumber = "TXSVISA217199",
            CountryName = "BAHRAIN",
            VisaPackName = "Bahrain 14D",
            ClientType = "customer",
            ProcessingStatus = "Approved",
            PaymentStatus = "success",
            IsDealClosed = true,
            OperationClosed = false,
            Applicants = { MakeApplicant(401, "AD771596", "Indian", "930001") }
        };

        // #31 Operationally closed Bahrain visa (visible in list if matched, but not due and not polled)
        sales.Summaries.Add(new VisaApplicationSummaryResponse
        {
            Id = 31,
            DocumentNumber = "TXSVISA217200",
            CountryName = "BAHRAIN",
            VisaPackName = "Bahrain 14D",
            ClientType = "customer",
            ProcessingStatus = "Approved",
            PaymentStatus = "success",
            IsDealClosed = true,
            OperationClosed = true
        });
        sales.Details[31] = new VisaApplicationDetailResponse
        {
            Id = 31,
            DocumentNumber = "TXSVISA217200",
            CountryName = "BAHRAIN",
            VisaPackName = "Bahrain 14D",
            ClientType = "customer",
            ProcessingStatus = "Approved",
            PaymentStatus = "success",
            IsDealClosed = true,
            OperationClosed = true,
            Applicants = { MakeApplicant(402, "AD771597", "Indian", "930002") }
        };

        var opts = new TestOptionsMonitor<VisaAgentOptions>(new VisaAgentOptions
        {
            PortalSync = new VisaPortalSyncOptions
            {
                Enabled = true,
                AutoApplyApproval = true,
                AutoApplyPrinted = true,
                AutoApplyRejection = true,
                BatchSize = 20,
                DelayBetweenChecksMs = 0,
                PerVisaCooldownMinutes = 120
            }
        });

        var querySvc = new VisaAgentQueryService(readDb, sales, new NoopAssignmentService(), new NoopViewHistoryService(), opts);
        var beforeSearch = await querySvc.GetSystemTrackedVisasAsync(filter: "all", search: "TXSVISA217199", page: 1, pageSize: 20, CancellationToken.None);
        var trackedBefore = Assert.Single(beforeSearch.Items);
        Assert.Equal(30L, trackedBefore.EntityId);
        Assert.True(trackedBefore.IsDueNow);

        var opClosedSearch = await querySvc.GetSystemTrackedVisasAsync(filter: "all", search: "TXSVISA217200", page: 1, pageSize: 20, CancellationToken.None);
        var trackedOpClosed = Assert.Single(opClosedSearch.Items);
        Assert.False(trackedOpClosed.IsDueNow);

        var svc = new VisaPortalSyncService(db, sales, checker, new NoopAssignmentService(), new NoopViewHistoryService(), opts, NullLogger<VisaPortalSyncService>.Instance);
        var batch = await svc.RunDueBatchAsync(null, null, CancellationToken.None);

        Assert.Equal(1, batch.CandidateCount);
        Assert.Equal(1, batch.CheckedCount);
        Assert.Equal(new[] { 30L }, sales.PrintedIds);
        Assert.Equal(new[] { "930001" }, checker.CheckedRefs);
    }

    [Fact]
    public async Task GetSystemTrackedVisasAsync_FiltersBySalesman_AndReturnsFullSalesmenList()
    {
        var (_, readDb) = CreateDbs();
        await using var _read = readDb;
        var sales = new FakeSalesClient();

        sales.Summaries.AddRange(new[]
        {
            new VisaApplicationSummaryResponse { Id = 41, DocumentNumber = "TXSVISA-41", SalesmanName = "Sharafudheen Thayyil", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Approved", PaymentStatus = "Paid" },
            new VisaApplicationSummaryResponse { Id = 42, DocumentNumber = "TXSVISA-42", SalesmanName = "Afsal K", CountryName = "Bahrain", VisaPackName = "Bahrain 14D", ClientType = "customer", ProcessingStatus = "Printed", PaymentStatus = "Paid" },
            new VisaApplicationSummaryResponse { Id = 43, DocumentNumber = "TXSVISA-43", SalesmanName = "Sharafudheen Thayyil", CountryName = "Bahrain", VisaPackName = "Bahrain 1Y", ClientType = "customer", ProcessingStatus = "Govt Portal Processing", PaymentStatus = "Paid" }
        });

        var opts = new TestOptionsMonitor<VisaAgentOptions>(new VisaAgentOptions());
        var querySvc = new VisaAgentQueryService(readDb, sales, new NoopAssignmentService(), new NoopViewHistoryService(), opts);

        var filtered = await querySvc.GetSystemTrackedVisasAsync(filter: "all", search: null, page: 1, pageSize: 20, CancellationToken.None, salesman: "sharafudheen thayyil");

        Assert.Equal(2, filtered.TotalCount);
        Assert.Equal(2, filtered.Counts.TotalBahrainCount);
        Assert.Equal(1, filtered.Counts.AwaitingPrintCount);
        Assert.All(filtered.Items, i => Assert.Equal("Sharafudheen Thayyil", i.SalesmanName));
        Assert.Equal(new[] { "Afsal K", "Sharafudheen Thayyil" }, filtered.Salesmen);
    }

    [Fact]
    public async Task SyncSingleVisaAsync_WhenNpraNeedsCorrection_UpdatesErpStatusKeepPollingAndTransitionsBack()
    {
        var (writeDb, readDb) = CreateDbs();
        await using var _write = writeDb;
        await using var _read = readDb;

        var sales = new FakeSalesClient();
        sales.Summaries.Add(new VisaApplicationSummaryResponse
        {
            Id = 55,
            DocumentNumber = "TXSVISA438800",
            SalesmanName = "Tester",
            CountryName = "Bahrain",
            VisaPackName = "Bahrain 14D",
            ClientType = "customer",
            ProcessingStatus = "Govt Portal Processing",
            PaymentStatus = "Paid"
        });
        sales.Details[55] = new VisaApplicationDetailResponse
        {
            Id = 55,
            DocumentNumber = "TXSVISA438800",
            CountryName = "Bahrain",
            VisaPackName = "Bahrain 14D",
            ClientType = "customer",
            ProcessingStatus = "Govt Portal Processing",
            PaymentStatus = "Paid",
            Applicants = { MakeApplicant(5501, "AN670161", "India", "9600370") }
        };

        var checkPhase = 0;
        var checker = new StubCheckerClient
        {
            Handler = _ => checkPhase == 0
                ? new OperationsVisaCheckResponse(true, "Success", "Needs Correction", "The application has been sent back by NPRA for correction.", "https://www.evisa.gov.bh/VISA/visaInput", DateTime.UtcNow, 100, true, true, null, "Needs Correction")
                : new OperationsVisaCheckResponse(true, "Success", "Under Review", "This visa has not yet been approved.", "https://www.evisa.gov.bh/VISA/visaInput", DateTime.UtcNow, 100, true, true, null, "Under Review")
        };

        var opts = new TestOptionsMonitor<VisaAgentOptions>(new VisaAgentOptions());
        var syncSvc = new VisaPortalSyncService(writeDb, sales, checker, new NoopAssignmentService(), new NoopViewHistoryService(), opts, NullLogger<VisaPortalSyncService>.Instance);
        var querySvc = new VisaAgentQueryService(readDb, sales, new NoopAssignmentService(), new NoopViewHistoryService(), opts);

        var firstResult = await syncSvc.SyncSingleVisaAsync(55, 1, CancellationToken.None);
        Assert.NotNull(firstResult);
        Assert.Equal("Success", firstResult!.Outcome);
        Assert.Equal("Needs Correction", firstResult.DetectedGovernmentStatus);
        Assert.Equal("Needs Correction", firstResult.AppliedProcessingStatus);
        Assert.Contains(55L, sales.NeedsCorrectionIds);

        var monState = writeDb.VisaMonitoringStates.Single(m => m.EntityId == 55 && m.ApplicantId == null);
        Assert.Equal("Needs Correction", monState.GovernmentStatus);
        Assert.True(monState.MonitoringEnabled);
        Assert.False(monState.RequiresManualReview);
        Assert.Equal(0, monState.ConsecutiveFailures);

        var filtered = await querySvc.GetSystemTrackedVisasAsync("needs_correction", null, 1, 20, CancellationToken.None);
        Assert.Equal(1, filtered.TotalCount);
        Assert.Equal(1, filtered.Counts.NeedsCorrectionCount);
        Assert.Equal("Needs Correction", Assert.Single(filtered.Items).GovernmentStatus);

        // Once corrected on NPRA, next check seeing Under Review moves ERP status back to Govt Portal Processing
        checkPhase = 1;
        var secondResult = await syncSvc.SyncSingleVisaAsync(55, 1, CancellationToken.None);
        Assert.NotNull(secondResult);
        Assert.Equal("Under Review", secondResult!.DetectedGovernmentStatus);
        Assert.Equal("Govt Portal Processing", secondResult.AppliedProcessingStatus);
        Assert.Contains(55L, sales.MovedGovtProcessingIds);
    }
}
