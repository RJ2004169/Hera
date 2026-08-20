using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hera.Infrastructure;

public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<HeraDbContext>
{
    public HeraDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<HeraDbContext>();
        var connectionString = "Host=localhost;Port=5432;Database=hera_db;Username=hera_user;Password=hera_password_dev;";
        optionsBuilder.UseNpgsql(connectionString);

        return new HeraDbContext(optionsBuilder.Options);
    }
}
