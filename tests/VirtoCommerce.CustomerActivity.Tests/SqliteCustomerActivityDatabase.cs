using System;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using VirtoCommerce.CustomerActivity.Data.Models;
using VirtoCommerce.CustomerActivity.Data.Repositories;

namespace VirtoCommerce.CustomerActivity.Tests;

/// <summary>A real relational database per test, so the queries and the unique index are the ones under test.</summary>
public sealed class SqliteCustomerActivityDatabase : IDisposable
{
    private readonly SqliteConnection _connection = new SqliteConnection("DataSource=:memory:");

    public SqliteCustomerActivityDatabase()
    {
        _connection.Open();

        using var dbContext = CreateContext();
        dbContext.Database.EnsureCreated();

        // SQLite numbers only its rowid; SQL Server, PostgreSQL and MySQL number the column themselves.
        dbContext.Database.ExecuteSqlRaw(
            "CREATE TRIGGER CustomerActivityEvent_Sequence AFTER INSERT ON CustomerActivityEvent BEGIN UPDATE CustomerActivityEvent SET Sequence = NEW.rowid WHERE rowid = NEW.rowid; END");
    }

    public Func<ICustomerActivityRepository> RepositoryFactory => () => new CustomerActivityRepository(CreateContext());

    public void Dispose()
    {
        _connection.Dispose();
    }

    public CustomerActivityDbContext CreateContext(params IInterceptor[] interceptors)
    {
        return new TestCustomerActivityDbContext(new DbContextOptionsBuilder<CustomerActivityDbContext>().UseSqlite(_connection).AddInterceptors(interceptors).Options);
    }

    private sealed class TestCustomerActivityDbContext : CustomerActivityDbContext
    {
        public TestCustomerActivityDbContext(DbContextOptions<CustomerActivityDbContext> options)
            : base(options)
        {
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // SQLite cannot aggregate a decimal column; SQL Server, PostgreSQL and MySQL, the real storages, can.
            modelBuilder.Entity<CustomerActivityEventEntity>().Property(x => x.Value).HasConversion<double?>();
            modelBuilder.Entity<CustomerActivityEventEntity>().Property(x => x.Sequence).HasDefaultValue(0L);
            modelBuilder.Entity<CustomerActivityEventEntity>().Property(x => x.ReceivedDate).HasDefaultValueSql("strftime('%Y-%m-%d %H:%M:%f', 'now')");
        }
    }
}
