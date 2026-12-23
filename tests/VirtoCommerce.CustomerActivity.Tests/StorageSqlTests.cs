using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Repositories;
using VirtoCommerce.CustomerActivity.Data.Services;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

/// <summary>The query each storage gets, captured instead of sent: SQLite and the test share the instance's clock.</summary>
[Trait("Category", "Unit")]
public class StorageSqlTests
{
    [Theory]
    [InlineData("MySql", "UTC_TIMESTAMP(6)")]
    [InlineData("PostgreSql", "now()")]
    [InlineData("SqlServer", "GETUTCDATE()")]
    public async Task Cursor_JudgesTheSettleDelayByTheDatabasesClock_InTheQueryItself(string storage, string clock)
    {
        var capture = new CapturedCommands();
        var searchService = new CustomerActivityEventSearchService(RepositoryFactory(storage, capture));

        await searchService.GetEventsAfterAsync(0, 10);

        var sql = Assert.Single(capture.CommandTexts);
        Assert.Contains(clock, sql, StringComparison.Ordinal);
        Assert.Contains("ReceivedDate", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MySql")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Retention_DeletesABatchByAJoin_AsMySqlRefusesALimitInsideIn(string storage)
    {
        var capture = new CapturedCommands();
        var settingsResolver = new Mock<ICustomerActivityStoreSettingsResolver>();
        settingsResolver.Setup(x => x.ResolveAsync(It.IsAny<string>())).ReturnsAsync(new CustomerActivityStoreSettings());
        var service = new CustomerActivityEventService(RepositoryFactory(storage, capture), settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);

        await service.DeleteExpiredAsync(DateTime.UtcNow, TestContext.Current.CancellationToken);

        var sql = Assert.Single(capture.CommandTexts, x => x.StartsWith("DELETE", StringComparison.Ordinal));
        Assert.DoesNotContain(" IN (", sql, StringComparison.Ordinal);
        Assert.Contains(storage == "SqlServer" ? "TOP(" : "LIMIT ", sql, StringComparison.Ordinal);
        // A limit without an order is a warning of EF Core's in the platform's log.
        Assert.Contains("ORDER BY", sql, StringComparison.Ordinal);
        // 4,000 rows made SQL Server lock the whole table.
        Assert.Contains(2000, capture.ParameterValues);
    }

    private static Func<ICustomerActivityRepository> RepositoryFactory(string storage, IInterceptor interceptor)
    {
        var builder = new DbContextOptionsBuilder<CustomerActivityDbContext>().AddInterceptors(interceptor);
        var options = storage switch
        {
            "MySql" => builder.UseMySql("Server=unused", new MySqlServerVersion(new Version(8, 0, 13))).Options,
            "PostgreSql" => builder.UseNpgsql("Host=unused").Options,
            _ => builder.UseSqlServer("Data Source=unused").Options,
        };

        return () => new CustomerActivityRepository(new CustomerActivityDbContext(options));
    }

    private sealed class CapturedCommands : DbCommandInterceptor, IDbConnectionInterceptor
    {
        public List<string> CommandTexts { get; } = [];

        public List<object> ParameterValues { get; } = [];

        public ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(InterceptionResult.Suppress());
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            CommandTexts.Add(command.CommandText);

            // One store in the table, for the retention to read.
            var rows = new DataTable();

            if (command.CommandText.Contains("DISTINCT", StringComparison.Ordinal))
            {
                rows.Columns.Add("StoreId", typeof(string));
                rows.Rows.Add("store-1");
            }

            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(rows.CreateDataReader()));
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            CommandTexts.Add(command.CommandText);
            ParameterValues.AddRange(command.Parameters.Cast<DbParameter>().Select(x => x.Value));

            return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(0));
        }
    }
}
