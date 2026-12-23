using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VirtoCommerce.CustomerActivity.Data.Models;

namespace VirtoCommerce.CustomerActivity.Data.SqlServer;

public class CustomerActivityEventEntityConfiguration : IEntityTypeConfiguration<CustomerActivityEventEntity>
{
    public void Configure(EntityTypeBuilder<CustomerActivityEventEntity> builder)
    {
        // Rows are written in time order and read and deleted by store and time; a random string key would scatter them.
        builder.HasKey(x => x.Id).IsClustered(false);
        builder.HasIndex(x => new { x.StoreId, x.OccurredDate }).IsClustered();
        builder.Property(x => x.Sequence).UseIdentityColumn();
        builder.Property(x => x.ReceivedDate).HasDefaultValueSql("SYSUTCDATETIME()");

        // Checked text, not the native json type: the database must work at compatibility level 120.
        builder.Property(x => x.Properties).HasColumnType("nvarchar(max)");
        builder.Property(x => x.Context).HasColumnType("nvarchar(max)");

        builder.ToTable(table =>
        {
            table.HasCheckConstraint("CK_CustomerActivityEvent_Properties_IsJson", "[Properties] IS NULL OR ISJSON([Properties]) = 1");
            table.HasCheckConstraint("CK_CustomerActivityEvent_Context_IsJson", "[Context] IS NULL OR ISJSON([Context]) = 1");
        });
    }
}
