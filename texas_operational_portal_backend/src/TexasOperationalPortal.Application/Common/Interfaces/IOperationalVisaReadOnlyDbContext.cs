using System.Linq;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Application.Common.Interfaces;

/// <summary>
/// Strictly read-only query surface for Phase 3 internal visa status projection.
/// Intentionally omits SaveChanges / write DbSets so callers cannot persist mutations.
/// </summary>
public interface IOperationalVisaReadOnlyDbContext
{
    IQueryable<OperationalAssignment> OperationalAssignments { get; }
    IQueryable<ApplicationViewSummary> ApplicationViewSummaries { get; }
    IQueryable<AiVisaMonitoringState> VisaMonitoringStates { get; }
    IQueryable<AiVisaAgentAction> VisaAgentActions { get; }
    IQueryable<AiVisaStatusHistory> VisaStatusHistories { get; }
}
