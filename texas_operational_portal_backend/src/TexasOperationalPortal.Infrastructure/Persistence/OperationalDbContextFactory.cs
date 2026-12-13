using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace TexasOperationalPortal.Infrastructure.Persistence;

public class OperationalDbContextFactory : IDesignTimeDbContextFactory<OperationalDbContext>
{
    public OperationalDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<OperationalDbContext>();
        optionsBuilder.UseSqlServer("Server=localhost;Database=TexasOperationalDesignTime;Trusted_Connection=True;TrustServerCertificate=True;");
        return new OperationalDbContext(optionsBuilder.Options);
    }
}
