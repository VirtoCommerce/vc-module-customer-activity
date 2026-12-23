using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using VirtoCommerce.CustomerActivity.Data.Repositories;

namespace VirtoCommerce.CustomerActivity.Data.PostgreSql;

public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<CustomerActivityDbContext>
{
    public CustomerActivityDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<CustomerActivityDbContext>();
        var connectionString = args.Length != 0 ? args[0] : "Server=localhost;Username=virto;Password=virto;Database=VirtoCommerce3;";

        builder.UseNpgsql(
            connectionString,
            options => options.MigrationsAssembly(typeof(PostgreSqlDataAssemblyMarker).Assembly.GetName().Name));

        return new CustomerActivityDbContext(builder.Options);
    }
}
