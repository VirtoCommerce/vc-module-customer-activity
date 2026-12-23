using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtoCommerce.CustomerActivity.Data.Models;

namespace VirtoCommerce.CustomerActivity.Data.PostgreSql;

public class CustomerActivityEventEntityConfiguration : IEntityTypeConfiguration<CustomerActivityEventEntity>
{
    public void Configure(EntityTypeBuilder<CustomerActivityEventEntity> builder)
    {
        // jsonb, so a report can reach into a property (properties->>'currency') without a release of the module.
        builder.Property(x => x.Properties).HasColumnType("jsonb");
        builder.Property(x => x.Context).HasColumnType("jsonb");

        builder.Property(x => x.Sequence).UseIdentityByDefaultColumn();

        // The moment of the row, not the start of its transaction as now() would give.
        builder.Property(x => x.ReceivedDate).HasDefaultValueSql("clock_timestamp()");
    }
}
