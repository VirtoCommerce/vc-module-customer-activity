using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Data.Models;
using VirtoCommerce.Platform.Data.Extensions;
using VirtoCommerce.Platform.Data.Infrastructure;

namespace VirtoCommerce.CustomerActivity.Data.Repositories;

public class CustomerActivityDbContext : DbContextBase
{
    public CustomerActivityDbContext(DbContextOptions<CustomerActivityDbContext> options)
        : base(options)
    {
    }

    protected CustomerActivityDbContext(DbContextOptions options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<CustomerActivityEventEntity>(builder =>
        {
            builder.ToEntityTable("CustomerActivityEvent");
            builder.Property(x => x.Value).HasPrecision(ModuleConstants.Limits.ValuePrecision, ModuleConstants.Limits.ValueScale);

            // The connectors' cursor: the order rows were stored in, which neither the random id nor a client's clock gives.
            builder.Property(x => x.Sequence).ValueGeneratedOnAdd();
            builder.HasIndex(x => x.Sequence).IsUnique();

            // The database's clock when it inserts the row, never an instance's: the cursor's settle rule compares the two.
            builder.Property(x => x.ReceivedDate).ValueGeneratedOnAdd().Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);

            // What makes a repeated delivery a no-op.
            builder.HasIndex(x => new { x.Source, x.EventId }).IsUnique();

            // "What did this organization do", the read every customer-facing report starts from.
            builder.HasIndex(x => new { x.StoreId, x.OrganizationId, x.Name, x.OccurredDate });

            // Store-wide reports by event.
            builder.HasIndex(x => new { x.StoreId, x.Name, x.OccurredDate });

            // The retention cleanup.
            builder.HasIndex(x => new { x.StoreId, x.OccurredDate });
        });

        switch (Database.ProviderName)
        {
            case "Pomelo.EntityFrameworkCore.MySql":
                modelBuilder.ApplyConfigurationsFromAssembly(Assembly.Load("VirtoCommerce.CustomerActivity.Data.MySql"));
                break;
            case "Npgsql.EntityFrameworkCore.PostgreSQL":
                modelBuilder.ApplyConfigurationsFromAssembly(Assembly.Load("VirtoCommerce.CustomerActivity.Data.PostgreSql"));
                break;
            case "Microsoft.EntityFrameworkCore.SqlServer":
                modelBuilder.ApplyConfigurationsFromAssembly(Assembly.Load("VirtoCommerce.CustomerActivity.Data.SqlServer"));
                break;
        }
    }
}
