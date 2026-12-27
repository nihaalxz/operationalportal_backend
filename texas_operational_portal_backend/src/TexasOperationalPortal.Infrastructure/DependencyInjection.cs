using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Application.Common.Interfaces.Email;
using TexasOperationalPortal.Application.Common.Options;
using TexasOperationalPortal.Application.Features.VisaAgent;
using TexasOperationalPortal.Infrastructure.Persistence;
using TexasOperationalPortal.Infrastructure.Services;
using TexasOperationalPortal.Infrastructure.Services.Email;
using TexasOperationalPortal.Infrastructure.Services.VisaAgent;
using TexasOperationalPortal.Infrastructure.Services.VisaAgent.AI;
using TexasOperationalPortal.Infrastructure.Services.VisaAgent.Audit;

namespace TexasOperationalPortal.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("OperationalConnection");

        services.AddHttpContextAccessor();

        services.AddDbContext<OperationalDbContext>(options =>
        {
            options.UseSqlServer(connectionString, sqlOptions =>
            {
                sqlOptions.EnableRetryOnFailure(
                    maxRetryCount: 5,
                    maxRetryDelay: System.TimeSpan.FromSeconds(30),
                    errorNumbersToAdd: null);
            });
        });

        services.AddScoped<IOperationalDbContext>(provider => provider.GetRequiredService<OperationalDbContext>());

        services.AddSingleton<StrictReadOnlySqlInterceptor>();
        var readOnlyConnectionString = ResolveOperationalReadOnlyConnectionString(configuration);
        services.AddDbContext<OperationalVisaReadOnlyDbContext>((provider, options) =>
        {
            options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
            options.AddInterceptors(provider.GetRequiredService<StrictReadOnlySqlInterceptor>());
            options.UseSqlServer(readOnlyConnectionString, sqlOptions =>
            {
                sqlOptions.EnableRetryOnFailure(
                    maxRetryCount: 5,
                    maxRetryDelay: System.TimeSpan.FromSeconds(30),
                    errorNumbersToAdd: null);
            });
        });
        services.AddScoped<IOperationalVisaReadOnlyDbContext>(provider => provider.GetRequiredService<OperationalVisaReadOnlyDbContext>());
        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<IAssignmentCacheService, AssignmentCacheService>();
        services.AddHttpClient();
        services.AddScoped<IAccountsPortalClient, AccountsPortalClient>();

        // Private per-user Email Integration (Google OAuth + IMAP/SMTP + AI Drafts)
        services.AddSingleton<IEmailCredentialProtector, AesEmailCredentialProtector>();
        services.AddScoped<GmailApiEmailClient>();
        services.AddScoped<ImapSmtpEmailClient>();
        services.AddScoped<IEmailService, EmailService>();
        services.AddScoped<IAiEmailDraftService, OllamaEmailDraftService>();

        // Visa AI Agent Foundation (Phase 1 & Phase 2)
        services.AddOptions<VisaAgentOptions>()
            .Bind(configuration.GetSection(VisaAgentOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHttpClient(OllamaVisaService.HttpClientName);
        services.AddSingleton<VisaOllamaConcurrencyGate>();
        services.AddScoped<IVisaAiService, OllamaVisaService>();
        services.AddSingleton<VisaPortalWorkerWakeSignal>();
        services.AddScoped<IVisaAgentSettingsService, VisaAgentSettingsService>();
        services.AddScoped<IVisaAgentHealthService, VisaAgentHealthService>();
        services.AddScoped<IVisaAgentAuditService, VisaAgentAuditService>();
        services.AddScoped<IVisaAgentOrchestrator, VisaAgentOrchestrator>();
        services.AddScoped<IVisaAgentQueryService, VisaAgentQueryService>();
        services.AddScoped<IInternalVisaStatusProjectionService, InternalVisaStatusProjectionService>();

        // Automatic Bahrain eVisa Portal Sync (Operations)
        services.AddHttpClient(OperationsVisaCheckerClient.HttpClientName);
        services.AddScoped<IOperationsVisaCheckerClient, OperationsVisaCheckerClient>();
        services.AddScoped<IVisaPortalSyncService, VisaPortalSyncService>();
        services.AddHostedService<VisaPortalMonitoringWorker>();

        // Register Typed HTTP client for Sales Portal internal API integration
        services.AddHttpClient<ISalesOperationsClient, SalesOperationsClient>((provider, client) =>
        {
            var config = provider.GetRequiredService<IConfiguration>();
            var baseAddress = config["SalesPortal:BaseAddress"] ?? "http://localhost:5003";
            client.BaseAddress = new System.Uri(baseAddress);
        });

        return services;
    }

    public static string? ResolveOperationalReadOnlyConnectionString(IConfiguration configuration)
    {
        var strictMode = configuration.GetValue<bool>("VisaAgent:ReadOnlyDatabase:StrictReadOnlyMode");
        var readOnlyConn = configuration.GetConnectionString("OperationalReadOnlyConnection");
        if (string.IsNullOrWhiteSpace(readOnlyConn))
        {
            readOnlyConn = configuration["VisaAgent:ReadOnlyDatabase:ConnectionString"];
        }

        var writableConn = configuration.GetConnectionString("OperationalConnection");

        if (strictMode)
        {
            if (string.IsNullOrWhiteSpace(readOnlyConn))
            {
                throw new System.InvalidOperationException(
                    "VisaAgent:ReadOnlyDatabase:StrictReadOnlyMode is enabled, but no dedicated read-only connection string (ConnectionStrings:OperationalReadOnlyConnection) is configured. Refusing to fall back to writable OperationalConnection.");
            }

            if (!string.IsNullOrWhiteSpace(writableConn) &&
                string.Equals(readOnlyConn.Trim(), writableConn.Trim(), System.StringComparison.OrdinalIgnoreCase))
            {
                throw new System.InvalidOperationException(
                    "VisaAgent:ReadOnlyDatabase:StrictReadOnlyMode is enabled, and OperationalReadOnlyConnection matches the writable OperationalConnection.");
            }

            return readOnlyConn;
        }

        return string.IsNullOrWhiteSpace(readOnlyConn) ? writableConn : readOnlyConn;
    }
}
