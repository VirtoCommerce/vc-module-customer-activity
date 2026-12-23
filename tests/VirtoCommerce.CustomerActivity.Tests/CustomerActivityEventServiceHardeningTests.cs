using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Models;
using VirtoCommerce.CustomerActivity.Data.Repositories;
using VirtoCommerce.CustomerActivity.Data.Services;
using VirtoCommerce.CustomerActivity.Xapi.Commands;
using VirtoCommerce.CustomerActivity.Xapi.Models;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Events;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

/// <summary>What must hold when the input is hostile, the database refuses a row or the event store is slow.</summary>
[Trait("Category", "Unit")]
public sealed class CustomerActivityEventServiceHardeningTests : IDisposable
{
    private const string StoreId = "store-1";
    private static readonly DateTime _now = new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteCustomerActivityDatabase _database = new SqliteCustomerActivityDatabase();
    private readonly CustomerActivityStoreSettings _settings = new CustomerActivityStoreSettings { IsEnabled = true };
    private readonly Mock<ICustomerActivityStoreSettingsResolver> _settingsResolver = new Mock<ICustomerActivityStoreSettingsResolver>();
    private readonly CustomerActivityEventSearchService _searchService;

    public CustomerActivityEventServiceHardeningTests()
    {
        _settingsResolver.Setup(x => x.ResolveAsync(It.IsAny<string>())).ReturnsAsync(_settings);
        _searchService = new CustomerActivityEventSearchService(_database.RepositoryFactory);
    }

    public void Dispose()
    {
        _database.Dispose();
    }

    [Fact]
    public async Task AnEventThatCannotBeSerializedOrIsTooLarge_CostsOnlyItself_AndAServerOneIsAWarning()
    {
        var logger = new ListLogger<CustomerActivityEventService>();
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, logger);
        var unserializable = Server("e-unreadable");
        unserializable.Properties["quote"] = new UnreadableValue();
        var tooLarge = Server("e-large");
        tooLarge.Properties["note"] = new string('x', ModuleConstants.Limits.MaxPropertiesLength);
        var largeContext = Build("e-large-context");
        largeContext.Context["referrer"] = new string('x', ModuleConstants.Limits.MaxContextLength);
        var justFits = Server("e-fits");
        justFits.Properties["note"] = new string('x', ModuleConstants.Limits.MaxPropertiesLength - "{\"note\":\"\"}".Length);

        var written = await service.SaveChangesAsync([Build("e-1"), unserializable, tooLarge, largeContext, justFits, Server("e-2")]);

        Assert.Equal(3, written);
        Assert.Equal(["e-1", "e-2", "e-fits"], (await SearchAsync(new CustomerActivityEventSearchCriteria())).Results.Select(x => x.EventId).Order());
        var warnings = logger.Entries.Where(x => x.Level == LogLevel.Warning).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains("e-unreadable", warnings[0].Message, StringComparison.Ordinal);
        Assert.IsType<JsonSerializationException>(warnings[0].Exception);
        Assert.Contains("e-large", warnings[1].Message, StringComparison.Ordinal);
        Assert.Contains(logger.Entries, x => x.Level == LogLevel.Debug && x.Message.Contains("e-large-context", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AVisitWithANulInItsCampaign_IsStoredWithoutIt_FromTheBrowserAndFromAnotherModule()
    {
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);
        var command = new PushCustomerActivityEventsCommand
        {
            StoreId = StoreId,
            UserId = "user-1",
            Events =
            [
                new CustomerActivityEventInput { Id = "e-view", Name = ModuleConstants.EventNames.PageView, OccurredDate = DateTime.UtcNow, UserId = "user-1", Context = "{\"utm_source\":\"\\u0000x\",\"utm_medium\":\"m" + (char)0xD800 + "\"}" },
                new CustomerActivityEventInput { Id = "e-search", Name = ModuleConstants.EventNames.Search, OccurredDate = DateTime.UtcNow, UserId = "user-1", Properties = "{\"search_term\":\"bo\\u0000lt\"}", Context = "{\"utm_source\":\"\\u0000x\"}" },
            ],
        };
        var serverEvent = Build("e-server", "quote_requested");
        serverEvent.Source = ModuleConstants.Sources.Server;
        serverEvent.Properties = new Dictionary<string, object> { ["quote_number"] = "Q-1" + (char)0xDBFF };

        await new PushCustomerActivityEventsCommandHandler(service).Handle(command, TestContext.Current.CancellationToken);
        await service.SaveChangesAsync([serverEvent]);

        var stored = (await SearchAsync(new CustomerActivityEventSearchCriteria())).Results.ToDictionary(x => x.EventId);
        using var repository = _database.RepositoryFactory();
        var rows = await repository.CustomerActivityEvents.AsNoTracking().ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["e-search", "e-server", "e-view"], stored.Keys.Order());
        Assert.Equal("x", stored["e-view"].Context["utm_source"]);
        Assert.Equal("m", stored["e-view"].Context["utm_medium"]);
        Assert.Equal("bolt", stored["e-search"].Subject);
        Assert.Equal("Q-1", stored["e-server"].Properties["quote_number"]);
        // What each database refuses: PostgreSQL any NUL or half pair, SQL Server's check any text that is not JSON.
        Assert.All(rows.SelectMany(x => new[] { x.Properties, x.Context }).Where(x => x != null), json =>
        {
            Assert.True(CustomerActivityEventNormalizer.IsStorable(json));
            Assert.DoesNotContain("\\u0000", json, StringComparison.Ordinal);
            Assert.IsType<JObject>(JToken.Parse(json));
        });
    }

    [Fact]
    public async Task ServerOnlyNames_AreRefusedFromABrowser_ThroughTheMutationOrStraightToTheService()
    {
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);
        var command = new PushCustomerActivityEventsCommand
        {
            StoreId = StoreId,
            UserId = "user-1",
            Events = ModuleConstants.EventNames.ServerOnly
                .Append(ModuleConstants.EventNames.Search)
                .Select((name, i) => new CustomerActivityEventInput { Id = $"m-{i}", Name = name, OccurredDate = DateTime.UtcNow, UserId = "user-1" })
                .ToList(),
        };
        var direct = ModuleConstants.EventNames.ServerOnly.Select((name, i) => Build($"w-{i}", name)).ToList();
        var order = Server("s-1");
        order.Name = ModuleConstants.EventNames.OrderCreated;

        await new PushCustomerActivityEventsCommandHandler(service).Handle(command, CancellationToken.None);
        await service.SaveChangesAsync([.. direct, order]);

        var stored = (await SearchAsync(new CustomerActivityEventSearchCriteria())).Results;
        Assert.Equal([(ModuleConstants.EventNames.Search, ModuleConstants.Sources.Browser), (ModuleConstants.EventNames.OrderCreated, ModuleConstants.Sources.Server)],
            stored.OrderBy(x => x.Source).Select(x => (x.Name, x.Source)));
    }

    [Fact]
    public async Task AMalformedServerEvent_IsAWarning_AndAMalformedBrowserOneIsNot()
    {
        var logger = new ListLogger<CustomerActivityEventService>();
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, logger);
        var server = Server("q-1");
        server.Name = "Quote.Requested";

        await service.SaveChangesAsync([server, Build("b-1", "Search")]);

        Assert.Contains("Quote.Requested", Assert.Single(logger.Entries, x => x.Level == LogLevel.Warning).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASearchTermThatLooksLikeADate_IsStoredAsTheTextThatWasTyped()
    {
        const string term = "2026-11-24T10:00:00+02:00";
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);

        var command = new PushCustomerActivityEventsCommand
        {
            StoreId = StoreId,
            UserId = "user-1",
            Events = [new CustomerActivityEventInput { Id = "e-1", Name = ModuleConstants.EventNames.Search, OccurredDate = DateTime.UtcNow, UserId = "user-1", Properties = $"{{\"search_term\":\"{term}\"}}" }],
        };

        await new PushCustomerActivityEventsCommandHandler(service).Handle(command, CancellationToken.None);
        var stored = Assert.Single((await SearchAsync(new CustomerActivityEventSearchCriteria())).Results);

        Assert.Equal(term, stored.Properties["search_term"]);
        Assert.Equal(term.ToLowerInvariant(), stored.Subject);
    }

    [Fact]
    public async Task AGuestOrder_IsStoredWhateverTheAnonymousSetting_AndAGuestBrowserEventIsNot()
    {
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);
        var order = new CustomerOrder { Id = "o-1", StoreId = StoreId, CustomerId = "guest-1", IsAnonymous = true, Total = 10m };
        var orderEvents = new OrderEventMapper().Map(new GenericChangedEntry<CustomerOrder>(order, EntryState.Added), null).ToArray();

        var written = await service.SaveChangesAsync([.. orderEvents, Build("e-browser", userId: null)]);
        var stored = Assert.Single((await SearchAsync(new CustomerActivityEventSearchCriteria())).Results);

        Assert.Equal(1, written);
        Assert.Equal(ModuleConstants.EventNames.OrderCreated, stored.Name);
        Assert.Null(stored.UserId);
        Assert.Equal("guest-1", stored.AnonymousId);
        Assert.Equal(ModuleConstants.SessionKinds.Anonymous, stored.SessionKind);
    }

    [Fact]
    public async Task TheDatabaseItself_RefusesASecondRowWithTheSameSourceAndEventId()
    {
        using var repository = _database.RepositoryFactory();
        repository.Add(Entity("row-1", "e-1"));
        repository.Add(Entity("row-2", "e-1"));

        await Assert.ThrowsAsync<DbUpdateException>(() => repository.UnitOfWork.CommitAsync());
    }

    [Fact]
    public async Task AnEventTheDatabaseRefuses_CostsOnlyItself()
    {
        var service = new RefusingService(_database.RepositoryFactory, _settingsResolver.Object, NullLogger<CustomerActivityEventService>.Instance, "e-bad");

        var written = await service.SaveChangesAsync([Build("e-1"), Build("e-bad"), Build("e-2")]);
        var stored = (await SearchAsync(new CustomerActivityEventSearchCriteria())).Results.Select(x => x.EventId);

        Assert.Equal(2, written);
        Assert.Equal(["e-1", "e-2"], stored.Order());
    }

    [Fact]
    public async Task EventsTheDatabaseRefuses_AreOneWarningPerBatch_WhoeverSentThem_AndNamedAtDebug()
    {
        var logger = new ListLogger<CustomerActivityEventService>();
        var service = new RefusingService(_database.RepositoryFactory, _settingsResolver.Object, logger, "s-bad", "b-bad");

        await service.SaveChangesAsync([Server("s-bad"), Server("s-ok"), Build("b-bad")]);
        await service.SaveChangesAsync([Build("b-ok"), Build("b-bad")]);

        var warnings = logger.Entries.Where(x => x.Level == LogLevel.Warning).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains("2 of 3 event(s)", warnings[0].Message, StringComparison.Ordinal);
        Assert.Contains("1 of 2 event(s)", warnings[1].Message, StringComparison.Ordinal);
        Assert.All(warnings, x => Assert.IsType<DbUpdateException>(x.Exception));
        Assert.Equal(["b-bad", "b-bad", "s-bad"], logger.Entries.Where(x => x.Level == LogLevel.Debug).Select(x => x.Message.Split(' ')[4]).Order());
    }

    [Fact]
    public async Task ATableThatRefusesEveryInsert_IsGivenUpAfterThreeEvents_AndTheRestIsReportedWithThem()
    {
        var logger = new ListLogger<CustomerActivityEventService>();
        var saves = new List<string[]>();
        var service = ServiceOver(logger, eventIds =>
        {
            saves.Add(eventIds);
            throw new DbUpdateException("the command timed out");
        });

        var written = await service.SaveChangesAsync(Enumerable.Range(0, 50).Select(i => Build($"b-{i:00}")).ToList());

        Assert.Equal(0, written);
        Assert.Equal([50, 50, 1, 1, 1], saves.Select(x => x.Length));
        var warning = Assert.Single(logger.Entries, x => x.Level == LogLevel.Warning);
        Assert.Contains("50 of 50 event(s) could not be stored, 47 of them", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyAnInsertStartsTheCountOfRefusalsAgain_AnEventAlreadyStoredDoesNot()
    {
        var logger = new ListLogger<CustomerActivityEventService>();
        var service = ServiceOver(logger, eventIds =>
        {
            if (eventIds.Any(x => x.Contains("bad", StringComparison.Ordinal)))
            {
                throw Deadlock();
            }
        });
        StoreByAnotherDelivery("s-stored");

        await service.SaveChangesAsync([Server("s-bad-1"), Server("s-bad-2"), Server("s-1"), Server("s-bad-3"), Server("s-bad-4"), Server("s-stored"), Server("s-bad-5"), Server("s-2")]);

        Assert.Equal(["s-1", "s-stored"], await StoredEventIdsAsync());
        Assert.Contains("6 of 8 event(s) could not be stored, 1 of them", Assert.Single(logger.Entries, x => x.Level == LogLevel.Warning).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADeadlockWithAnotherDelivery_LosesNothing_AndTheBatchIsSavedOnceMoreAsAWhole()
    {
        var logger = new ListLogger<CustomerActivityEventService>();
        var saves = new List<string[]>();
        var service = ServiceOver(logger, eventIds =>
        {
            saves.Add(eventIds);

            if (saves.Count == 1)
            {
                StoreByAnotherDelivery("s-shared");
                throw Deadlock();
            }
        });

        var written = await service.SaveChangesAsync([Server("s-1"), Server("s-shared"), Server("s-2")]);

        Assert.Equal(2, written);
        Assert.Equal([["s-1", "s-2", "s-shared"], ["s-1", "s-2"]], saves);
        Assert.Equal(["s-1", "s-2", "s-shared"], await StoredEventIdsAsync());
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task ABatchThatFailsTwice_IsSavedOneByOne_AndAnEventAlwaysRefusedCostsOnlyItself()
    {
        var logger = new ListLogger<CustomerActivityEventService>();
        var service = ServiceOver(logger, eventIds =>
        {
            if (eventIds.Contains("s-bad"))
            {
                throw Deadlock();
            }
        });

        var written = await service.SaveChangesAsync([Server("s-1"), Server("s-bad"), Server("s-2")]);

        Assert.Equal(2, written);
        Assert.Equal(["s-1", "s-2"], await StoredEventIdsAsync());
        Assert.Contains("1 of 3 event(s)", Assert.Single(logger.Entries, x => x.Level == LogLevel.Warning).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEventAnotherDeliveryStored_IsNoWarning_ThoughItsOwnSaveFailedToo()
    {
        var logger = new ListLogger<CustomerActivityEventService>();
        var service = ServiceOver(logger, eventIds =>
        {
            if (eventIds is ["s-shared"])
            {
                StoreByAnotherDelivery("s-shared");
            }

            if (eventIds.Contains("s-shared"))
            {
                throw Deadlock();
            }
        });

        var written = await service.SaveChangesAsync([Server("s-1"), Server("s-shared")]);

        Assert.Equal(1, written);
        Assert.Equal(["s-1", "s-shared"], await StoredEventIdsAsync());
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task Rows_AreInsertedInTheOrderOfTheirEventIds_SoTwoDeliveriesLockThemAlike()
    {
        var service = ServiceOver(NullLogger<CustomerActivityEventService>.Instance, _ => { });
        var eventIds = Enumerable.Range(0, 20).Select(i => $"s-{i:00}").ToList();

        await service.SaveChangesAsync(eventIds.Select(Server).Reverse().ToList());

        using var repository = _database.RepositoryFactory();
        var inserted = await repository.CustomerActivityEvents.OrderBy(x => x.Sequence).Select(x => x.EventId).ToListAsync();
        Assert.Equal(eventIds, inserted);
    }

    [Fact]
    public async Task Retention_KeepsWhatIsRecentAndWhatAnotherStoreStillKeeps()
    {
        var now = DateTime.UtcNow;
        var longSettings = new CustomerActivityStoreSettings { IsEnabled = true, RetentionDays = 400 };
        _settings.RetentionDays = 30;
        _settingsResolver.Setup(x => x.ResolveAsync("store-2")).ReturnsAsync(longSettings);

        using (var repository = _database.RepositoryFactory())
        {
            repository.Add(Entity("row-old", "e-old", StoreId, now.AddDays(-40)));
            repository.Add(Entity("row-recent", "e-recent", StoreId, now.AddDays(-10)));
            repository.Add(Entity("row-other", "e-other", "store-2", now.AddDays(-40)));
            await repository.UnitOfWork.CommitAsync();
        }

        var retention = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);
        var deleted = await retention.DeleteExpiredAsync(now, CancellationToken.None);
        var left = (await SearchAsync(new CustomerActivityEventSearchCriteria())).Results.Select(x => x.EventId);

        Assert.Equal(1, deleted);
        Assert.Equal(["e-other", "e-recent"], left.Order());
    }

    [Fact]
    public async Task Retention_AStoreThatFails_DoesNotStopTheOthers_AndFailsTheRunNamingIt()
    {
        var now = DateTime.UtcNow;
        _settings.RetentionDays = 30;
        _settingsResolver.Setup(x => x.ResolveAsync("store-broken")).ThrowsAsync(new InvalidOperationException("the store service is down"));

        using (var repository = _database.RepositoryFactory())
        {
            repository.Add(Entity("row-broken", "e-broken", "store-broken", now.AddDays(-40)));
            repository.Add(Entity("row-old", "e-old", StoreId, now.AddDays(-40)));
            await repository.UnitOfWork.CommitAsync();
        }

        var retention = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);
        var failure = await Assert.ThrowsAsync<AggregateException>(() => retention.DeleteExpiredAsync(now, CancellationToken.None));
        var left = (await SearchAsync(new CustomerActivityEventSearchCriteria())).Results.Select(x => x.EventId);

        Assert.Contains("store-broken", failure.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(Assert.Single(failure.InnerExceptions));
        Assert.Equal(["e-broken"], left);
    }

    [Fact]
    public async Task Retention_LongerThanTheCalendarGoesBack_KeepsEverything_AndTheRunSucceeds()
    {
        _settings.RetentionDays = int.MaxValue;

        using (var repository = _database.RepositoryFactory())
        {
            repository.Add(Entity("row-1", "e-ancient", occurredDate: new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
            await repository.UnitOfWork.CommitAsync();
        }

        var retention = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);

        Assert.Equal(0, await retention.DeleteExpiredAsync(_now, CancellationToken.None));
        Assert.Equal(["e-ancient"], (await SearchAsync(new CustomerActivityEventSearchCriteria())).Results.Select(x => x.EventId));
    }

    [Fact]
    public async Task Retention_DeletesInBatchesUntilNoExpiredRowIsLeft()
    {
        var now = DateTime.UtcNow;
        _settings.RetentionDays = 30;

        using (var repository = _database.RepositoryFactory())
        {
            for (var i = 0; i < 5; i++)
            {
                repository.Add(Entity($"row-old-{i}", $"e-old-{i}", StoreId, now.AddDays(-40 - i)));
            }

            repository.Add(Entity("row-recent", "e-recent", StoreId, now.AddDays(-10)));
            await repository.UnitOfWork.CommitAsync();
        }

        var retention = new TwoRowBatchRetention(_database.RepositoryFactory, _settingsResolver.Object);
        var deleted = await retention.DeleteExpiredAsync(now, CancellationToken.None);
        var left = (await SearchAsync(new CustomerActivityEventSearchCriteria())).Results.Select(x => x.EventId);

        Assert.Equal(5, deleted);
        Assert.Equal(["e-recent"], left);
    }

    private Task<CustomerActivityEventSearchResult> SearchAsync(CustomerActivityEventSearchCriteria criteria)
    {
        criteria.Take = 50;

        return _searchService.SearchAsync(criteria);
    }

    private async Task<IEnumerable<string>> StoredEventIdsAsync()
    {
        return (await SearchAsync(new CustomerActivityEventSearchCriteria())).Results.Select(x => x.EventId).Order();
    }

    private CustomerActivityEventService ServiceOver(ILogger<CustomerActivityEventService> logger, Action<string[]> onSaving)
    {
        return new CustomerActivityEventService(
            () => new CustomerActivityRepository(_database.CreateContext(new SavingInterceptor(onSaving))),
            _settingsResolver.Object,
            TestUsers.None,
            TestUsers.NoMembers,
            [],
            TestOptions.Default,
            logger);
    }

    private void StoreByAnotherDelivery(string eventId)
    {
        var entity = Entity($"row-{eventId}", eventId);
        entity.Source = ModuleConstants.Sources.Server;

        using var dbContext = _database.CreateContext();
        dbContext.Add(entity);
        dbContext.SaveChanges();
    }

    // As EF Core reports it: without a retrying strategy a transient failure is wrapped.
    private static InvalidOperationException Deadlock()
    {
        return new InvalidOperationException("An exception has been raised that is likely due to a transient failure.", new DbUpdateException("deadlocked"));
    }

    private static CustomerActivityEventEntity Entity(string id, string eventId, string storeId = StoreId, DateTime? occurredDate = null)
    {
        return new CustomerActivityEventEntity
        {
            Id = id,
            EventId = eventId,
            Source = ModuleConstants.Sources.Browser,
            Name = ModuleConstants.EventNames.Search,
            StoreId = storeId,
            OccurredDate = occurredDate ?? _now,
            ReceivedDate = occurredDate ?? _now,
        };
    }

    private static CustomerActivityEvent Build(string eventId, string name = ModuleConstants.EventNames.Search, string userId = "user-1", DateTime? occurredDate = null)
    {
        return new CustomerActivityEvent
        {
            EventId = eventId,
            Source = ModuleConstants.Sources.Browser,
            Name = name,
            OccurredDate = occurredDate ?? DateTime.UtcNow,
            StoreId = StoreId,
            UserId = userId,
        };
    }

    private static CustomerActivityEvent Server(string eventId)
    {
        var result = Build(eventId, "quote_requested");
        result.Source = ModuleConstants.Sources.Server;

        return result;
    }

    private sealed class UnreadableValue
    {
        public string Text => throw new InvalidOperationException("not readable");
    }

    private sealed class TwoRowBatchRetention(Func<ICustomerActivityRepository> repositoryFactory, ICustomerActivityStoreSettingsResolver settingsResolver)
        : CustomerActivityEventService(repositoryFactory, settingsResolver, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance)
    {
        protected override int DeleteBatchSize => 2;
    }

    /// <summary>Runs between the service's check of what is stored and the insert, where another delivery gets in.</summary>
    private sealed class SavingInterceptor(Action<string[]> onSaving) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            onSaving(eventData.Context.ChangeTracker.Entries<CustomerActivityEventEntity>().Select(x => x.Entity.EventId).Order().ToArray());

            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Stands for a database that refuses particular rows, as PostgreSQL does for a value it cannot hold.</summary>
    private sealed class RefusingService(Func<ICustomerActivityRepository> repositoryFactory, ICustomerActivityStoreSettingsResolver settingsResolver, ILogger<CustomerActivityEventService> logger, params string[] refusedEventIds)
        : CustomerActivityEventService(repositoryFactory, settingsResolver, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, logger)
    {
        protected override Task<int> SaveNewAsync(IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken cancellationToken)
        {
            return events.Any(x => refusedEventIds.Contains(x.EventId))
                ? throw new DbUpdateException("refused")
                : base.SaveNewAsync(events, cancellationToken);
        }
    }
}
