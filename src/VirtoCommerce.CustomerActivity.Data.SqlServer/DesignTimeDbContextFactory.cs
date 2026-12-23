using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using VirtoCommerce.CustomerActivity.Data.Repositories;

namespace VirtoCommerce.CustomerActivity.Data.SqlServer;

public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<CustomerActivityDbContext>
{
    public CustomerActivityDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<CustomerActivityDbContext>();
        var connectionString = args.Length != 0 ? args[0] : "Server=(local);User=virto;Password=virto;Database=VirtoCommerce3;";

        builder.UseSqlServer(
            connectionString,
            options => options.MigrationsAssembly(typeof(SqlServerDataAssemblyMarker).Assembly.GetName().Name));

        return new CustomerActivityDbContext(builder.Options);
    }
}
