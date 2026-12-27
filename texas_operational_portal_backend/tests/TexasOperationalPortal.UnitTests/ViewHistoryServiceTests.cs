using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Features.ViewHistory;
using TexasOperationalPortal.Contracts.Bookings;
using TexasOperationalPortal.Contracts.Common;
using TexasOperationalPortal.Contracts.Dashboard;
using TexasOperationalPortal.Contracts.ViewHistory;
using TexasOperationalPortal.Domain.Entities;
using TexasOperationalPortal.Infrastructure.Persistence;

namespace TexasOperationalPortal.UnitTests;

public sealed class ViewHistoryServiceTests
{
    private static OperationalDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<OperationalDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        return new OperationalDbContext(options);
    }

    [Fact]
    public async Task GetSummaryListAsync_ShouldHydrateLiveProcessingStatusFromSalesClient()
    {
        using var db = CreateDbContext();
        db.Users.Add(new OperationalUser
        {
            Id = 10,
            Name = "Receptionist A",
            Email = "rec@texas.com",
            PasswordHash = "hash",
            UserType = UserType.Receptionist
        });
        await db.SaveChangesAsync();

        var stubClient = new StubSalesOperationsClient(_ =>
            Task.FromResult<IReadOnlyList<BatchProcessingStatusItem>>(new[]
            {
                new BatchProcessingStatusItem("Visa", 42, "Govt Portal Processing", false)
            }));

        var sut = new ViewHistoryService(db, stubClient);
        await sut.TrackViewAsync(10, new TrackApplicationViewRequest("Visa", 42, "TXSVISA000042", "John Doe", "under review"));

        var result = await sut.GetSummaryListAsync(new ViewHistoryQueryFilter());

        var item = Assert.Single(result.Items);
        Assert.Equal("Govt Portal Processing", item.LastProcessingStatus);
    }

    [Fact]
    public async Task GetSummaryListAsync_ShouldFallbackToStoredStatusWhenSalesClientThrows()
    {
        using var db = CreateDbContext();
        db.Users.Add(new OperationalUser
        {
            Id = 11,
            Name = "Operator B",
            Email = "op@texas.com",
            PasswordHash = "hash",
            UserType = UserType.Operations
        });
        await db.SaveChangesAsync();

        var stubClient = new StubSalesOperationsClient(_ => throw new InvalidOperationException("Sales service down"));
        var sut = new ViewHistoryService(db, stubClient);
        await sut.TrackViewAsync(11, new TrackApplicationViewRequest("Visa", 77, "TXSVISA000077", "Jane Doe", "Operator Work Complete"));

        var result = await sut.GetSummaryListAsync(new ViewHistoryQueryFilter());

        var item = Assert.Single(result.Items);
        Assert.Equal("Operator Work Complete", item.LastProcessingStatus);
    }

    [Fact]
    public async Task GetSummaryEventsAsync_ShouldHydrateSummaryWithLiveProcessingStatus()
    {
        using var db = CreateDbContext();
        db.Users.Add(new OperationalUser
        {
            Id = 12,
            Name = "Receptionist C",
            Email = "rec2@texas.com",
            PasswordHash = "hash",
            UserType = UserType.Receptionist
        });
        await db.SaveChangesAsync();

        var stubClient = new StubSalesOperationsClient(_ =>
            Task.FromResult<IReadOnlyList<BatchProcessingStatusItem>>(new[]
            {
                new BatchProcessingStatusItem("Visa", 99, "approved", false)
            }));

        var sut = new ViewHistoryService(db, stubClient);
        var tracked = await sut.TrackViewAsync(12, new TrackApplicationViewRequest("Visa", 99, "TXSVISA000099", "Samir", "Operator Work Complete"));

        var detail = await sut.GetSummaryEventsAsync(tracked.SummaryId!.Value);

        Assert.NotNull(detail);
        Assert.Equal("approved", detail!.Summary.LastProcessingStatus);
        var ev = Assert.Single(detail.Events);
        Assert.Equal("Operator Work Complete", ev.ProcessingStatusAtView);
    }

    [Fact]
    public async Task RecordPortalCheckAsync_ShouldEnforceTwoHourPerApplicationCooldown()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(
            new OperationalUser { Id = 20, Name = "Rec One", Email = "r1@texas.com", PasswordHash = "hash", UserType = UserType.Receptionist },
            new OperationalUser { Id = 21, Name = "Rec Two", Email = "r2@texas.com", PasswordHash = "hash", UserType = UserType.Receptionist });
        await db.SaveChangesAsync();

        var sut = new ViewHistoryService(db);

        var first = await sut.RecordPortalCheckAsync(20, "Visa", 500, "TXSVISA000500", "Customer A", "Govt Portal Processing", bypassCooldown: true);
        Assert.True(first.Recorded);
        Assert.Equal(200, first.StatusCode);
        Assert.Equal(1, first.PortalCheckCount);

        // Second Receptionist on the same visa within 2 hours should be blocked (per-application cooldown)
        var second = await sut.RecordPortalCheckAsync(21, "Visa", 500, "TXSVISA000500", "Customer A", "Govt Portal Processing", bypassCooldown: false);
        Assert.False(second.Recorded);
        Assert.Equal(429, second.StatusCode);

        var status = await sut.GetLatestPortalCheckAsync("Visa", 500);
        Assert.False(status.CanCheckNow);
        Assert.Equal("Rec One", status.LastCheckedByName);
    }

    [Fact]
    public async Task RecordPortalCheckAsync_ShouldAllowRecheckAfterTwoHoursAndLogPortalCheckEvent()
    {
        using var db = CreateDbContext();
        db.Users.Add(new OperationalUser
        {
            Id = 22,
            Name = "Rec Three",
            Email = "r3@texas.com",
            PasswordHash = "hash",
            UserType = UserType.Receptionist
        });
        var oldCheckTime = DateTime.UtcNow.AddHours(-2).AddMinutes(-5);
        db.ApplicationViewSummaries.Add(new ApplicationViewSummary
        {
            ServiceType = "Visa",
            EntityId = 501,
            DocumentNumber = "TXSVISA000501",
            CustomerName = "Customer B",
            LastProcessingStatus = "Govt Portal Processing",
            ViewerUserId = 22,
            ViewerName = "Rec Three",
            ViewerRole = "Receptionist",
            VisitCount = 1,
            PortalCheckCount = 1,
            FirstViewedAtUtc = oldCheckTime,
            LastViewedAtUtc = oldCheckTime,
            LastPortalCheckedAtUtc = oldCheckTime
        });
        await db.SaveChangesAsync();

        var sut = new ViewHistoryService(db);

        var statusBefore = await sut.GetLatestPortalCheckAsync("Visa", 501);
        Assert.True(statusBefore.CanCheckNow);

        var recheck = await sut.RecordPortalCheckAsync(22, "Visa", 501, "TXSVISA000501", "Customer B", "Govt Portal Processing", bypassCooldown: false);
        Assert.True(recheck.Recorded);
        Assert.Equal(2, recheck.PortalCheckCount);
        Assert.Equal(2, recheck.VisitCount);

        var detail = await sut.GetSummaryEventsAsync(recheck.SummaryId!.Value);
        Assert.NotNull(detail);
        var ev = Assert.Single(detail!.Events);
        Assert.Equal("PortalCheck", ev.EventType);
        Assert.Equal("Govt Portal Processing", ev.ProcessingStatusAtView);
    }

    [Fact]
    public async Task GetSummaryListAsync_And_GetTimelineEventsAsync_ShouldHydratePassportNumber()
    {
        using var db = CreateDbContext();
        db.Users.Add(new OperationalUser
        {
            Id = 20,
            Name = "Receptionist P",
            Email = "recp@texas.com",
            PasswordHash = "hash",
            UserType = UserType.Receptionist
        });
        await db.SaveChangesAsync();

        var stubClient = new StubSalesOperationsClient(_ =>
            Task.FromResult<IReadOnlyList<BatchProcessingStatusItem>>(new[]
            {
                new BatchProcessingStatusItem("Visa", 501, "Govt Portal Processing", false, "AI948358")
            }));

        var sut = new ViewHistoryService(db, stubClient);
        await sut.TrackViewAsync(20, new TrackApplicationViewRequest("Visa", 501, "TXSVISA000501", "Hassan Raza", "under review"));

        var summary = await sut.GetSummaryListAsync(new ViewHistoryQueryFilter());
        var summaryItem = Assert.Single(summary.Items);
        Assert.Equal("AI948358", summaryItem.PassportNumber);

        var timeline = await sut.GetTimelineEventsAsync(new ViewHistoryQueryFilter());
        var eventItem = Assert.Single(timeline.Items);
        Assert.Equal("AI948358", eventItem.PassportNumber);

        var detail = await sut.GetSummaryEventsAsync(summaryItem.SummaryId);
        Assert.NotNull(detail);
        Assert.Equal("AI948358", detail!.Summary.PassportNumber);
    }

    [Fact]
    public async Task GetSummaryListAsync_And_GetTimelineEventsAsync_ShouldSearchByPassportNumber()
    {
        using var db = CreateDbContext();
        db.Users.Add(new OperationalUser
        {
            Id = 21,
            Name = "Operator P",
            Email = "opp@texas.com",
            PasswordHash = "hash",
            UserType = UserType.Operations
        });
        await db.SaveChangesAsync();

        var stubClient = new StubSalesOperationsClient(
            _ => Task.FromResult<IReadOnlyList<BatchProcessingStatusItem>>(new[]
            {
                new BatchProcessingStatusItem("Visa", 601, "under review", false, "PP111222"),
                new BatchProcessingStatusItem("Visa", 602, "under review", false, "ZZ999888")
            }),
            query => Task.FromResult<IReadOnlyList<long>>(
                query.Contains("PP111", StringComparison.OrdinalIgnoreCase) ? new long[] { 601 } : Array.Empty<long>()));

        var sut = new ViewHistoryService(db, stubClient);
        await sut.TrackViewAsync(21, new TrackApplicationViewRequest("Visa", 601, "TXSVISA000601", "Alice One", "under review"));
        await sut.TrackViewAsync(21, new TrackApplicationViewRequest("Visa", 602, "TXSVISA000602", "Bob Two", "under review"));

        var summary = await sut.GetSummaryListAsync(new ViewHistoryQueryFilter { Search = "PP111" });
        var summaryItem = Assert.Single(summary.Items);
        Assert.Equal(601, summaryItem.EntityId);
        Assert.Equal("PP111222", summaryItem.PassportNumber);

        var timeline = await sut.GetTimelineEventsAsync(new ViewHistoryQueryFilter { Search = "PP111" });
        var eventItem = Assert.Single(timeline.Items);
        Assert.Equal(601, eventItem.EntityId);
        Assert.Equal("PP111222", eventItem.PassportNumber);
    }

    [Fact]
    public async Task RecordActionAsync_ShouldLogApproveRejectAndFilterTimelineByEventType()
    {
        using var db = CreateDbContext();
        db.Users.AddRange(
            new OperationalUser
            {
                Id = 30,
                Name = "Receptionist A",
                Email = "reca@texas.com",
                PasswordHash = "hash",
                UserType = UserType.Receptionist
            },
            new OperationalUser
            {
                Id = 31,
                Name = "Ops Admin",
                Email = "admin@texas.com",
                PasswordHash = "hash",
                UserType = UserType.Admin
            });
        await db.SaveChangesAsync();

        var sut = new ViewHistoryService(db);
        await sut.TrackViewAsync(30, new TrackApplicationViewRequest("Visa", 701, "TXSVISA000701", "Client A", "Operator Work Complete"));
        await sut.RecordActionAsync(30, "Visa", 701, "Approved", "TXSVISA000701", "Client A", "approved");
        await sut.RecordActionAsync(31, "Visa", 702, "Rejected", "TXSVISA000702", "Client B", "reject pending");

        var approvedOnly = await sut.GetTimelineEventsAsync(new ViewHistoryQueryFilter { EventType = "Approved" });
        var approvedEv = Assert.Single(approvedOnly.Items);
        Assert.Equal("Receptionist A", approvedEv.ViewerName);
        Assert.Equal("Approved", approvedEv.EventType);
        Assert.Equal("approved", approvedEv.ProcessingStatusAtView);

        var rejectedOnly = await sut.GetTimelineEventsAsync(new ViewHistoryQueryFilter { EventType = "Rejected" });
        var rejectedEv = Assert.Single(rejectedOnly.Items);
        Assert.Equal("Ops Admin", rejectedEv.ViewerName);
        Assert.Equal("Admin", rejectedEv.ViewerRole);
        Assert.Equal("Rejected", rejectedEv.EventType);
    }

    [Fact]
    public async Task RecordActionAsync_ShouldReuseDocumentAndCustomerFallbackWhenOmitted()
    {
        using var db = CreateDbContext();
        db.Users.Add(new OperationalUser
        {
            Id = 32,
            Name = "Operator X",
            Email = "opx@texas.com",
            PasswordHash = "hash",
            UserType = UserType.Operations
        });
        await db.SaveChangesAsync();

        var sut = new ViewHistoryService(db);
        await sut.TrackViewAsync(32, new TrackApplicationViewRequest("Visa", 703, "TXSVISA000703", "Client C", "under review"));
        await sut.RecordActionAsync(32, "Visa", 703, "OperatorWorkComplete", processingStatus: "Operator Work Complete");

        var events = await sut.GetTimelineEventsAsync(new ViewHistoryQueryFilter { EventType = "OperatorWorkComplete" });
        var ev = Assert.Single(events.Items);
        Assert.Equal("TXSVISA000703", ev.DocumentNumber);
        Assert.Equal("Client C", ev.CustomerName);
        Assert.Equal("OperatorWorkComplete", ev.EventType);
    }

    private sealed class StubSalesOperationsClient : ISalesOperationsClient
    {
        private readonly Func<IReadOnlyList<BatchProcessingStatusLookupItem>, Task<IReadOnlyList<BatchProcessingStatusItem>>> _batchHandler;
        private readonly Func<string, Task<IReadOnlyList<long>>>? _passportSearchHandler;

        public StubSalesOperationsClient(
            Func<IReadOnlyList<BatchProcessingStatusLookupItem>, Task<IReadOnlyList<BatchProcessingStatusItem>>> batchHandler,
            Func<string, Task<IReadOnlyList<long>>>? passportSearchHandler = null)
        {
            _batchHandler = batchHandler;
            _passportSearchHandler = passportSearchHandler;
        }

        public Task<IReadOnlyList<BatchProcessingStatusItem>> GetBatchProcessingStatusesAsync(
            IReadOnlyList<BatchProcessingStatusLookupItem> items,
            CancellationToken ct = default) => _batchHandler(items);

        public Task<IReadOnlyList<long>> SearchVisaIdsByPassportAsync(
            string query,
            CancellationToken ct = default) =>
            _passportSearchHandler is not null
                ? _passportSearchHandler(query)
                : Task.FromResult<IReadOnlyList<long>>(Array.Empty<long>());

        public Task<OperationalStatusCountsResponse> GetOperationalStatusCountsAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<PagedResponse<VisaApplicationSummaryResponse>> GetVisaApplicationsAsync(int page, int pageSize, string? status, string? search, CancellationToken ct) => throw new NotImplementedException();
        public Task<VisaApplicationDetailResponse?> GetVisaApplicationDetailsAsync(long id, CancellationToken ct) => throw new NotImplementedException();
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
    }
}
