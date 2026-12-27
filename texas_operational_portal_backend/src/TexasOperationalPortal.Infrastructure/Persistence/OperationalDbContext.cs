using Microsoft.EntityFrameworkCore;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Persistence;

public class OperationalDbContext : DbContext, IOperationalDbContext
{
    public OperationalDbContext(DbContextOptions<OperationalDbContext> options) : base(options)
    {
    }

    protected OperationalDbContext(DbContextOptions options) : base(options)
    {
    }

    public DbSet<OperationalUser> Users { get; set; } = null!;
    public DbSet<RefreshToken> RefreshTokens { get; set; } = null!;
    public DbSet<AuditLog> AuditLogs { get; set; } = null!;
    public DbSet<OperationalAssignment> OperationalAssignments { get; set; } = null!;
    public DbSet<OperationalAssignmentHistory> OperationalAssignmentHistories { get; set; } = null!;
    public DbSet<WorkloadLimit> WorkloadLimits { get; set; } = null!;
    public DbSet<DealCancellationRequest> DealCancellationRequests { get; set; } = null!;
    public DbSet<UserEmailAccount> UserEmailAccounts { get; set; } = null!;
    public DbSet<ApplicationViewSummary> ApplicationViewSummaries { get; set; } = null!;
    public DbSet<ApplicationViewEvent> ApplicationViewEvents { get; set; } = null!;
    public DbSet<AiVisaAgentRun> VisaAgentRuns { get; set; } = null!;
    public DbSet<AiVisaAgentAction> VisaAgentActions { get; set; } = null!;
    public DbSet<AiVisaAgentSource> VisaAgentSources { get; set; } = null!;
    public DbSet<AiVisaStatusHistory> VisaStatusHistories { get; set; } = null!;
    public DbSet<AiVisaMonitoringState> VisaMonitoringStates { get; set; } = null!;
    public DbSet<AiVisaAgentSettings> VisaAgentSettings { get; set; } = null!;

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        return base.SaveChangesAsync(cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OperationalUser>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Email).IsUnique();
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Email).IsRequired().HasMaxLength(256);
            entity.Property(e => e.PasswordHash).IsRequired();
            entity.Property(e => e.UserType).HasConversion<string>().HasMaxLength(50);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
        });

        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Token);
            entity.Property(e => e.Token).IsRequired().HasMaxLength(256);
            entity.Property(e => e.IsUsed).HasDefaultValue(false);
            entity.HasOne(e => e.User)
                  .WithMany(u => u.RefreshTokens)
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Action).IsRequired().HasMaxLength(100);
            entity.Property(e => e.IpAddress).HasMaxLength(45);
        });

        modelBuilder.Entity<OperationalAssignment>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EntityType).IsRequired().HasMaxLength(50);
            entity.Property(e => e.EntityDocumentNumber).HasMaxLength(100);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(50).HasDefaultValue("Assigned");
            entity.Property(e => e.Remarks).HasMaxLength(500);

            // Filtered unique index to guarantee at most ONE active 'Assigned' record per EntityType + EntityId
            entity.HasIndex(e => new { e.EntityType, e.EntityId })
                  .IsUnique()
                  .HasFilter("[Status] = 'Assigned'");

            entity.HasOne(e => e.AssignedToUser)
                  .WithMany()
                  .HasForeignKey(e => e.AssignedToUserId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.CompletedByUser)
                  .WithMany()
                  .HasForeignKey(e => e.CompletedByUserId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.LastModifiedByUser)
                  .WithMany()
                  .HasForeignKey(e => e.LastModifiedByUserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OperationalAssignmentHistory>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Action).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Reason).HasMaxLength(500);

            entity.HasOne(e => e.Assignment)
                  .WithMany()
                  .HasForeignKey(e => e.AssignmentId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.PerformedByUser)
                  .WithMany()
                  .HasForeignKey(e => e.PerformedByUserId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.OldAssignedUser)
                  .WithMany()
                  .HasForeignKey(e => e.OldAssignedUserId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(e => e.NewAssignedUser)
                  .WithMany()
                  .HasForeignKey(e => e.NewAssignedUserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WorkloadLimit>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EntityType).IsRequired().HasMaxLength(50);
            entity.Property(e => e.MaxActiveLimit).HasDefaultValue(3);
        });

        modelBuilder.Entity<DealCancellationRequest>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ServiceType).IsRequired().HasMaxLength(30);
            entity.Property(e => e.DocumentNumber).HasMaxLength(100);
            entity.Property(e => e.ClientType).IsRequired().HasMaxLength(30);
            entity.Property(e => e.RecipientName).IsRequired().HasMaxLength(200);
            entity.Property(e => e.SalesmanName).HasMaxLength(150);
            entity.Property(e => e.PayableAmount).HasColumnType("decimal(19,3)");
            entity.Property(e => e.ApprovedSupplierCost).HasColumnType("decimal(19,3)");
            entity.Property(e => e.AdditionalDeduction).HasColumnType("decimal(19,3)");
            entity.Property(e => e.RecreditAmount).HasColumnType("decimal(19,3)");
            entity.Property(e => e.Reason).HasMaxLength(500);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(30).HasDefaultValue("Pending");
            entity.Property(e => e.RequestedByName).IsRequired().HasMaxLength(150);
            entity.Property(e => e.ReviewedByName).HasMaxLength(150);
            entity.Property(e => e.ReviewNote).HasMaxLength(500);

            entity.HasIndex(e => new { e.ServiceType, e.EntityId })
                  .IsUnique()
                  .HasFilter("[Status] = 'Pending'");
        });

        modelBuilder.Entity<UserEmailAccount>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Provider).IsRequired().HasMaxLength(32);
            entity.Property(e => e.Preset).IsRequired().HasMaxLength(32);
            entity.Property(e => e.EmailAddress).IsRequired().HasMaxLength(255);
            entity.Property(e => e.DisplayName).HasMaxLength(255);
            entity.Property(e => e.ImapHost).HasMaxLength(255);
            entity.Property(e => e.SmtpHost).HasMaxLength(255);

            entity.HasIndex(e => new { e.UserId, e.EmailAddress }).IsUnique();

            entity.HasOne(e => e.User)
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApplicationViewSummary>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ServiceType).IsRequired().HasMaxLength(30);
            entity.Property(e => e.DocumentNumber).HasMaxLength(100);
            entity.Property(e => e.CustomerName).HasMaxLength(200);
            entity.Property(e => e.LastProcessingStatus).HasMaxLength(60);
            entity.Property(e => e.ViewerName).IsRequired().HasMaxLength(150);
            entity.Property(e => e.ViewerRole).IsRequired().HasMaxLength(50);
            entity.Property(e => e.PortalCheckCount).HasDefaultValue(0);

            entity.HasIndex(e => new { e.ServiceType, e.EntityId, e.ViewerUserId }).IsUnique();
            entity.HasIndex(e => e.LastViewedAtUtc);
            entity.HasIndex(e => new { e.ViewerUserId, e.LastViewedAtUtc });
            entity.HasIndex(e => new { e.ServiceType, e.EntityId, e.LastPortalCheckedAtUtc });

            entity.HasOne(e => e.ViewerUser)
                  .WithMany()
                  .HasForeignKey(e => e.ViewerUserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApplicationViewEvent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ServiceType).IsRequired().HasMaxLength(30);
            entity.Property(e => e.ViewerName).IsRequired().HasMaxLength(150);
            entity.Property(e => e.ViewerRole).IsRequired().HasMaxLength(50);
            entity.Property(e => e.DocumentNumber).HasMaxLength(100);
            entity.Property(e => e.CustomerName).HasMaxLength(200);
            entity.Property(e => e.ProcessingStatusAtView).HasMaxLength(60);
            entity.Property(e => e.EventType).IsRequired().HasMaxLength(30).HasDefaultValue("PageView");

            entity.HasIndex(e => new { e.SummaryId, e.ViewedAtUtc });
            entity.HasIndex(e => e.ViewedAtUtc);
            entity.HasIndex(e => new { e.ServiceType, e.EntityId, e.EventType, e.ViewedAtUtc });

            entity.HasOne(e => e.Summary)
                  .WithMany(s => s.Events)
                  .HasForeignKey(e => e.SummaryId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AiVisaAgentRun>(entity =>
        {
            entity.ToTable("visa_agent_runs");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.RunType).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(32).HasDefaultValue("Running");
            entity.Property(e => e.ErrorSummary).HasMaxLength(1000);
            entity.Property(e => e.CorrelationId).IsRequired().HasMaxLength(64);

            entity.HasIndex(e => e.StartedAtUtc).HasDatabaseName("IX_VisaAgentRuns_StartedAtUtc");
            entity.HasIndex(e => e.Status).HasDatabaseName("IX_VisaAgentRuns_Status");
            entity.HasIndex(e => e.CorrelationId).IsUnique().HasDatabaseName("IX_VisaAgentRuns_CorrelationId");
        });

        modelBuilder.Entity<AiVisaAgentSource>(entity =>
        {
            entity.ToTable("visa_agent_sources");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.SourceType).IsRequired().HasMaxLength(40);
            entity.Property(e => e.ExternalMessageId).HasMaxLength(255);
            entity.Property(e => e.ExternalAttachmentId).HasMaxLength(255);
            entity.Property(e => e.ContentHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.DedupKey).IsRequired().HasMaxLength(256);
            entity.Property(e => e.ProcessingStatus).IsRequired().HasMaxLength(32).HasDefaultValue("Received");
            entity.Property(e => e.ErrorSummary).HasMaxLength(1000);

            entity.HasIndex(e => e.DedupKey).IsUnique().HasDatabaseName("IX_VisaAgentSources_DedupKey");
            entity.HasIndex(e => new { e.SourceType, e.MailboxAccountId, e.ExternalMessageId, e.ExternalAttachmentId })
                  .IsUnique()
                  .HasFilter("[ExternalMessageId] IS NOT NULL")
                  .HasDatabaseName("IX_VisaAgentSources_MailboxMessageDedup");
            entity.HasIndex(e => new { e.ProcessingStatus, e.ReceivedAtUtc })
                  .HasDatabaseName("IX_VisaAgentSources_ProcessingStatus_ReceivedAtUtc");
        });

        modelBuilder.Entity<AiVisaAgentAction>(entity =>
        {
            entity.ToTable("visa_agent_actions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ServiceType).IsRequired().HasMaxLength(30).HasDefaultValue("Visa");
            entity.Property(e => e.ActionType).IsRequired().HasMaxLength(64);
            entity.Property(e => e.ProposedValue).IsRequired().HasMaxLength(200);
            entity.Property(e => e.PreviousValue).HasMaxLength(200);
            entity.Property(e => e.ConfidenceScore).HasPrecision(5, 4);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(32).HasDefaultValue("Pending");
            entity.Property(e => e.ReviewRemarks).HasMaxLength(500);
            entity.Property(e => e.IdempotencyKey).IsRequired().HasMaxLength(128);
            entity.Property(e => e.RowVersion).IsRowVersion();

            entity.HasIndex(e => e.IdempotencyKey).IsUnique().HasDatabaseName("IX_VisaAgentActions_IdempotencyKey");
            entity.HasIndex(e => new { e.ServiceType, e.EntityId, e.ApplicantId })
                  .HasDatabaseName("IX_VisaAgentActions_Service_Entity_Applicant");
            entity.HasIndex(e => new { e.Status, e.CreatedAtUtc })
                  .HasDatabaseName("IX_VisaAgentActions_Status_CreatedAtUtc");

            entity.HasOne(e => e.Run)
                  .WithMany(r => r.Actions)
                  .HasForeignKey(e => e.RunId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Source)
                  .WithMany()
                  .HasForeignKey(e => e.SourceId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AiVisaStatusHistory>(entity =>
        {
            entity.ToTable("visa_status_history");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ServiceType).IsRequired().HasMaxLength(30).HasDefaultValue("Visa");
            entity.Property(e => e.PreviousStatus).HasMaxLength(64);
            entity.Property(e => e.NewStatus).IsRequired().HasMaxLength(64);
            entity.Property(e => e.SourceType).IsRequired().HasMaxLength(40);
            entity.Property(e => e.VerificationStatus).IsRequired().HasMaxLength(32).HasDefaultValue("Unverified");
            entity.Property(e => e.Remarks).HasMaxLength(500);

            entity.HasIndex(e => new { e.ServiceType, e.EntityId, e.CreatedAtUtc })
                  .HasDatabaseName("IX_VisaStatusHistory_Service_Entity_CreatedAt");
            entity.HasIndex(e => new { e.ServiceType, e.EntityId, e.ApplicantId })
                  .HasDatabaseName("IX_VisaStatusHistory_Service_Entity_Applicant");

            entity.HasOne(e => e.Source)
                  .WithMany()
                  .HasForeignKey(e => e.SourceId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AiVisaMonitoringState>(entity =>
        {
            entity.ToTable("visa_monitoring_states");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ServiceType).IsRequired().HasMaxLength(30).HasDefaultValue("Visa");
            entity.Property(e => e.GovernmentStatus).HasMaxLength(64);
            entity.Property(e => e.GovernmentStatusSource).HasMaxLength(64);
            entity.Property(e => e.MonitoringEnabled).HasDefaultValue(false);
            entity.Property(e => e.RequiresManualReview).HasDefaultValue(false);
            entity.Property(e => e.ConsecutiveFailures).HasDefaultValue(0);
            entity.Property(e => e.LastFailureOutcome).HasMaxLength(64);
            entity.Property(e => e.LastFailureMessage).HasMaxLength(500);
            entity.Property(e => e.RowVersion).IsRowVersion();

            entity.HasIndex(e => new { e.ServiceType, e.EntityId })
                  .IsUnique()
                  .HasFilter("[ApplicantId] IS NULL")
                  .HasDatabaseName("IX_VisaMonitoringStates_Service_Entity_AppLevel");

            entity.HasIndex(e => new { e.ServiceType, e.EntityId, e.ApplicantId })
                  .IsUnique()
                  .HasFilter("[ApplicantId] IS NOT NULL")
                  .HasDatabaseName("IX_VisaMonitoringStates_Service_Entity_ApplicantLevel");

            entity.HasIndex(e => new { e.MonitoringEnabled, e.NextCheckAtUtc })
                  .HasDatabaseName("IX_VisaMonitoringStates_Monitoring_NextCheck");
        });

        modelBuilder.Entity<AiVisaAgentSettings>(entity =>
        {
            entity.ToTable("visa_agent_settings");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.PollIntervalMinutes).HasDefaultValue(5);
            entity.Property(e => e.PerVisaCooldownMinutes).HasDefaultValue(120);
            entity.Property(e => e.PortalSyncBatchSize).HasDefaultValue(15);
            entity.Property(e => e.DelayBetweenChecksMs).HasDefaultValue(1000);
            entity.Property(e => e.LiveCheckerTimeoutSeconds).HasDefaultValue(60);
            entity.Property(e => e.AutoMoveToGovtProcessing).HasDefaultValue(true);
            entity.Property(e => e.AutoApplyApproval).HasDefaultValue(true);
            entity.Property(e => e.AutoApplyPrinted).HasDefaultValue(true);
            entity.Property(e => e.AutoApplyRejection).HasDefaultValue(true);
            entity.Property(e => e.OllamaTimeoutSeconds).HasDefaultValue(120);
            entity.Property(e => e.OllamaContextLength).HasDefaultValue(4096);
            entity.Property(e => e.OllamaMaxConcurrentRequests).HasDefaultValue(1);
            entity.Property(e => e.MonitoringMaxRetries).HasDefaultValue(3);
            entity.Property(e => e.DailyQuietHoursEnabled).HasDefaultValue(false);
            entity.Property(e => e.QuietHoursStartBahrain).HasMaxLength(10);
            entity.Property(e => e.QuietHoursEndBahrain).HasMaxLength(10);
        });

        base.OnModelCreating(modelBuilder);
    }
}
