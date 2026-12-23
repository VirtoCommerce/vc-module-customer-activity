using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using GraphQL.Server.Ui.GraphiQL;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Extensions;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.BackgroundJobs;
using VirtoCommerce.CustomerActivity.Data.Repositories;
using VirtoCommerce.CustomerActivity.Data.Services;
using VirtoCommerce.CustomerActivity.Web;
using VirtoCommerce.CustomerActivity.Xapi.Commands;
using VirtoCommerce.CustomerActivity.Xapi.Models;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.DistributedLock;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.Jobs;
using VirtoCommerce.Platform.Core.Modularity;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Services;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

/// <summary>What a project module plugs into: the queue for its own server events, its server-only names, its acceptance filters, the retention job and the rest of the Core contracts.</summary>
[Trait("Category", "Unit")]
public class ExtensionPointsTests
{
    private const string StoreId = "store-1";

    [Fact]
    public async Task Queue_AProjectModulesServerEvent_IsWrittenInTheBackground()
    {
        var written = new List<CustomerActivityEvent>();
        var service = new Mock<ICustomerActivityEventService>();
        service.Setup(x => x.SaveChangesAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<CustomerActivityEvent>, CancellationToken>((events, _) => written.AddRange(events))
            .ReturnsAsync(1);
        var provider = BuildProvider(services => services.AddSingleton(service.Object));
        var queue = provider.GetRequiredService<ICustomerActivityEventQueue>();

        queue.Enqueue([ServerEvent("quote_requested:q-1", "quote_requested")]);
        await provider.GetRequiredService<CustomerActivityEventQueue>().WriteQueuedAsync();

        Assert.Same(provider.GetRequiredService<CustomerActivityEventQueue>(), queue);
        Assert.Equal("quote_requested", Assert.Single(written).Name);
    }

    [Fact]
    public void Queue_NeverThrows_OnNothingOrANullEvent()
    {
        var queue = new CustomerActivityEventQueue(Mock.Of<ICustomerActivityEventService>(), NullLogger<CustomerActivityEventQueue>.Instance);

        Assert.Null(Record.Exception(() => queue.Enqueue(null)));
        Assert.Null(Record.Exception(() => queue.Enqueue([null])));
    }

    [Fact]
    public async Task ServerOnlyNames_AModuleDeclares_AreRefusedFromABrowser_AndKeptFromTheServer()
    {
        var offered = new List<CustomerActivityEvent>();
        var filter = new Mock<ICustomerActivityEventAcceptanceFilter>();
        filter.Setup(x => x.FilterAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>()))
            .Callback<IReadOnlyCollection<CustomerActivityEvent>>(offered.AddRange)
            .ReturnsAsync([]);
        var settingsResolver = new Mock<ICustomerActivityStoreSettingsResolver>();
        settingsResolver.Setup(x => x.ResolveAsync(It.IsAny<string>())).ReturnsAsync(new CustomerActivityStoreSettings { IsEnabled = true });
        var provider = BuildProvider(
            services => services.Configure<CustomerActivityOptions>(x => x.ServerOnlyEventNames.Add("quote_requested")).AddSingleton(filter.Object),
            services => services.AddSingleton(settingsResolver.Object).AddSingleton(TestUsers.None).AddSingleton(TestUsers.NoMembers));
        var service = provider.GetRequiredService<ICustomerActivityEventService>();
        var handler = new PushCustomerActivityEventsCommandHandler(service);
        var command = new PushCustomerActivityEventsCommand
        {
            StoreId = StoreId,
            UserId = "user-1",
            Events =
            [
                new CustomerActivityEventInput { Id = "e-1", Name = "quote_requested", OccurredDate = DateTime.UtcNow, UserId = "user-1" },
                new CustomerActivityEventInput { Id = "e-2", Name = ModuleConstants.EventNames.OrderCreated, OccurredDate = DateTime.UtcNow, UserId = "user-1" },
                new CustomerActivityEventInput { Id = "e-3", Name = "quote_viewed", OccurredDate = DateTime.UtcNow, UserId = "user-1" },
            ],
        };

        await handler.Handle(command, TestContext.Current.CancellationToken);
        await service.SaveChangesAsync([ServerEvent("quote_requested:q-1", "quote_requested")]);

        Assert.Equal([("quote_viewed", ModuleConstants.Sources.Browser), ("quote_requested", ModuleConstants.Sources.Server)], offered.Select(x => (x.Name, x.Source)));
    }

    [Fact]
    public void ServerOnlyName_ThatIsNotAValidEventName_IsAWarningAtStartup()
    {
        using var database = new SqliteCustomerActivityDatabase();
        var logger = new ListLogger<Module>();
        var provider = BuildProvider(
            services => services.Configure<CustomerActivityOptions>(x => x.ServerOnlyEventNames.UnionWith(["quote_requested", "Quote.Requested"])),
            services => StubStartup(services, Mock.Of<IEventHandlerRegistrar>(), () => database.CreateContext()).AddSingleton<ILogger<Module>>(logger));
        CreateModule().PostInitialize(new ApplicationBuilder(provider));

        Assert.Contains("Quote.Requested", Assert.Single(logger.Entries).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EventHandlers_AreRegisteredOnceTheTableIsThere_AndNotAfterAFailedMigration()
    {
        using var database = new SqliteCustomerActivityDatabase();
        var registrar = new Mock<IEventHandlerRegistrar>();
        var registrarAfterAFailure = new Mock<IEventHandlerRegistrar>();
        var unreachable = new DbContextOptionsBuilder<CustomerActivityDbContext>().UseSqlite("DataSource=/no/such/folder/activity.db").Options;

        CreateModule().PostInitialize(new ApplicationBuilder(BuildProvider(stubPlatform: services => StubStartup(services, registrar.Object, () => database.CreateContext()))));
        var failure = Record.Exception(() =>
            CreateModule().PostInitialize(new ApplicationBuilder(BuildProvider(stubPlatform: services => StubStartup(services, registrarAfterAFailure.Object, () => new CustomerActivityDbContext(unreachable))))));

        Assert.IsType<SqliteException>(failure);
        Assert.Equal(3, registrar.Invocations.Count);
        Assert.Empty(registrarAfterAFailure.Invocations);
    }

    // A duplicate or a deadlock with another delivery is handled: EF Core's own error in the log would be a false alarm.
    [Fact]
    public void AFailedInsert_IsLeftToTheServiceToLog_AndIsNoErrorOfEfCore()
    {
        using var provider = BuildProvider();

        var warnings = provider.GetRequiredService<DbContextOptions<CustomerActivityDbContext>>().FindExtension<CoreOptionsExtension>().WarningsConfiguration;

        Assert.Equal(LogLevel.Debug, warnings.GetLevel(CoreEventId.SaveChangesFailed));
        Assert.Equal(LogLevel.Debug, warnings.GetLevel(RelationalEventId.CommandError));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("search, quote_requested", true)]
    [InlineData("search", false)]
    public async Task AllowedEvents_OfAStore_ApplyToAModulesServerEventsAsToEveryOther(string allowedEvents, bool isStored)
    {
        using var database = new SqliteCustomerActivityDatabase();
        var settings = new CustomerActivityStoreSettings
        {
            IsEnabled = true,
            AllowedEvents = allowedEvents.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(),
        };
        var settingsResolver = new Mock<ICustomerActivityStoreSettingsResolver>();
        settingsResolver.Setup(x => x.ResolveAsync(It.IsAny<string>())).ReturnsAsync(settings);
        var service = new CustomerActivityEventService(database.RepositoryFactory, settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);

        var written = await service.SaveChangesAsync([ServerEvent("quote_requested:q-1", "quote_requested")]);

        Assert.Equal(isStored ? 1 : 0, written);
    }

    [Fact]
    public async Task AcceptanceFilter_OfADependentModule_ReachesTheService()
    {
        var filter = new Mock<ICustomerActivityEventAcceptanceFilter>();
        filter.Setup(x => x.FilterAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>())).ReturnsAsync([]);
        var settingsResolver = new Mock<ICustomerActivityStoreSettingsResolver>();
        settingsResolver.Setup(x => x.ResolveAsync(It.IsAny<string>())).ReturnsAsync(new CustomerActivityStoreSettings { IsEnabled = true });
        var provider = BuildProvider(
            services => services.AddSingleton(filter.Object),
            services => services.AddSingleton(settingsResolver.Object).AddSingleton(TestUsers.None).AddSingleton(TestUsers.NoMembers));

        var written = await provider.GetRequiredService<ICustomerActivityEventService>().SaveChangesAsync([ServerEvent("quote_requested:q-1", "quote_requested")]);

        Assert.Equal(0, written);
        filter.Verify(x => x.FilterAsync(It.Is<IReadOnlyCollection<CustomerActivityEvent>>(events => events.Single().Name == "quote_requested")));
    }

    [Fact]
    public async Task Retention_IsARecurringJobTheAdminSchedules_AndRunsTheServiceOfADependentModule()
    {
        var retention = new Mock<ICustomerActivityEventService>();
        retention.Setup(x => x.DeleteExpiredAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(0);
        var provider = BuildProvider(services => services.AddSingleton(retention.Object), services => services.AddSingleton<IDistributedLock>(new TestLock()));
        var registration = Assert.Single(provider.GetServices<RecurringJobRegistration>());

        await provider.GetRequiredService<CustomerActivityEventRetentionJobHandler>().Execute(new CustomerActivityEventRetentionJobPayload(), Mock.Of<IJobExecutionContext>(), TestContext.Current.CancellationToken);

        Assert.Equal("CustomerActivity.Retention", registration.Id);
        Assert.Same(ModuleConstants.Settings.BackgroundJobs.EnableRetention, registration.EnablerSetting);
        Assert.Same(ModuleConstants.Settings.BackgroundJobs.CronRetention, registration.CronSetting);
        Assert.DoesNotContain(ModuleConstants.Settings.BackgroundJobs.CronRetention, ModuleConstants.Settings.StoreLevelSettings);
        retention.Verify(x => x.DeleteExpiredAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Retention_ATriggeredRunIsNotRetried_TheNextOneDeletesTheSameRowsAndMore()
    {
        var provider = BuildProvider();
        var registration = Assert.Single(provider.GetServices<RecurringJobRegistration>());
        var backgroundJob = new Mock<IBackgroundJob>();

        await registration.Trigger(backgroundJob.Object, TestContext.Current.CancellationToken);

        backgroundJob.Verify(x => x.Enqueue<CustomerActivityEventRetentionJobHandler>(
            It.IsAny<object>(),
            It.Is<EnqueueOptions>(options => options.MaxRetryAttempts == 0),
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task Retention_WhileARunHoldsTheLock_AnotherIsSkipped_AndAFailedRunFailsTheJob()
    {
        var retention = new Mock<ICustomerActivityEventService>();
        retention.Setup(x => x.DeleteExpiredAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("the database is down"));
        var distributedLock = new TestLock();
        var logger = new ListLogger<CustomerActivityEventRetentionJobHandler>();
        var handler = new CustomerActivityEventRetentionJobHandler(retention.Object, distributedLock, logger);

        distributedLock.IsHeld = true;
        await handler.Execute(new CustomerActivityEventRetentionJobPayload(), Mock.Of<IJobExecutionContext>(), TestContext.Current.CancellationToken);
        distributedLock.IsHeld = false;
        var failure = await Record.ExceptionAsync(() => handler.Execute(new CustomerActivityEventRetentionJobPayload(), Mock.Of<IJobExecutionContext>(), TestContext.Current.CancellationToken));

        Assert.Equal(LogLevel.Information, Assert.Single(logger.Entries).Level);
        Assert.IsType<InvalidOperationException>(failure);
        retention.Verify(x => x.DeleteExpiredAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void OperatorUserId_ForAModulesOwnServerEvent_ComesFromTheSignedInTokensOperatorClaim()
    {
        var signedOutWithTheClaim = new ClaimsPrincipal(new ClaimsIdentity([new Claim(PlatformConstants.Security.Claims.OperatorUserId, "rep-1")]));

        Assert.Equal("rep-1", TestPrincipals.SignedIn("user-1", operatorUserId: "rep-1").GetOperatorUserId());
        Assert.Null(TestPrincipals.SignedIn("user-1", operatorUserId: "").GetOperatorUserId());
        Assert.Null(TestPrincipals.SignedIn("user-1").GetOperatorUserId());
        Assert.Null(signedOutWithTheClaim.GetOperatorUserId());
        Assert.Null(((ClaimsPrincipal)null).GetOperatorUserId());
    }

    private static ServiceProvider BuildProvider(Action<IServiceCollection> configure = null, Action<IServiceCollection> stubPlatform = null)
    {
        var services = new ServiceCollection();

        CreateModule().Initialize(services);
        // A module that depends on this one initializes after it.
        configure?.Invoke(services);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        stubPlatform?.Invoke(services);

        return services.BuildServiceProvider();
    }

    private static IServiceCollection StubStartup(IServiceCollection services, IEventHandlerRegistrar registrar, Func<CustomerActivityDbContext> createContext)
    {
        return services
            .AddSingleton(Mock.Of<ISettingsRegistrar>())
            .AddSingleton(registrar)
            .AddSingleton(Mock.Of<IStoreService>())
            .AddSingleton<Func<GraphiQLOptions>>(() => new GraphiQLOptions())
            .AddHttpContextAccessor()
            .AddScoped(_ => createContext())
            .AddSingleton(TestUsers.None)
            .AddSingleton(TestUsers.NoMembers);
    }

    private sealed class TestLock : IDistributedLock
    {
        public bool IsHeld { get; set; }

        public Task<IDistributedLockHandle> AcquireAsync(string resource, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<IDistributedLockHandle> TryAcquireAsync(string resource, TimeSpan timeout = default, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(IsHeld ? null : Mock.Of<IDistributedLockHandle>(x => x.Resource == resource));
        }
    }

    private static Module CreateModule()
    {
        return new Module
        {
            ModuleInfo = new ManifestModuleInfo(),
            Configuration = new ConfigurationBuilder().Build(),
        };
    }

    private static CustomerActivityEvent ServerEvent(string eventId, string name)
    {
        return new CustomerActivityEvent
        {
            EventId = eventId,
            Source = ModuleConstants.Sources.Server,
            Name = name,
            OccurredDate = DateTime.UtcNow,
            StoreId = StoreId,
            UserId = "user-1",
        };
    }
}
