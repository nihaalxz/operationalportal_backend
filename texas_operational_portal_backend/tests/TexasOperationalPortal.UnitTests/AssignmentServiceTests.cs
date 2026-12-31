using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TexasOperationalPortal.Application.Common.Exceptions;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Features.Assignments;
using TexasOperationalPortal.Contracts.Assignments;
using TexasOperationalPortal.Contracts.Bookings;
using TexasOperationalPortal.Contracts.Common;
using TexasOperationalPortal.Contracts.Dashboard;
using TexasOperationalPortal.Domain.Entities;
using TexasOperationalPortal.Infrastructure.Persistence;
using Xunit;

namespace TexasOperationalPortal.UnitTests;

public class DummyAssignmentCacheService : IAssignmentCacheService
{
    public Task<IReadOnlyList<OperationalAssignmentResponse>?> GetActiveAssignmentsAsync() => Task.FromResult<IReadOnlyList<OperationalAssignmentResponse>?>(null);
    public Task SetActiveAssignmentsAsync(IReadOnlyList<OperationalAssignmentResponse> assignments) => Task.CompletedTask;
    public Task<MyAssignmentsSummaryResponse?> GetUserAssignmentsAsync(long userId) => Task.FromResult<MyAssignmentsSummaryResponse?>(null);
    public Task SetUserAssignmentsAsync(long userId, MyAssignmentsSummaryResponse summary) => Task.CompletedTask;
    public Task InvalidateAllCacheAsync() => Task.CompletedTask;
    public Task InvalidateUserCacheAsync(long userId) => Task.CompletedTask;
    public Task<IReadOnlyList<WorkloadLimitResponse>?> GetWorkloadLimitsAsync() => Task.FromResult<IReadOnlyList<WorkloadLimitResponse>?>(null);
    public Task SetWorkloadLimitsAsync(IReadOnlyList<WorkloadLimitResponse> limits) => Task.CompletedTask;
    public Task InvalidateWorkloadLimitsAsync() => Task.CompletedTask;
}

public class DummyLogger<T> : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => false;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
}

public class AssignmentServiceTests
{
    private OperationalDbContext CreateDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<OperationalDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        var db = new OperationalDbContext(options);
        return db;
    }

    [Fact]
    public async Task ClaimOperationAsync_Should_Create_Assignment_And_History_When_Unassigned()
    {
        // Arrange
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        var user = new OperationalUser
        {
            Id = 1,
            Name = "Operator John",
            Email = "john@texas.com",
            PasswordHash = "hash",
            UserType = UserType.Operations
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>());
        var request = new ClaimAssignmentRequest("Visa", 101, "TXSVISA101", "Claiming for review");

        // Act
        var response = await service.ClaimOperationAsync(request, 1, default);

        // Assert
        Assert.NotNull(response);
        Assert.Equal("Visa", response.EntityType);
        Assert.Equal(101, response.EntityId);
        Assert.Equal("TXSVISA101", response.EntityDocumentNumber);
        Assert.Equal(1, response.AssignedToUserId);
        Assert.Equal("Operator John", response.AssignedToUserName);
        Assert.Equal("Assigned", response.Status);

        var history = await db.OperationalAssignmentHistories.FirstOrDefaultAsync();
        Assert.NotNull(history);
        Assert.Equal("Claimed", history.Action);
        Assert.Equal(1, history.PerformedByUserId);
    }

    [Fact]
    public async Task ClaimOperationAsync_Should_Throw_AssignmentConflictException_When_Already_Assigned()
    {
        // Arrange
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        var user1 = new OperationalUser { Id = 1, Name = "Op 1", Email = "op1@texas.com", PasswordHash = "h", UserType = UserType.Operations };
        var user2 = new OperationalUser { Id = 2, Name = "Op 2", Email = "op2@texas.com", PasswordHash = "h", UserType = UserType.Operations };
        db.Users.AddRange(user1, user2);
        await db.SaveChangesAsync();

        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>());
        var request = new ClaimAssignmentRequest("Visa", 200, "TXSVISA200", null);

        // First operator claims
        await service.ClaimOperationAsync(request, 1, default);

        // Act & Assert (Second operator attempts to claim)
        await Assert.ThrowsAsync<AssignmentConflictException>(async () =>
        {
            await service.ClaimOperationAsync(request, 2, default);
        });
    }

    [Fact]
    public async Task GetAssignmentsWithCompletedAsync_ReturnsActiveAndCompleted_PreferringActive_ExcludingReleased()
    {
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        var opSandra = new OperationalUser { Id = 5, Name = "SANDRA RAJ", Email = "sandra@texas.com", PasswordHash = "h", UserType = UserType.Operations };
        var opShamjad = new OperationalUser { Id = 8, Name = "SHAMJAD", Email = "shamjad@texas.com", PasswordHash = "h", UserType = UserType.Operations };
        db.Users.AddRange(opSandra, opShamjad);

        db.OperationalAssignments.AddRange(
            new OperationalAssignment
            {
                Id = 1,
                EntityType = "VISA",
                EntityId = 11758,
                EntityDocumentNumber = "TXSVISA008922",
                AssignedToUserId = 5,
                AssignedAt = DateTime.UtcNow.AddDays(-2),
                CompletedByUserId = 5,
                CompletedAt = DateTime.UtcNow.AddDays(-1),
                Status = "Completed",
                LastModifiedByUserId = 5,
                LastModifiedAt = DateTime.UtcNow.AddDays(-1)
            },
            new OperationalAssignment
            {
                Id = 2,
                EntityType = "VISA",
                EntityId = 20001,
                EntityDocumentNumber = "TXSVISA200001",
                AssignedToUserId = 5,
                AssignedAt = DateTime.UtcNow.AddHours(-5),
                Status = "Released",
                LastModifiedByUserId = 5,
                LastModifiedAt = DateTime.UtcNow.AddHours(-4)
            },
            new OperationalAssignment
            {
                Id = 3,
                EntityType = "Visa",
                EntityId = 32636,
                EntityDocumentNumber = "TXSVISA596072",
                AssignedToUserId = 5,
                AssignedAt = DateTime.UtcNow.AddHours(-3),
                CompletedByUserId = 5,
                CompletedAt = DateTime.UtcNow.AddHours(-2),
                Status = "Completed",
                LastModifiedByUserId = 5,
                LastModifiedAt = DateTime.UtcNow.AddHours(-2)
            },
            new OperationalAssignment
            {
                Id = 4,
                EntityType = "Visa",
                EntityId = 32636,
                EntityDocumentNumber = "TXSVISA596072",
                AssignedToUserId = 8,
                AssignedAt = DateTime.UtcNow.AddHours(-1),
                Status = "Assigned",
                LastModifiedByUserId = 8,
                LastModifiedAt = DateTime.UtcNow.AddHours(-1)
            }
        );
        await db.SaveChangesAsync();

        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>());

        var activeOnly = await service.GetAllActiveAssignmentsAsync(CancellationToken.None);
        var withCompleted = await service.GetAssignmentsWithCompletedAsync(CancellationToken.None);

        Assert.Single(activeOnly);
        Assert.Equal(32636, activeOnly[0].EntityId);

        Assert.Equal(2, withCompleted.Count);
        var completedVisa = Assert.Single(withCompleted, a => a.EntityId == 11758);
        Assert.Equal("SANDRA RAJ", completedVisa.AssignedToUserName);
        Assert.Equal("Completed", completedVisa.Status);

        var activeOverridesCompleted = Assert.Single(withCompleted, a => a.EntityId == 32636);
        Assert.Equal("SHAMJAD", activeOverridesCompleted.AssignedToUserName);
        Assert.Equal("Assigned", activeOverridesCompleted.Status);

        Assert.DoesNotContain(withCompleted, a => a.EntityId == 20001);
    }

    [Fact]
    public async Task ReleaseOperationAsync_Should_Release_Assignment()
    {
        // Arrange
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        var user = new OperationalUser { Id = 1, Name = "Op 1", Email = "op1@texas.com", PasswordHash = "h", UserType = UserType.Operations };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>());
        var claimRes = await service.ClaimOperationAsync(new ClaimAssignmentRequest("VFS", 300, "TXSVFS300", null), 1, default);

        // Act
        var releaseRes = await service.ReleaseOperationAsync(claimRes.Id, "End of shift", 1, false, default);

        // Assert
        Assert.Equal("Released", releaseRes.Status);
        var activeCount = await db.OperationalAssignments.CountAsync(a => a.Status == "Assigned");
        Assert.Equal(0, activeCount);
    }

    [Fact]
    public async Task ReassignOperationAsync_Should_Reassign_User_When_Admin()
    {
        // Arrange
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        var admin = new OperationalUser { Id = 1, Name = "Admin User", Email = "admin@texas.com", PasswordHash = "h", UserType = UserType.Admin };
        var op1 = new OperationalUser { Id = 2, Name = "Op 1", Email = "op1@texas.com", PasswordHash = "h", UserType = UserType.Operations };
        var op2 = new OperationalUser { Id = 3, Name = "Op 2", Email = "op2@texas.com", PasswordHash = "h", UserType = UserType.Operations };
        db.Users.AddRange(admin, op1, op2);
        await db.SaveChangesAsync();

        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>());
        var claimRes = await service.ClaimOperationAsync(new ClaimAssignmentRequest("Holiday", 400, "TXSHOL400", null), 2, default);

        // Act
        var reassignRes = await service.ReassignOperationAsync(claimRes.Id, 3, "Work balance", 1, true, default);

        // Assert
        Assert.Equal(3, reassignRes.AssignedToUserId);
        Assert.Equal("Op 2", reassignRes.AssignedToUserName);
    }

    [Fact]
    public async Task CompleteOperationAsync_Should_Mark_Assignment_As_Completed()
    {
        // Arrange
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        var op = new OperationalUser { Id = 1, Name = "Op 1", Email = "op1@texas.com", PasswordHash = "h", UserType = UserType.Operations };
        db.Users.Add(op);
        await db.SaveChangesAsync();

        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>());
        await service.ClaimOperationAsync(new ClaimAssignmentRequest("Visa", 500, "TXSVISA500", null), 1, default);

        // Act
        await service.CompleteOperationAsync("Visa", 500, 1, default);

        // Assert
        var assignment = await db.OperationalAssignments.FirstOrDefaultAsync(a => a.EntityType == "Visa" && a.EntityId == 500);
        Assert.NotNull(assignment);
        Assert.Equal("Completed", assignment.Status);
        Assert.Equal(1, assignment.CompletedByUserId);
        Assert.NotNull(assignment.CompletedAt);
    }

    [Fact]
    public async Task ClaimOperationAsync_Should_Allow_EntityId_Zero_When_Legitimate()
    {
        // Arrange
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        var user = new OperationalUser
        {
            Id = 1,
            Name = "Operator John",
            Email = "john@texas.com",
            PasswordHash = "hash",
            UserType = UserType.Operations
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>());
        var request = new ClaimAssignmentRequest("VFS", 0, "TXSVFS069785", "Claiming VFS 0");

        // Act
        var response = await service.ClaimOperationAsync(request, 1, default);

        // Assert
        Assert.NotNull(response);
        Assert.Equal("VFS", response.EntityType);
        Assert.Equal(0, response.EntityId);
        Assert.Equal("TXSVFS069785", response.EntityDocumentNumber);
        Assert.Equal("Assigned", response.Status);
    }

    [Fact]
    public async Task ClaimOperationAsync_Should_Throw_When_EntityId_Negative()
    {
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>());
        var request = new ClaimAssignmentRequest("VFS", -1, "TXSVFS069785", null);

        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await service.ClaimOperationAsync(request, 1, default);
        });
    }

    [Fact]
    public async Task ClaimOperationAsync_Should_Claim_All_Pending_Siblings_In_Same_VisaGroup()
    {
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        var user = new OperationalUser
        {
            Id = 1,
            Name = "Operator Ali",
            Email = "ali@texas.com",
            PasswordHash = "hash",
            UserType = UserType.Operations,
            IsActive = true
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var groupId = Guid.NewGuid().ToString("D");
        var details = new VisaApplicationDetailResponse
        {
            Id = 501,
            DocumentNumber = "TXSVISA1000001",
            ClientType = "customer",
            ProcessingStatus = "pending",
            PaymentStatus = "success",
            VisaGroupId = groupId,
            GroupTotalCount = 4,
            GroupSequence = 1,
            IsGroupVisa = true,
            GroupSiblings = new List<VisaGroupSiblingResponse>
            {
                new(501, "TXSVISA1000001", 1, "Applicant 1", "P1", "pending", 13m),
                new(502, "TXSVISA1000002", 2, "Applicant 2", "P2", "pending", 13m),
                new(503, "TXSVISA1000003", 3, "Applicant 3", "P3", "documents_resubmitted", 13m),
                new(504, "TXSVISA1000004", 4, "Applicant 4", "P4", "pending", 13m)
            }
        };

        var salesClient = new GroupTestSalesOperationsClient(_ => Task.FromResult<VisaApplicationDetailResponse?>(details));
        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>(), salesClient);

        var response = await service.ClaimOperationAsync(new ClaimAssignmentRequest("VISA", 501, "TXSVISA1000001", null), 1, default);

        Assert.Equal(501, response.EntityId);
        Assert.NotNull(response.GroupClaimedAssignments);
        Assert.Equal(4, response.GroupClaimedAssignments!.Count);

        var active = await db.OperationalAssignments.Where(a => a.Status == "Assigned" && a.AssignedToUserId == 1).OrderBy(a => a.EntityId).ToListAsync();
        Assert.Equal(new long[] { 501, 502, 503, 504 }, active.Select(a => a.EntityId).ToArray());
        Assert.Equal(4, await db.OperationalAssignmentHistories.CountAsync());
    }

    [Fact]
    public async Task ClaimOperationAsync_Should_Skip_Already_Assigned_Or_NonPending_Siblings()
    {
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        var user1 = new OperationalUser { Id = 1, Name = "Op 1", Email = "op1@texas.com", PasswordHash = "h", UserType = UserType.Operations, IsActive = true };
        var user2 = new OperationalUser { Id = 2, Name = "Op 2", Email = "op2@texas.com", PasswordHash = "h", UserType = UserType.Operations, IsActive = true };
        db.Users.AddRange(user1, user2);
        db.OperationalAssignments.Add(new OperationalAssignment
        {
            EntityType = "VISA",
            EntityId = 602,
            EntityDocumentNumber = "TXSVISA1000012",
            AssignedToUserId = 2,
            AssignedAt = DateTime.UtcNow,
            Status = "Assigned",
            LastModifiedByUserId = 2,
            LastModifiedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var groupId = Guid.NewGuid().ToString("D");
        var details = new VisaApplicationDetailResponse
        {
            Id = 601,
            DocumentNumber = "TXSVISA1000011",
            ClientType = "customer",
            ProcessingStatus = "pending",
            PaymentStatus = "success",
            VisaGroupId = groupId,
            GroupTotalCount = 4,
            GroupSequence = 1,
            IsGroupVisa = true,
            GroupSiblings = new List<VisaGroupSiblingResponse>
            {
                new(601, "TXSVISA1000011", 1, "Applicant 1", "P1", "pending", 13m),
                new(602, "TXSVISA1000012", 2, "Applicant 2", "P2", "pending", 13m), // already owned by user2
                new(603, "TXSVISA1000013", 3, "Applicant 3", "P3", "approved", 13m), // non-pending
                new(604, "TXSVISA1000014", 4, "Applicant 4", "P4", "pending", 13m)
            }
        };

        var salesClient = new GroupTestSalesOperationsClient(_ => Task.FromResult<VisaApplicationDetailResponse?>(details));
        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>(), salesClient);

        var response = await service.ClaimOperationAsync(new ClaimAssignmentRequest("VISA", 601, "TXSVISA1000011", null), 1, default);

        Assert.NotNull(response.GroupClaimedAssignments);
        Assert.Equal(2, response.GroupClaimedAssignments!.Count);

        var user1Ids = await db.OperationalAssignments.Where(a => a.Status == "Assigned" && a.AssignedToUserId == 1).Select(a => a.EntityId).OrderBy(id => id).ToListAsync();
        Assert.Equal(new long[] { 601, 604 }, user1Ids);

        var sibling2 = await db.OperationalAssignments.FirstAsync(a => a.EntityId == 602 && a.Status == "Assigned");
        Assert.Equal(2, sibling2.AssignedToUserId);
    }

    [Fact]
    public async Task ClaimOperationAsync_Should_Throw_Conflict_For_Group_When_Workload_Limit_Reached()
    {
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        db.Users.Add(new OperationalUser { Id = 1, Name = "Op 1", Email = "op1@texas.com", PasswordHash = "h", UserType = UserType.Operations, IsActive = true });
        for (int i = 1; i <= 3; i++)
        {
            db.OperationalAssignments.Add(new OperationalAssignment
            {
                EntityType = "VISA",
                EntityId = i,
                EntityDocumentNumber = $"TXSVISA{i}",
                AssignedToUserId = 1,
                AssignedAt = DateTime.UtcNow,
                Status = "Assigned",
                LastModifiedByUserId = 1,
                LastModifiedAt = DateTime.UtcNow
            });
        }
        await db.SaveChangesAsync();

        var details = new VisaApplicationDetailResponse
        {
            Id = 701,
            DocumentNumber = "TXSVISA1000021",
            ClientType = "customer",
            ProcessingStatus = "pending",
            PaymentStatus = "success",
            VisaGroupId = Guid.NewGuid().ToString("D"),
            GroupTotalCount = 2,
            GroupSiblings = new List<VisaGroupSiblingResponse>
            {
                new(701, "TXSVISA1000021", 1, "A1", "P1", "pending", 13m),
                new(702, "TXSVISA1000022", 2, "A2", "P2", "pending", 13m)
            }
        };

        var salesClient = new GroupTestSalesOperationsClient(_ => Task.FromResult<VisaApplicationDetailResponse?>(details));
        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>(), salesClient);

        await Assert.ThrowsAsync<AssignmentConflictException>(() =>
            service.ClaimOperationAsync(new ClaimAssignmentRequest("VISA", 701, "TXSVISA1000021", null), 1, default));
    }

    [Fact]
    public async Task AdminAssignOperationAsync_Should_Assign_All_Unassigned_Group_Siblings()
    {
        using var db = CreateDbContext(Guid.NewGuid().ToString());
        db.Users.AddRange(
            new OperationalUser { Id = 1, Name = "Admin", Email = "admin@texas.com", PasswordHash = "h", UserType = UserType.Admin, IsActive = true },
            new OperationalUser { Id = 2, Name = "Op 2", Email = "op2@texas.com", PasswordHash = "h", UserType = UserType.Operations, IsActive = true }
        );
        await db.SaveChangesAsync();

        var details = new VisaApplicationDetailResponse
        {
            Id = 801,
            DocumentNumber = "TXSVISA1000031",
            ClientType = "customer",
            ProcessingStatus = "pending",
            PaymentStatus = "success",
            VisaGroupId = Guid.NewGuid().ToString("D"),
            GroupTotalCount = 3,
            GroupSiblings = new List<VisaGroupSiblingResponse>
            {
                new(801, "TXSVISA1000031", 1, "A1", "P1", "pending", 13m),
                new(802, "TXSVISA1000032", 2, "A2", "P2", "pending", 13m),
                new(803, "TXSVISA1000033", 3, "A3", "P3", "pending", 13m)
            }
        };

        var salesClient = new GroupTestSalesOperationsClient(_ => Task.FromResult<VisaApplicationDetailResponse?>(details));
        var service = new AssignmentService(db, new DummyAssignmentCacheService(), new DummyLogger<AssignmentService>(), salesClient);

        var response = await service.AdminAssignOperationAsync(new AdminAssignRequest("VISA", 801, "TXSVISA1000031", 2, null), 1, default);

        Assert.NotNull(response.GroupClaimedAssignments);
        Assert.Equal(3, response.GroupClaimedAssignments!.Count);
        var assignedIds = await db.OperationalAssignments.Where(a => a.Status == "Assigned" && a.AssignedToUserId == 2).Select(a => a.EntityId).OrderBy(id => id).ToListAsync();
        Assert.Equal(new long[] { 801, 802, 803 }, assignedIds);
    }

    private sealed class GroupTestSalesOperationsClient : ISalesOperationsClient
    {
        private readonly Func<long, Task<VisaApplicationDetailResponse?>> _getVisaDetails;

        public GroupTestSalesOperationsClient(Func<long, Task<VisaApplicationDetailResponse?>> getVisaDetails)
        {
            _getVisaDetails = getVisaDetails;
        }

        public Task<VisaApplicationDetailResponse?> GetVisaApplicationDetailsAsync(long id, CancellationToken ct) => _getVisaDetails(id);

        public Task<IReadOnlyList<BatchProcessingStatusItem>> GetBatchProcessingStatusesAsync(IReadOnlyList<BatchProcessingStatusLookupItem> items, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BatchProcessingStatusItem>>(Array.Empty<BatchProcessingStatusItem>());
        public Task<IReadOnlyList<long>> SearchVisaIdsByPassportAsync(string query, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>(Array.Empty<long>());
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
    }
}
