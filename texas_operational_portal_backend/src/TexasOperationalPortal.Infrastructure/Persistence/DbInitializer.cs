using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Domain.Entities;

namespace TexasOperationalPortal.Infrastructure.Persistence;

public static class DbInitializer
{
    public static async Task SeedAsync(IOperationalDbContext context, bool isDevelopmentOrTest)
    {
        if (isDevelopmentOrTest)
        {
            var hasDevAdmin = await context.Users.AnyAsync(u => u.Email == "admin@texasconnect.site");
            
            if (!hasDevAdmin)
            {
                var admin = new OperationalUser
                {
                    Name = "Admin",
                    Email = "admin@texasconnect.site",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    UserType = UserType.Admin,
                    IsActive = true,
                    PermissionsJson = "[\"visas\", \"vfs\", \"holidays\", \"manage_users\"]"
                };
                
                context.Users.Add(admin);
                await context.SaveChangesAsync(default);
            }

            var hasDevReceptionist = await context.Users.AnyAsync(u => u.Email == "receptionist@texasconnect.site");
            if (!hasDevReceptionist)
            {
                var receptionist = new OperationalUser
                {
                    Name = "Receptionist",
                    Email = "receptionist@texasconnect.site",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Reception@123"),
                    UserType = UserType.Receptionist,
                    IsActive = true,
                    PermissionsJson = "[\"visas\", \"vfs\", \"holidays\"]"
                };

                context.Users.Add(receptionist);
                await context.SaveChangesAsync(default);
            }
        }

        try
        {
            var relationalDb = context as DbContext;
            if (relationalDb != null)
            {
                await relationalDb.Database.ExecuteSqlRawAsync(@"
                    IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'WorkloadLimits')
                    BEGIN
                        CREATE TABLE [WorkloadLimits] (
                            [Id] bigint IDENTITY(1,1) NOT NULL,
                            [EntityType] nvarchar(50) NOT NULL,
                            [MaxActiveLimit] int NOT NULL DEFAULT 3,
                            [UserId] bigint NULL,
                            [UpdatedAt] datetime2 NOT NULL DEFAULT GETUTCDATE(),
                            [UpdatedByUserId] bigint NULL,
                            CONSTRAINT [PK_WorkloadLimits] PRIMARY KEY ([Id])
                        );
                    END

                    IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'DealCancellationRequests')
                    BEGIN
                        CREATE TABLE [DealCancellationRequests] (
                            [Id] bigint IDENTITY(1,1) NOT NULL,
                            [ServiceType] nvarchar(30) NOT NULL,
                            [EntityId] bigint NOT NULL,
                            [DocumentNumber] nvarchar(100) NULL,
                            [ClientType] nvarchar(30) NOT NULL,
                            [HeadId] bigint NULL,
                            [AgentId] bigint NULL,
                            [RecipientName] nvarchar(200) NOT NULL,
                            [SalesmanName] nvarchar(150) NULL,
                            [PayableAmount] decimal(19,3) NOT NULL,
                            [ApprovedSupplierCost] decimal(19,3) NOT NULL DEFAULT 0,
                            [AdditionalDeduction] decimal(19,3) NOT NULL DEFAULT 0,
                            [RecreditAmount] decimal(19,3) NOT NULL DEFAULT 0,
                            [Reason] nvarchar(500) NULL,
                            [Status] nvarchar(30) NOT NULL DEFAULT 'Pending',
                            [RequestedByUserId] bigint NOT NULL,
                            [RequestedByName] nvarchar(150) NOT NULL,
                            [RequestedAt] datetime2 NOT NULL DEFAULT GETUTCDATE(),
                            [ReviewedByUserId] bigint NULL,
                            [ReviewedByName] nvarchar(150) NULL,
                            [ReviewedAt] datetime2 NULL,
                            [ReviewNote] nvarchar(500) NULL,
                            CONSTRAINT [PK_DealCancellationRequests] PRIMARY KEY ([Id])
                        );
                        CREATE UNIQUE INDEX [IX_DealCancellationRequests_ServiceType_EntityId]
                            ON [DealCancellationRequests] ([ServiceType], [EntityId])
                            WHERE [Status] = 'Pending';
                    END
                    ELSE
                    BEGIN
                        IF COL_LENGTH('DealCancellationRequests', 'ApprovedSupplierCost') IS NULL
                            ALTER TABLE [DealCancellationRequests] ADD [ApprovedSupplierCost] decimal(19,3) NOT NULL DEFAULT 0;
                        IF COL_LENGTH('DealCancellationRequests', 'AdditionalDeduction') IS NULL
                            ALTER TABLE [DealCancellationRequests] ADD [AdditionalDeduction] decimal(19,3) NOT NULL DEFAULT 0;
                        IF COL_LENGTH('DealCancellationRequests', 'RecreditAmount') IS NULL
                            ALTER TABLE [DealCancellationRequests] ADD [RecreditAmount] decimal(19,3) NOT NULL DEFAULT 0;
                        IF COL_LENGTH('DealCancellationRequests', 'SalesmanName') IS NULL
                            ALTER TABLE [DealCancellationRequests] ADD [SalesmanName] nvarchar(150) NULL;
                    END

                    IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'UserEmailAccounts')
                    BEGIN
                        CREATE TABLE [UserEmailAccounts] (
                            [Id] bigint IDENTITY(1,1) NOT NULL,
                            [UserId] bigint NOT NULL,
                            [Provider] nvarchar(32) NOT NULL,
                            [Preset] nvarchar(32) NOT NULL,
                            [EmailAddress] nvarchar(255) NOT NULL,
                            [DisplayName] nvarchar(255) NULL,
                            [EncryptedAccessToken] nvarchar(max) NULL,
                            [EncryptedRefreshToken] nvarchar(max) NULL,
                            [TokenExpiresAtUtc] datetime2 NULL,
                            [ImapHost] nvarchar(255) NULL,
                            [ImapPort] int NULL,
                            [ImapUseSsl] bit NOT NULL,
                            [SmtpHost] nvarchar(255) NULL,
                            [SmtpPort] int NULL,
                            [SmtpUseSsl] bit NOT NULL,
                            [EncryptedPassword] nvarchar(max) NULL,
                            [IsDefault] bit NOT NULL,
                            [IsActive] bit NOT NULL,
                            [CreatedAt] datetime2 NOT NULL,
                            [UpdatedAt] datetime2 NOT NULL,
                            CONSTRAINT [PK_UserEmailAccounts] PRIMARY KEY ([Id]),
                            CONSTRAINT [FK_UserEmailAccounts_Users_UserId] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id]) ON DELETE CASCADE
                        );
                        CREATE UNIQUE INDEX [IX_UserEmailAccounts_UserId_EmailAddress]
                            ON [UserEmailAccounts] ([UserId], [EmailAddress]);
                    END

                    IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'ApplicationViewSummaries')
                    BEGIN
                        CREATE TABLE [ApplicationViewSummaries] (
                            [Id] bigint IDENTITY(1,1) NOT NULL,
                            [ServiceType] nvarchar(30) NOT NULL,
                            [EntityId] bigint NOT NULL,
                            [DocumentNumber] nvarchar(100) NULL,
                            [CustomerName] nvarchar(200) NULL,
                            [LastProcessingStatus] nvarchar(60) NULL,
                            [ViewerUserId] bigint NOT NULL,
                            [ViewerName] nvarchar(150) NOT NULL,
                            [ViewerRole] nvarchar(50) NOT NULL,
                            [VisitCount] int NOT NULL DEFAULT 1,
                            [FirstViewedAtUtc] datetime2 NOT NULL DEFAULT GETUTCDATE(),
                            [LastViewedAtUtc] datetime2 NOT NULL DEFAULT GETUTCDATE(),
                            CONSTRAINT [PK_ApplicationViewSummaries] PRIMARY KEY ([Id]),
                            CONSTRAINT [FK_ApplicationViewSummaries_Users_ViewerUserId] FOREIGN KEY ([ViewerUserId]) REFERENCES [Users] ([Id]) ON DELETE CASCADE
                        );
                        CREATE UNIQUE INDEX [IX_ApplicationViewSummaries_ServiceType_EntityId_ViewerUserId]
                            ON [ApplicationViewSummaries] ([ServiceType], [EntityId], [ViewerUserId]);
                        CREATE INDEX [IX_ApplicationViewSummaries_LastViewedAtUtc]
                            ON [ApplicationViewSummaries] ([LastViewedAtUtc]);
                        CREATE INDEX [IX_ApplicationViewSummaries_ViewerUserId_LastViewedAtUtc]
                            ON [ApplicationViewSummaries] ([ViewerUserId], [LastViewedAtUtc]);
                    END

                    IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'ApplicationViewEvents')
                    BEGIN
                        CREATE TABLE [ApplicationViewEvents] (
                            [Id] bigint IDENTITY(1,1) NOT NULL,
                            [SummaryId] bigint NOT NULL,
                            [ServiceType] nvarchar(30) NOT NULL,
                            [EntityId] bigint NOT NULL,
                            [ViewerUserId] bigint NOT NULL,
                            [ViewerName] nvarchar(150) NOT NULL,
                            [ViewerRole] nvarchar(50) NOT NULL,
                            [DocumentNumber] nvarchar(100) NULL,
                            [CustomerName] nvarchar(200) NULL,
                            [ProcessingStatusAtView] nvarchar(60) NULL,
                            [ViewedAtUtc] datetime2 NOT NULL DEFAULT GETUTCDATE(),
                            CONSTRAINT [PK_ApplicationViewEvents] PRIMARY KEY ([Id]),
                            CONSTRAINT [FK_ApplicationViewEvents_ApplicationViewSummaries_SummaryId] FOREIGN KEY ([SummaryId]) REFERENCES [ApplicationViewSummaries] ([Id]) ON DELETE CASCADE
                        );
                        CREATE INDEX [IX_ApplicationViewEvents_SummaryId_ViewedAtUtc]
                            ON [ApplicationViewEvents] ([SummaryId], [ViewedAtUtc]);
                        CREATE INDEX [IX_ApplicationViewEvents_ViewedAtUtc]
                            ON [ApplicationViewEvents] ([ViewedAtUtc]);
                    END
                ");
            }
        }
        catch { }

        if (!await context.WorkloadLimits.AnyAsync())
        {
            context.WorkloadLimits.AddRange(
                new WorkloadLimit { EntityType = "VISA", MaxActiveLimit = 3, UpdatedAt = DateTime.UtcNow },
                new WorkloadLimit { EntityType = "VFS", MaxActiveLimit = 3, UpdatedAt = DateTime.UtcNow },
                new WorkloadLimit { EntityType = "HOLIDAY", MaxActiveLimit = 3, UpdatedAt = DateTime.UtcNow }
            );
            await context.SaveChangesAsync(default);
        }

        // Production bootstrap flow
        var bootstrapEmail = Environment.GetEnvironmentVariable("ADMIN_BOOTSTRAP_EMAIL");
        var bootstrapPassword = Environment.GetEnvironmentVariable("ADMIN_BOOTSTRAP_PASSWORD");

        if (!string.IsNullOrWhiteSpace(bootstrapEmail) && !string.IsNullOrWhiteSpace(bootstrapPassword))
        {
            if (bootstrapPassword.Equals("Admin@123", StringComparison.OrdinalIgnoreCase) || bootstrapPassword.Length < 8)
            {
                throw new InvalidOperationException("CRITICAL: Insecure bootstrap credentials are forbidden in production environments.");
            }

            var normalizedEmail = bootstrapEmail.Trim().ToLowerInvariant();
            var hasAdmin = await context.Users.AnyAsync(u => u.Email == normalizedEmail);
            if (!hasAdmin)
            {
                var admin = new OperationalUser
                {
                    Name = "Bootstrap Administrator",
                    Email = normalizedEmail,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword(bootstrapPassword),
                    UserType = UserType.Admin,
                    IsActive = true,
                    PermissionsJson = "[\"visas\", \"vfs\", \"holidays\", \"manage_users\"]"
                };
                
                context.Users.Add(admin);
                await context.SaveChangesAsync(default);
            }
        }

        // Optional production bootstrap flow for Receptionist
        var receptionistEmail = Environment.GetEnvironmentVariable("RECEPTIONIST_BOOTSTRAP_EMAIL");
        var receptionistPassword = Environment.GetEnvironmentVariable("RECEPTIONIST_BOOTSTRAP_PASSWORD");

        if (!string.IsNullOrWhiteSpace(receptionistEmail) && !string.IsNullOrWhiteSpace(receptionistPassword))
        {
            if (receptionistPassword.Length < 8)
            {
                throw new InvalidOperationException("CRITICAL: Receptionist bootstrap password must be at least 8 characters long.");
            }

            var normalizedRecEmail = receptionistEmail.Trim().ToLowerInvariant();
            var hasReceptionist = await context.Users.AnyAsync(u => u.Email == normalizedRecEmail);
            if (!hasReceptionist)
            {
                var receptionist = new OperationalUser
                {
                    Name = "Receptionist",
                    Email = normalizedRecEmail,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword(receptionistPassword),
                    UserType = UserType.Receptionist,
                    IsActive = true,
                    PermissionsJson = "[\"visas\", \"vfs\", \"holidays\"]"
                };

                context.Users.Add(receptionist);
                await context.SaveChangesAsync(default);
            }
        }
    }
}
