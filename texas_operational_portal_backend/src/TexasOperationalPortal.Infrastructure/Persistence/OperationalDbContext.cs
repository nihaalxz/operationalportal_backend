using Microsoft.EntityFrameworkCore;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Persistence;

public sealed class OperationalDbContext : DbContext, IOperationalDbContext
{
    public OperationalDbContext(DbContextOptions<OperationalDbContext> options) : base(options)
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

        base.OnModelCreating(modelBuilder);
    }
}
