using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Persistence;

public sealed class OperationalVisaReadOnlyDbContext : OperationalDbContext, IOperationalVisaReadOnlyDbContext
{
    public OperationalVisaReadOnlyDbContext(DbContextOptions<OperationalVisaReadOnlyDbContext> options) : base(options)
    {
        ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        ChangeTracker.AutoDetectChangesEnabled = false;
    }

    IQueryable<OperationalAssignment> IOperationalVisaReadOnlyDbContext.OperationalAssignments =>
        base.OperationalAssignments.AsNoTracking();

    IQueryable<ApplicationViewSummary> IOperationalVisaReadOnlyDbContext.ApplicationViewSummaries =>
        base.ApplicationViewSummaries.AsNoTracking();

    IQueryable<AiVisaMonitoringState> IOperationalVisaReadOnlyDbContext.VisaMonitoringStates =>
        base.VisaMonitoringStates.AsNoTracking();

    IQueryable<AiVisaAgentAction> IOperationalVisaReadOnlyDbContext.VisaAgentActions =>
        base.VisaAgentActions.AsNoTracking();

    IQueryable<AiVisaStatusHistory> IOperationalVisaReadOnlyDbContext.VisaStatusHistories =>
        base.VisaStatusHistories.AsNoTracking();

    public override int SaveChanges() =>
        throw new InvalidOperationException("Strict read-only DbContext cannot execute SaveChanges.");

    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        throw new InvalidOperationException("Strict read-only DbContext cannot execute SaveChanges.");

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Strict read-only DbContext cannot execute SaveChangesAsync.");

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Strict read-only DbContext cannot execute SaveChangesAsync.");
}
