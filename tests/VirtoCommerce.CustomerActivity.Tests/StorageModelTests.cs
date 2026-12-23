using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using VirtoCommerce.CustomerActivity.Data.Models;
using VirtoCommerce.CustomerActivity.Data.Repositories;
using Xunit;
using MySqlFactory = VirtoCommerce.CustomerActivity.Data.MySql.DesignTimeDbContextFactory;
using PostgreSqlFactory = VirtoCommerce.CustomerActivity.Data.PostgreSql.DesignTimeDbContextFactory;
using SqlServerFactory = VirtoCommerce.CustomerActivity.Data.SqlServer.DesignTimeDbContextFactory;

namespace VirtoCommerce.CustomerActivity.Tests;

/// <summary>Each provider's model and migrations, read without a database.</summary>
[Trait("Category", "Unit")]
public class StorageModelTests
{
    [Fact]
    public void SqlServer_KeepsJsonAsCheckedText_AndItsMigrationsMatchTheModel()
    {
        using var dbContext = new SqlServerFactory().CreateDbContext([]);
        var entityType = GetEntityType(dbContext);

        Assert.Equal("nvarchar(max)", entityType.FindProperty(nameof(CustomerActivityEventEntity.Properties)).GetColumnType());
        Assert.Equal("nvarchar(max)", entityType.FindProperty(nameof(CustomerActivityEventEntity.Context)).GetColumnType());
        Assert.Equal(
            ["CK_CustomerActivityEvent_Context_IsJson", "CK_CustomerActivityEvent_Properties_IsJson"],
            entityType.GetCheckConstraints().Select(x => x.Name).Order());
        Assert.False(dbContext.Database.HasPendingModelChanges());
    }

    [Fact]
    public void SqlServer_ClustersTheTableByStoreAndTime_AndNotByTheRandomKey()
    {
        using var dbContext = new SqlServerFactory().CreateDbContext([]);
        var entityType = GetEntityType(dbContext);
        var clustered = Assert.Single(entityType.GetIndexes(), x => x.IsClustered() == true);

        Assert.False(entityType.FindPrimaryKey().IsClustered());
        Assert.Equal([nameof(CustomerActivityEventEntity.StoreId), nameof(CustomerActivityEventEntity.OccurredDate)], clustered.Properties.Select(x => x.Name));
        Assert.Single(entityType.GetIndexes(), x => x.Properties.Select(p => p.Name).SequenceEqual(clustered.Properties.Select(p => p.Name)));
    }

    [Fact]
    public void PostgreSql_KeepsJsonAsJsonb_AndItsMigrationsMatchTheModel()
    {
        using var dbContext = new PostgreSqlFactory().CreateDbContext([]);
        var entityType = GetEntityType(dbContext);

        Assert.Equal("jsonb", entityType.FindProperty(nameof(CustomerActivityEventEntity.Properties)).GetColumnType());
        Assert.Equal("jsonb", entityType.FindProperty(nameof(CustomerActivityEventEntity.Context)).GetColumnType());
        Assert.Empty(entityType.GetCheckConstraints());
        Assert.Null(entityType.FindPrimaryKey().FindAnnotation("SqlServer:Clustered"));
        Assert.All(entityType.GetIndexes(), x => Assert.Null(x.FindAnnotation("SqlServer:Clustered")));
        Assert.False(dbContext.Database.HasPendingModelChanges());
    }

    [Fact]
    public void MySql_KeepsJsonAsJson_NumbersTheRowsByAUniqueKey_AndItsMigrationsMatchTheModel()
    {
        using var dbContext = new MySqlFactory().CreateDbContext([]);
        var entityType = GetEntityType(dbContext);
        var uniqueKey = Assert.Single(entityType.GetKeys(), x => !x.IsPrimaryKey());

        Assert.Equal("json", entityType.FindProperty(nameof(CustomerActivityEventEntity.Properties)).GetColumnType());
        Assert.Equal("json", entityType.FindProperty(nameof(CustomerActivityEventEntity.Context)).GetColumnType());
        Assert.Equal(nameof(CustomerActivityEventEntity.Sequence), Assert.Single(uniqueKey.Properties).Name);
        Assert.DoesNotContain(entityType.GetIndexes(), x => x.Properties.Any(p => p.Name == nameof(CustomerActivityEventEntity.Sequence)));
        Assert.False(dbContext.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Sequence_IsAnIdentityTheDatabaseNumbers_OnEveryStorage()
    {
        using var mySql = new MySqlFactory().CreateDbContext([]);
        using var postgreSql = new PostgreSqlFactory().CreateDbContext([]);
        using var sqlServer = new SqlServerFactory().CreateDbContext([]);

        Assert.Equal(
            MySqlValueGenerationStrategy.IdentityColumn,
            MySqlPropertyExtensions.GetValueGenerationStrategy(GetEntityType(mySql).FindProperty(nameof(CustomerActivityEventEntity.Sequence))));
        Assert.Equal(
            NpgsqlValueGenerationStrategy.IdentityByDefaultColumn,
            NpgsqlPropertyExtensions.GetValueGenerationStrategy(GetEntityType(postgreSql).FindProperty(nameof(CustomerActivityEventEntity.Sequence))));
        Assert.Equal(
            SqlServerValueGenerationStrategy.IdentityColumn,
            SqlServerPropertyExtensions.GetValueGenerationStrategy(GetEntityType(sqlServer).FindProperty(nameof(CustomerActivityEventEntity.Sequence))));
    }

    // Check constraints live in the design-time model only.
    private static IEntityType GetEntityType(CustomerActivityDbContext dbContext)
    {
        return dbContext.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(CustomerActivityEventEntity));
    }
}
