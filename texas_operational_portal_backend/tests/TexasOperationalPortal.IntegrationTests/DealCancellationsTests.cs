using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Contracts.Auth;
using TexasOperationalPortal.Contracts.Bookings;
using TexasOperationalPortal.Domain.Entities;
using TexasOperationalPortal.Infrastructure.Persistence;
using Xunit;

namespace TexasOperationalPortal.IntegrationTests;

[Collection("OperationalApi")]
public class DealCancellationsTests : IClassFixture<OperationalApiTestFactory>, IAsyncLifetime
{
    private readonly OperationalApiTestFactory _factory;
    private readonly HttpClient _client;

    public DealCancellationsTests(OperationalApiTestFactory factory)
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
        _factory.SalesClientMock.Reset();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();

        if (!await db.Users.AnyAsync(u => u.Email == "op.dealcancel@texasconnect.site"))
        {
            db.Users.Add(new OperationalUser
            {
                Name = "Operator One",
                Email = "op.dealcancel@texasconnect.site",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("Operator@123"),
                UserType = UserType.Operations,
                IsActive = true,
                PermissionsJson = "[\"visas\", \"vfs\", \"holidays\"]"
            });
            await db.SaveChangesAsync();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<string> LoginAndGetTokenAsync(string email, string password)
    {
        var res = await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
        res.EnsureSuccessStatusCode();
        var auth = await res.Content.ReadFromJsonAsync<LoginResponse>();
        return auth!.AccessToken;
    }

    [Fact]
    public async Task OperatorRequest_StaysPending_And_AdminApprove_TriggersRecredit()
    {
        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationDetailsAsync(21, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VisaApplicationDetailResponse
            {
                Id = 21,
                DocumentNumber = "TXSVISA-0021",
                UserId = 1,
                SalesmanName = "Faisal Salesman",
                ClientType = "customer",
                HeadId = 10,
                HeadName = "Ali Customer",
                ProcessingStatus = "pending",
                PaymentStatus = "success",
                PayableAmount = 125.500m,
                OperationClosed = false
            });

        _factory.SalesClientMock
            .Setup(c => c.ExecuteDealCancelAsync("Visa", 21, It.IsAny<long>(), It.IsAny<string?>(), 0m, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DealCancelExecutionResult(true, 200, null, 0m, 125.500m, 0m));

        var opToken = await LoginAndGetTokenAsync("op.dealcancel@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);

        // 1. Operator submits Deal Cancel -> Pending
        var createRes = await _client.PostAsJsonAsync("/api/deal-cancellations", new CreateDealCancellationRequest("Visa", 21, "Client cancelled"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.NotNull(created);
        Assert.Equal("Pending", created!.Status);
        Assert.Equal(125.500m, created.PayableAmount);
        Assert.Equal("Faisal Salesman", created.SalesmanName);

        // 2. Duplicate Pending must fail with 409
        var dupRes = await _client.PostAsJsonAsync("/api/deal-cancellations", new CreateDealCancellationRequest("Visa", 21, "Again"));
        Assert.Equal(HttpStatusCode.Conflict, dupRes.StatusCode);

        // 3. Operator cannot access Admin endpoints
        var opListRes = await _client.GetAsync("/api/deal-cancellations");
        Assert.Equal(HttpStatusCode.Forbidden, opListRes.StatusCode);
        var opApproveRes = await _client.PostAsJsonAsync($"/api/deal-cancellations/{created.Id}/approve", new ReviewDealCancellationRequest("Try"));
        Assert.Equal(HttpStatusCode.Forbidden, opApproveRes.StatusCode);

        // 4. Admin lists pending count & approves
        var adminToken = await LoginAndGetTokenAsync("admin@texasconnect.site", "Admin@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var listRes = await _client.GetAsync("/api/deal-cancellations?status=Pending");
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var list = await listRes.Content.ReadFromJsonAsync<DealCancellationListResponse>();
        Assert.NotNull(list);
        Assert.Equal(1, list!.Summary.PendingCount);
        Assert.Equal(125.500m, list.Summary.PendingTotalAmount);
        Assert.Contains(list.Items, i => i.Id == created.Id && i.SalesmanName == "Faisal Salesman");

        var approveRes = await _client.PostAsJsonAsync($"/api/deal-cancellations/{created.Id}/approve", new ReviewDealCancellationRequest("Approved by admin"));
        Assert.Equal(HttpStatusCode.OK, approveRes.StatusCode);
        var approved = await approveRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.NotNull(approved);
        Assert.Equal("Approved", approved!.Status);

        _factory.SalesClientMock.Verify(
            c => c.ExecuteDealCancelAsync("Visa", 21, It.IsAny<long>(), "Approved by admin", 0m, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Receptionist_IsForbidden_FromCreatingDealCancel_And_WalkinIsRejected()
    {
        var recToken = await LoginAndGetTokenAsync("receptionist@texasconnect.site", "Reception@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", recToken);

        var recRes = await _client.PostAsJsonAsync("/api/deal-cancellations", new CreateDealCancellationRequest("Visa", 21, "Nope"));
        Assert.Equal(HttpStatusCode.Forbidden, recRes.StatusCode);

        _factory.SalesClientMock
            .Setup(c => c.GetVfsAppointmentDetailsAsync(8, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VfsAppointmentDetailResponse
            {
                Id = 8,
                DocumentNumber = "TXSVFS-0008",
                ClientType = "walkin",
                HeadId = null,
                AgentId = null,
                Prefix = "Mr",
                Name = "Walkin User",
                Supplier = "Direct",
                Country = "UK",
                VisaType = "Tourist",
                PaymentMode = "cash",
                PaymentStatus = "success",
                ProcessingStatus = "pending",
                PayableAmount = 45m
            });

        var opToken = await LoginAndGetTokenAsync("op.dealcancel@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);

        var walkinRes = await _client.PostAsJsonAsync("/api/deal-cancellations", new CreateDealCancellationRequest("VFS", 8, "Cancel walkin"));
        Assert.Equal(HttpStatusCode.BadRequest, walkinRes.StatusCode);
    }

    [Fact]
    public async Task AdminReject_KeepsBookingPending_And_VfsHolidayClose_Succeeds()
    {
        _factory.SalesClientMock
            .Setup(c => c.GetHolidayPackageDetailsAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HolidayPackageDetailResponse
            {
                Id = 1,
                DocumentNumber = "TXSHOL-0001",
                ClientType = "agent",
                AgentId = 5,
                Agent = "Travel Agency X",
                Prefix = "Mr",
                PassengerName = "Traveler",
                Supplier = "Direct",
                Country = "Turkey",
                Days = 5,
                PaymentMode = "wallet",
                PaymentStatus = "success",
                ProcessingStatus = "pending",
                PayableAmount = 320m
            });

        _factory.SalesClientMock.Setup(c => c.CloseVfsOperationAsync(8, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _factory.SalesClientMock.Setup(c => c.CloseHolidayOperationAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var opToken = await LoginAndGetTokenAsync("op.dealcancel@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);

        var createRes = await _client.PostAsJsonAsync("/api/deal-cancellations", new CreateDealCancellationRequest("Holiday", 1, "Mistake click"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<DealCancellationResponse>();

        var adminToken = await LoginAndGetTokenAsync("admin@texasconnect.site", "Admin@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var rejectRes = await _client.PostAsJsonAsync($"/api/deal-cancellations/{created!.Id}/reject", new ReviewDealCancellationRequest("Proceed with booking"));
        Assert.Equal(HttpStatusCode.OK, rejectRes.StatusCode);
        var rejected = await rejectRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.Equal("Rejected", rejected!.Status);

        _factory.SalesClientMock.Verify(
            c => c.ExecuteDealCancelAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<string?>(), It.IsAny<decimal>(), It.IsAny<CancellationToken>()),
            Times.Never);

        var vfsCloseRes = await _client.PostAsync("/api/vfs-appointments/8/close", null);
        Assert.Equal(HttpStatusCode.OK, vfsCloseRes.StatusCode);

        var holCloseRes = await _client.PostAsync("/api/holiday-packages/1/close", null);
        Assert.Equal(HttpStatusCode.OK, holCloseRes.StatusCode);
    }

    [Fact]
    public async Task UnderReviewBooking_DeductsApprovedSupplierFees_AndPersistsAuthoritativeRecreditOnApprove()
    {
        _factory.SalesClientMock
            .Setup(c => c.GetVfsAppointmentDetailsAsync(12, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VfsAppointmentDetailResponse
            {
                Id = 12,
                DocumentNumber = "TXSVFS-0012",
                ClientType = "customer",
                HeadId = 15,
                HeadName = "Fatima Customer",
                Prefix = "Ms",
                Name = "Fatima",
                Supplier = "VFS",
                Country = "Germany",
                VisaType = "Tourist",
                PaymentMode = "wallet",
                PaymentStatus = "success",
                ProcessingStatus = "under review",
                PayableAmount = 120m,
                OperationClosed = false,
                GovtFees = new()
                {
                    new GovtFeeDetailResponse(1, 40m, "VFS Paid Fee", "REF-1", "verified", null, DateTime.UtcNow, 1, "VFS Global", 88),
                    new GovtFeeDetailResponse(2, 15m, "Unpaid Draft Fee", "REF-2", "recorded", null, DateTime.UtcNow, 1, "VFS Global", null)
                }
            });

        _factory.SalesClientMock
            .Setup(c => c.ExecuteDealCancelAsync("VFS", 12, It.IsAny<long>(), It.IsAny<string?>(), 0m, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DealCancelExecutionResult(true, 200, null, 42m, 78m, 0m));

        var opToken = await LoginAndGetTokenAsync("op.dealcancel@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);

        var createRes = await _client.PostAsJsonAsync("/api/deal-cancellations", new CreateDealCancellationRequest("VFS", 12, "Cancelled under review"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.NotNull(created);
        Assert.Equal(120m, created!.PayableAmount);
        Assert.Equal(40m, created.ApprovedSupplierCost);
        Assert.Equal(80m, created.RecreditAmount);

        var adminToken = await LoginAndGetTokenAsync("admin@texasconnect.site", "Admin@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var approveRes = await _client.PostAsJsonAsync($"/api/deal-cancellations/{created.Id}/approve", new ReviewDealCancellationRequest("Final approve"));
        Assert.Equal(HttpStatusCode.OK, approveRes.StatusCode);
        var approved = await approveRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.NotNull(approved);
        Assert.Equal("Approved", approved!.Status);
        Assert.Equal(42m, approved.ApprovedSupplierCost);
        Assert.Equal(78m, approved.RecreditAmount);

        // Non-Visa with AdditionalDeduction > 0 must be rejected with 400
        _factory.SalesClientMock
            .Setup(c => c.GetVfsAppointmentDetailsAsync(13, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VfsAppointmentDetailResponse
            {
                Id = 13,
                DocumentNumber = "TXSVFS-0013",
                ClientType = "customer",
                HeadId = 15,
                HeadName = "Fatima Customer",
                Prefix = "Ms",
                Name = "Fatima Two",
                Supplier = "VFS",
                Country = "Germany",
                VisaType = "Tourist",
                PaymentMode = "wallet",
                PaymentStatus = "success",
                ProcessingStatus = "pending",
                PayableAmount = 100m,
                OperationClosed = false
            });
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);
        var vfs13Create = await _client.PostAsJsonAsync("/api/deal-cancellations", new CreateDealCancellationRequest("VFS", 13, "Cancel VFS"));
        Assert.Equal(HttpStatusCode.Created, vfs13Create.StatusCode);
        var vfs13Created = await vfs13Create.Content.ReadFromJsonAsync<DealCancellationResponse>();

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var vfsBlockedApprove = await _client.PostAsJsonAsync($"/api/deal-cancellations/{vfs13Created!.Id}/approve", new ReviewDealCancellationRequest("Keep fee", 5m));
        Assert.Equal(HttpStatusCode.BadRequest, vfsBlockedApprove.StatusCode);
    }

    [Fact]
    public async Task VisaDealCancel_AdminCanApplyAdditionalDeduction_WithinRefundableLimit()
    {
        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationDetailsAsync(35, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VisaApplicationDetailResponse
            {
                Id = 35,
                DocumentNumber = "TXSVISA-0035",
                ClientType = "customer",
                HeadId = 15,
                HeadName = "Mahes Kt",
                ProcessingStatus = "under review",
                PaymentStatus = "success",
                PayableAmount = 50m,
                OperationClosed = false,
                GovtFees = new()
                {
                    new GovtFeeDetailResponse(1, 5m, "INITIAL PAYMENT", "REF-35", "verified", null, DateTime.UtcNow, 1, "Govt", 101)
                }
            });

        _factory.SalesClientMock
            .Setup(c => c.ExecuteDealCancelAsync("Visa", 35, It.IsAny<long>(), It.IsAny<string?>(), 3m, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DealCancelExecutionResult(true, 200, null, 5m, 42m, 3m));

        var opToken = await LoginAndGetTokenAsync("op.dealcancel@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);

        var createRes = await _client.PostAsJsonAsync("/api/deal-cancellations", new CreateDealCancellationRequest("Visa", 35, "Customer cancel"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.NotNull(created);
        Assert.Equal(45m, created!.RecreditAmount);
        Assert.Equal(0m, created.AdditionalDeduction);

        var adminToken = await LoginAndGetTokenAsync("admin@texasconnect.site", "Admin@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        // Deduction > 45.000 max fails with 400
        var overRes = await _client.PostAsJsonAsync($"/api/deal-cancellations/{created.Id}/approve", new ReviewDealCancellationRequest("Too high", 46m));
        Assert.Equal(HttpStatusCode.BadRequest, overRes.StatusCode);

        // Deduction 3.000 BHD succeeds and persists 3.000 deduction + 42.000 recredit
        var okRes = await _client.PostAsJsonAsync($"/api/deal-cancellations/{created.Id}/approve", new ReviewDealCancellationRequest("Keep 3 BHD profit", 3m));
        Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
        var approved = await okRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.NotNull(approved);
        Assert.Equal("Approved", approved!.Status);
        Assert.Equal(5m, approved.ApprovedSupplierCost);
        Assert.Equal(3m, approved.AdditionalDeduction);
        Assert.Equal(42m, approved.RecreditAmount);
    }

    [Fact]
    public async Task DocumentUpdateRequestedVisa_CanRequestAndApproveDealCancel()
    {
        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationDetailsAsync(1550, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VisaApplicationDetailResponse
            {
                Id = 1550,
                DocumentNumber = "TXSVISA-1550",
                ClientType = "customer",
                HeadId = 15,
                HeadName = "Mahes Kt",
                ProcessingStatus = "document_update_requested",
                PaymentStatus = "success",
                PayableAmount = 80m,
                OperationClosed = false
            });

        _factory.SalesClientMock
            .Setup(c => c.ExecuteDealCancelAsync("Visa", 1550, It.IsAny<long>(), It.IsAny<string?>(), 0m, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DealCancelExecutionResult(true, 200, null, 0m, 80m, 0m));

        var opToken = await LoginAndGetTokenAsync("op.dealcancel@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);

        var createRes = await _client.PostAsJsonAsync("/api/deal-cancellations", new CreateDealCancellationRequest("Visa", 1550, "Customer cancelled while docs pending"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.NotNull(created);
        Assert.Equal("Pending", created!.Status);
        Assert.Equal(80m, created.RecreditAmount);

        var adminToken = await LoginAndGetTokenAsync("admin@texasconnect.site", "Admin@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var approveRes = await _client.PostAsJsonAsync($"/api/deal-cancellations/{created.Id}/approve", new ReviewDealCancellationRequest("Approved"));
        Assert.Equal(HttpStatusCode.OK, approveRes.StatusCode);
        var approved = await approveRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.Equal("Approved", approved!.Status);
    }

    [Fact]
    public async Task ApprovedVisa_CanRequestAndApproveDealCancel()
    {
        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationDetailsAsync(701, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VisaApplicationDetailResponse
            {
                Id = 701,
                DocumentNumber = "TXSVISA-0701",
                ClientType = "customer",
                HeadId = 15,
                HeadName = "Mahes Kt",
                ProcessingStatus = "approved",
                PaymentStatus = "success",
                PayableAmount = 95m,
                OperationClosed = false,
                GovtFees = new()
                {
                    new GovtFeeDetailResponse(1, 15m, "INITIAL PAYMENT", "REF-701", "verified", null, DateTime.UtcNow, 1, "Govt", 201)
                }
            });

        _factory.SalesClientMock
            .Setup(c => c.ExecuteDealCancelAsync("Visa", 701, It.IsAny<long>(), It.IsAny<string?>(), 0m, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DealCancelExecutionResult(true, 200, null, 15m, 80m, 0m));

        var opToken = await LoginAndGetTokenAsync("op.dealcancel@texasconnect.site", "Operator@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);

        var createRes = await _client.PostAsJsonAsync("/api/deal-cancellations", new CreateDealCancellationRequest("Visa", 701, "Customer cancelled after approval"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.NotNull(created);
        Assert.Equal("Pending", created!.Status);
        Assert.Equal(15m, created.ApprovedSupplierCost);
        Assert.Equal(80m, created.RecreditAmount);

        var adminToken = await LoginAndGetTokenAsync("admin@texasconnect.site", "Admin@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var approveRes = await _client.PostAsJsonAsync($"/api/deal-cancellations/{created.Id}/approve", new ReviewDealCancellationRequest("Approved after visa issuance"));
        Assert.Equal(HttpStatusCode.OK, approveRes.StatusCode);
        var approved = await approveRes.Content.ReadFromJsonAsync<DealCancellationResponse>();
        Assert.Equal("Approved", approved!.Status);
        Assert.Equal(80m, approved.RecreditAmount);
    }

    [Fact]
    public async Task GetList_BackfillsMissingSalesmanName_AndSupportsSearchBySalesmanName()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();
            db.DealCancellationRequests.Add(new DealCancellationRequest
            {
                ServiceType = "Visa",
                EntityId = 801,
                DocumentNumber = "TXSVISA-0801",
                ClientType = "customer",
                HeadId = 15,
                RecipientName = "Legacy Client",
                SalesmanName = null,
                PayableAmount = 60m,
                ApprovedSupplierCost = 0m,
                RecreditAmount = 60m,
                Reason = "Legacy row without salesman name",
                Status = "Approved",
                RequestedByUserId = 1,
                RequestedByName = "Operator One",
                RequestedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        _factory.SalesClientMock
            .Setup(c => c.GetVisaApplicationDetailsAsync(801, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VisaApplicationDetailResponse
            {
                Id = 801,
                DocumentNumber = "TXSVISA-0801",
                UserId = 9,
                SalesmanName = "Rashed Salesman",
                ClientType = "customer",
                HeadId = 15,
                HeadName = "Legacy Client",
                ProcessingStatus = "deal cancelled",
                PaymentStatus = "success",
                PayableAmount = 60m
            });

        var adminToken = await LoginAndGetTokenAsync("admin@texasconnect.site", "Admin@123");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

        var listRes = await _client.GetAsync("/api/deal-cancellations?status=All");
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var list = await listRes.Content.ReadFromJsonAsync<DealCancellationListResponse>();
        Assert.NotNull(list);
        Assert.Contains(list!.Items, i => i.EntityId == 801 && i.SalesmanName == "Rashed Salesman");

        var searchRes = await _client.GetAsync("/api/deal-cancellations?status=All&search=Rashed");
        Assert.Equal(HttpStatusCode.OK, searchRes.StatusCode);
        var searched = await searchRes.Content.ReadFromJsonAsync<DealCancellationListResponse>();
        Assert.NotNull(searched);
        Assert.Single(searched!.Items, i => i.EntityId == 801 && i.SalesmanName == "Rashed Salesman");
    }

    [Fact]
    public async Task GetInternalList_RequiresSyncKey_AndFiltersByBahrainReviewedDate()
    {
        var reviewedTodayUtc = new DateTime(2027, 1, 2, 11, 0, 0, DateTimeKind.Utc);
        var reviewedEarlierUtc = new DateTime(2026, 12, 31, 11, 0, 0, DateTimeKind.Utc);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();
            db.DealCancellationRequests.AddRange(
                new DealCancellationRequest
                {
                    ServiceType = "Visa",
                    EntityId = 901,
                    DocumentNumber = "TXSVISA-0901",
                    ClientType = "customer",
                    HeadId = 20,
                    RecipientName = "Approved Today Client",
                    SalesmanName = "Sales A",
                    PayableAmount = 50m,
                    ApprovedSupplierCost = 10m,
                    RecreditAmount = 40m,
                    Status = "Approved",
                    RequestedByUserId = 1,
                    RequestedByName = "Operator One",
                    RequestedAt = reviewedEarlierUtc,
                    ReviewedByUserId = 2,
                    ReviewedByName = "Admin",
                    ReviewedAt = reviewedTodayUtc
                },
                new DealCancellationRequest
                {
                    ServiceType = "Visa",
                    EntityId = 902,
                    DocumentNumber = "TXSVISA-0902",
                    ClientType = "customer",
                    HeadId = 21,
                    RecipientName = "Approved Earlier Client",
                    SalesmanName = "Sales B",
                    PayableAmount = 30m,
                    ApprovedSupplierCost = 0m,
                    RecreditAmount = 30m,
                    Status = "Approved",
                    RequestedByUserId = 1,
                    RequestedByName = "Operator One",
                    RequestedAt = reviewedEarlierUtc,
                    ReviewedByUserId = 2,
                    ReviewedByName = "Admin",
                    ReviewedAt = reviewedEarlierUtc
                });
            await db.SaveChangesAsync();
        }

        _client.DefaultRequestHeaders.Authorization = null;
        _client.DefaultRequestHeaders.Remove("X-SYNC-KEY");

        var unauthRes = await _client.GetAsync("/api/deal-cancellations/internal?status=Approved");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthRes.StatusCode);

        _client.DefaultRequestHeaders.Add("X-SYNC-KEY", "730f173df8e40c2284961c1b7e1333610f4158e2a2954fc3c2cfd908b43ffb5b");
        var filteredRes = await _client.GetAsync("/api/deal-cancellations/internal?status=Approved&serviceType=Visa&startDate=2027-01-02&endDate=2027-01-02&pageSize=250");
        Assert.Equal(HttpStatusCode.OK, filteredRes.StatusCode);

        var body = await filteredRes.Content.ReadFromJsonAsync<DealCancellationListResponse>();
        Assert.NotNull(body);
        Assert.Single(body!.Items, i => i.DocumentNumber == "TXSVISA-0901");
        Assert.DoesNotContain(body.Items, i => i.DocumentNumber == "TXSVISA-0902");
    }
}
