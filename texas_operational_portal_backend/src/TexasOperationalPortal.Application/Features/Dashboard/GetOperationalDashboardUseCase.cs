using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Contracts.Dashboard;
using TexasOperationalPortal.Domain.Common;

namespace TexasOperationalPortal.Application.Features.Dashboard;

public sealed class GetOperationalDashboardUseCase
{
    private readonly ISalesOperationsClient _salesClient;
    private readonly IOperationalDbContext _db;

    public GetOperationalDashboardUseCase(ISalesOperationsClient salesClient, IOperationalDbContext db)
    {
        _salesClient = salesClient;
        _db = db;
    }

    public Task<DashboardSummaryResponse> ExecuteAsync(long currentUserId, CancellationToken ct)
    {
        return ExecuteAsync(currentUserId, false, ct);
    }

    public async Task<DashboardSummaryResponse> ExecuteAsync(long currentUserId, bool isAdmin, CancellationToken ct)
    {
        // Use Bahrain calendar day boundaries (UTC+3)
        var todayBahrainStartUtc = BahrainTime.ToUtc(BahrainTime.Today);
        var countsTask = _salesClient.GetOperationalStatusCountsAsync(ct);
        var assignmentsTask = _db.OperationalAssignments
            .AsNoTracking()
            .Where(a => a.Status == "Assigned" || (a.Status == "Completed" && a.CompletedAt >= todayBahrainStartUtc))
            .ToListAsync(ct);

        await Task.WhenAll(countsTask, assignmentsTask);

        var counts = countsTask.Result;
        var assignments = assignmentsTask.Result ?? new System.Collections.Generic.List<Domain.Entities.OperationalAssignment>();

        var totalActiveAssignments = assignments.Count(a => a.Status == "Assigned");
        var myActiveAssignments = assignments.Where(a => a.Status == "Assigned" && a.AssignedToUserId == currentUserId).ToList();

        var visaActive = isAdmin
            ? assignments.Count(a => a.Status == "Assigned" && a.EntityType.ToUpper().Contains("VISA"))
            : myActiveAssignments.Count(a => a.EntityType.ToUpper().Contains("VISA"));

        var vfsActive = isAdmin
            ? assignments.Count(a => a.Status == "Assigned" && a.EntityType.ToUpper().Contains("VFS"))
            : myActiveAssignments.Count(a => a.EntityType.ToUpper().Contains("VFS"));

        var holidayActive = isAdmin
            ? assignments.Count(a => a.Status == "Assigned" && a.EntityType.ToUpper().Contains("HOLIDAY"))
            : myActiveAssignments.Count(a => a.EntityType.ToUpper().Contains("HOLIDAY"));

        var completedTodayCount = isAdmin
            ? assignments.Count(a => a.Status == "Completed" && a.CompletedAt >= todayBahrainStartUtc)
            : assignments.Count(a => a.Status == "Completed" && (a.CompletedByUserId == currentUserId || a.AssignedToUserId == currentUserId) && a.CompletedAt >= todayBahrainStartUtc);

        var totalPendingFromSales = counts.PendingVisasCount + counts.PendingVfsCount + counts.PendingHolidaysCount;
        var unassignedCount = Math.Max(0, totalPendingFromSales - totalActiveAssignments);

        return new DashboardSummaryResponse(
            PendingVisasCount: counts.PendingVisasCount,
            UnderReviewVisasCount: visaActive,
            PendingVfsCount: counts.PendingVfsCount,
            ProcessingVfsCount: vfsActive,
            PendingHolidaysCount: counts.PendingHolidaysCount,
            ProcessingHolidaysCount: holidayActive,
            PendingUnassignedCount: unassignedCount,
            MyOperationsCount: isAdmin ? totalActiveAssignments : myActiveAssignments.Count,
            CompletedTodayCount: completedTodayCount
        );
    }
}
