using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TexasOperationalPortal.Application.Common.Interfaces;
using TexasOperationalPortal.Infrastructure.Persistence;

namespace TexasOperationalPortal.IntegrationTests;

public sealed class SqlCommandSpyInterceptor : DbCommandInterceptor
{
    private readonly object _lock = new();
    private readonly List<string> _commands = new();

    public void Clear()
    {
        lock (_lock) _commands.Clear();
    }

    public IReadOnlyList<string> Snapshot()
    {
        lock (_lock) return _commands.ToList();
    }

    private void Record(DbCommand command)
    {
        lock (_lock) _commands.Add(command.CommandText ?? string.Empty);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Record(command);
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Record(command);
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Record(command);
        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }
}

public class OperationalApiTestFactory : WebApplicationFactory<Program>
{
    public const string TestInternalProjectionApiKey = "ops-test-internal-proj-key-999";

    public Mock<ISalesOperationsClient> SalesClientMock { get; } = new();
    public SqlCommandSpyInterceptor SqlSpy { get; } = new();

    public string ConnectionString { get; }
    public string ReadOnlyConnectionString { get; }

    public OperationalApiTestFactory()
    {
        ConnectionString = "Server=localhost\\SQLEXPRESS;Database=TexasOperationalPortal_HTTP_Tests;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True;";
        ReadOnlyConnectionString = "Server=localhost\\SQLEXPRESS;Database=TexasOperationalPortal_HTTP_Tests;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True;ApplicationIntent=ReadOnly;";
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Test");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:OperationalConnection"] = ConnectionString,
                ["ConnectionStrings:OperationalReadOnlyConnection"] = ReadOnlyConnectionString,
                ["VisaAgent:ReadOnlyDatabase:StrictReadOnlyMode"] = "true",
                ["VisaAgent:InternalProjection:ApiKey"] = TestInternalProjectionApiKey
            });
        });

        builder.ConfigureTestServices(services =>
        {
            var dbContextDescriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<OperationalDbContext>));
            if (dbContextDescriptor != null)
            {
                services.Remove(dbContextDescriptor);
            }

            services.AddDbContext<OperationalDbContext>(options =>
            {
                options.UseSqlServer(ConnectionString);
                options.AddInterceptors(SqlSpy);
                options.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
            });

            var roDbDescriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<OperationalVisaReadOnlyDbContext>));
            if (roDbDescriptor != null)
            {
                services.Remove(roDbDescriptor);
            }

            services.AddDbContext<OperationalVisaReadOnlyDbContext>((provider, options) =>
            {
                options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
                options.UseSqlServer(ReadOnlyConnectionString);
                options.AddInterceptors(provider.GetRequiredService<StrictReadOnlySqlInterceptor>(), SqlSpy);
                options.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
            });

            // Replace ISalesOperationsClient with mock
            var salesClientDescriptor = services.SingleOrDefault(d => d.ServiceType == typeof(ISalesOperationsClient));
            if (salesClientDescriptor != null) services.Remove(salesClientDescriptor);
            services.AddSingleton(SalesClientMock.Object);
        });
    }

    public async Task InitializeDatabaseAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationalDbContext>();
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
        await DbInitializer.SeedAsync(db, true);
    }
}
