using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Services.VisaAgent.Audit;

public sealed class VisaAgentAuditService : IVisaAgentAuditService
{
    private readonly IOperationalDbContext _db;
    private readonly ILogger<VisaAgentAuditService> _logger;

    public VisaAgentAuditService(IOperationalDbContext db, ILogger<VisaAgentAuditService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task RecordAuditEventAsync(long? userId, string action, string details, CancellationToken ct = default)
    {
        var safeAction = string.IsNullOrWhiteSpace(action) ? "VisaAgentEvent" : action.Trim();
        if (safeAction.Length > 100) safeAction = safeAction[..100];

        var safeDetails = VisaSensitiveDataRedactor.RedactAndTruncate(details, 1000);

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = safeAction,
            Details = safeDetails,
            Timestamp = DateTime.UtcNow
        });

        await _db.SaveChangesAsync(ct);

        _logger.LogInformation("VisaAgentAudit UserId={UserId} Action={Action} Details={Details}",
            userId, safeAction, safeDetails);
    }
}
