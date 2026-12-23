using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtoCommerce.CustomerActivity.Data.Models;

namespace VirtoCommerce.CustomerActivity.Data.MySql;

public class CustomerActivityEventEntityConfiguration : IEntityTypeConfiguration<CustomerActivityEventEntity>
{
    public void Configure(EntityTypeBuilder<CustomerActivityEventEntity> builder)
    {
        builder.Property(x => x.Properties).HasColumnType("json");
        builder.Property(x => x.Context).HasColumnType("json");

        // MySQL numbers a column only if CREATE TABLE makes it a key, so a unique key stands in for the unique index.
        var sequence = builder.Property(x => x.Sequence).UseMySqlIdentityColumn();
        builder.HasAlternateKey(x => x.Sequence);
        builder.Metadata.RemoveIndex([sequence.Metadata]);

        // UTC whatever the session's time zone; MySQL takes an expression as a default from 8.0.13.
        builder.Property(x => x.ReceivedDate).HasDefaultValueSql("(UTC_TIMESTAMP(6))");
    }
}
