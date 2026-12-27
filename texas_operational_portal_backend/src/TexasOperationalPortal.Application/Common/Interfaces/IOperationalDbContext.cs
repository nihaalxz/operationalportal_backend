using Microsoft.EntityFrameworkCore;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Application.Common.Interfaces;

public interface IOperationalDbContext
{
    DbSet<OperationalUser> Users { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<OperationalAssignment> OperationalAssignments { get; }
    DbSet<OperationalAssignmentHistory> OperationalAssignmentHistories { get; }
    DbSet<WorkloadLimit> WorkloadLimits { get; }
    DbSet<DealCancellationRequest> DealCancellationRequests { get; }
    DbSet<UserEmailAccount> UserEmailAccounts { get; }
    DbSet<ApplicationViewSummary> ApplicationViewSummaries { get; }
    DbSet<ApplicationViewEvent> ApplicationViewEvents { get; }
    DbSet<AiVisaAgentRun> VisaAgentRuns { get; }
    DbSet<AiVisaAgentAction> VisaAgentActions { get; }
    DbSet<AiVisaAgentSource> VisaAgentSources { get; }
    DbSet<AiVisaStatusHistory> VisaStatusHistories { get; }
    DbSet<AiVisaMonitoringState> VisaMonitoringStates { get; }
    DbSet<AiVisaAgentSettings> VisaAgentSettings { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}
