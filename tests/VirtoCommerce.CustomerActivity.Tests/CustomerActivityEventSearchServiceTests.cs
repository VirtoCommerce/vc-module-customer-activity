using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Models;
using VirtoCommerce.CustomerActivity.Data.Repositories;
using VirtoCommerce.CustomerActivity.Data.Services;
using VirtoCommerce.Platform.Core.Common;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

[Trait("Category", "Unit")]
public sealed class CustomerActivityEventSearchServiceTests : IDisposable
{
    private const string StoreId = "store-1";

    private readonly SqliteCustomerActivityDatabase _database = new SqliteCustomerActivityDatabase();
    private readonly CustomerActivityStoreSettings _settings = new CustomerActivityStoreSettings { IsEnabled = true };
    private readonly Mock<ICustomerActivityStoreSettingsResolver> _settingsResolver = new Mock<ICustomerActivityStoreSettingsResolver>();
    private readonly CustomerActivityEventService _service;
    private readonly CustomerActivityEventSearchService _searchService;

    public CustomerActivityEventSearchServiceTests()
    {
        _settingsResolver.Setup(x => x.ResolveAsync(It.IsAny<string>())).ReturnsAsync(_settings);
        _service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);
        _searchService = new CustomerActivityEventSearchService(_database.RepositoryFactory);
    }

    public void Dispose()
    {
        _database.Dispose();
    }

    [Fact]
    public async Task Search_FiltersByOrganizationNameSessionKindAndExcludedUsers()
    {
        var onBehalf = Build("e-3", organizationId: "org-1");
        onBehalf.OperatorUserId = "rep-1";

        await _service.SaveChangesAsync(
        [
            Build("e-1", organizationId: "org-1"),
            Build("e-2", organizationId: "org-2"),
            onBehalf,
            Build("e-4", ModuleConstants.EventNames.ViewItem, organizationId: "org-1"),
            Build("e-5", organizationId: "org-1", userId: "rep-1"),
        ]);

        var result = await _searchService.SearchAsync(new CustomerActivityEventSearchCriteria
        {
            StoreId = StoreId,
            OrganizationIds = ["org-1"],
            Names = [ModuleConstants.EventNames.Search],
            SessionKinds = [ModuleConstants.SessionKinds.Self],
            ExcludedUserIds = ["rep-1"],
            Take = 20,
        });

        Assert.Equal("e-1", Assert.Single(result.Results).EventId);
        Assert.Equal(1, result.TotalCount);
    }

    [Fact]
    public async Task Search_ReturnsNewestFirstAndPages()
    {
        var now = DateTime.UtcNow;

        await _service.SaveChangesAsync(
        [
            Build("e-old", occurredDate: now.AddMinutes(-30)),
            Build("e-new", occurredDate: now.AddMinutes(-1)),
            Build("e-mid", occurredDate: now.AddMinutes(-10)),
        ]);

        var firstPage = await _searchService.SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Take = 2 });
        var secondPage = await _searchService.SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Skip = 2, Take = 2 });
        var countOnly = await _searchService.SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Take = 0 });

        Assert.Equal(new[] { "e-new", "e-mid" }, firstPage.Results.Select(x => x.EventId));
        Assert.Equal(new[] { "e-old" }, secondPage.Results.Select(x => x.EventId));
        Assert.Equal(3, countOnly.TotalCount);
        Assert.Empty(countOnly.Results);
    }

    [Fact]
    public async Task Search_SortsByTheCriteriasSort_AndSelectsByObjectIds()
    {
        var now = DateTime.UtcNow;

        await _service.SaveChangesAsync(
        [
            Build("e-1", ModuleConstants.EventNames.ViewItem, occurredDate: now.AddMinutes(-30)),
            Build("e-2", occurredDate: now.AddMinutes(-20)),
            Build("e-3", ModuleConstants.EventNames.ViewItem, occurredDate: now.AddMinutes(-10)),
        ]);

        var sorted = (await _searchService.SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Sort = "name:desc;occurredDate" })).Results;
        var selected = await _searchService.SearchAsync(new CustomerActivityEventSearchCriteria { ObjectIds = [sorted[1].Id] });

        Assert.Equal(["e-1", "e-3", "e-2"], sorted.Select(x => x.EventId));
        Assert.Equal("e-3", Assert.Single(selected.Results).EventId);
    }

    [Fact]
    public async Task Search_ByAKeyword_FindsAPartOfTheSubject_AndTakesAWildcardAsText()
    {
        await _service.SaveChangesAsync(
        [
            Search("e-1", "hex bolt m8", 1, DateTime.UtcNow),
            Search("e-2", "toner", 1, DateTime.UtcNow),
            Search("e-3", "100% cotton", 1, DateTime.UtcNow),
            Build("e-none", ModuleConstants.EventNames.AddToCart),
        ]);

        var byPart = await SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Keyword = "bolt" });
        var byPercent = await SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Keyword = "%" });
        var summaries = await _searchService.GetSubjectSummariesAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Keyword = "one" });

        Assert.Equal("e-1", Assert.Single(byPart.Results).EventId);
        Assert.Equal("e-3", Assert.Single(byPercent.Results).EventId);
        Assert.Equal("toner", Assert.Single(summaries).Subject);
    }

    [Theory]
    [InlineData("noSuchColumn", "e-3", "e-2", "e-1")]
    [InlineData("noSuchColumn;name:desc", "e-2", "e-1", "e-3")]
    [InlineData("name:desc;noSuchColumn;occurredDate", "e-2", "e-1", "e-3")]
    public async Task Search_LeavesOutASortColumnTheTableDoesNotHave_AndKeepsTheDefaultWhenNoneIsLeft(string sort, params string[] expected)
    {
        var now = DateTime.UtcNow;
        await _service.SaveChangesAsync(
        [
            Build("e-1", "quote_a", occurredDate: now.AddMinutes(-30)),
            Build("e-2", "quote_b", occurredDate: now.AddMinutes(-20)),
            Build("e-3", ModuleConstants.EventNames.AddToCart, occurredDate: now.AddMinutes(-10)),
        ]);

        var sorted = await SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Sort = sort });

        Assert.Equal(expected, sorted.Results.Select(x => x.EventId));
    }

    [Fact]
    public async Task SubjectSummaries_WithAnUnknownSortColumn_KeepTheMostFrequentFirst()
    {
        var now = DateTime.UtcNow;
        await _service.SaveChangesAsync([Search("e-1", "bolt", 1, now), Search("e-2", "toner", 1, now), Search("e-3", "toner", 1, now)]);

        // A column of the table, and none of a group.
        var summaries = await _searchService.GetSubjectSummariesAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Sort = "occurredDate" });

        Assert.Equal(["toner", "bolt"], summaries.Select(x => x.Subject));
    }

    [Fact]
    public async Task SubjectSummaries_CountAndDateSortsAgreeWithTheEvents()
    {
        var now = DateTime.UtcNow;

        await _service.SaveChangesAsync(
        [
            Search("e-1", "bolt", 12, now.AddMinutes(-50)),
            Search("e-2", "Bolt", 12, now.AddMinutes(-40)),
            Search("e-3", "toner", 0, now.AddMinutes(-5)),
            Search("e-4", "bolt", 12, now.AddMinutes(-30)),
        ]);

        var criteria = new CustomerActivityEventSearchCriteria { StoreId = StoreId, Names = [ModuleConstants.EventNames.Search] };
        var byCount = await _searchService.GetSubjectSummariesAsync(criteria);
        var byDate = await _searchService.GetSubjectSummariesAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Sort = "lastOccurredDate:desc", Take = 1 });
        var secondByCount = await _searchService.GetSubjectSummariesAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Skip = 1, Take = 1 });
        var none = await _searchService.GetSubjectSummariesAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Take = 0 });

        Assert.Equal(new[] { "bolt", "toner" }, byCount.Select(x => x.Subject));
        Assert.Equal(3, byCount[0].Count);
        Assert.Equal(0m, byCount[1].MinValue);
        Assert.Equal("toner", Assert.Single(byDate).Subject);
        Assert.Equal("toner", Assert.Single(secondByCount).Subject);
        Assert.Empty(none);
    }

    [Fact]
    public async Task NameCounts_CountEachEventName()
    {
        await _service.SaveChangesAsync(
        [
            Build("e-1", ModuleConstants.EventNames.Search),
            Build("e-2", ModuleConstants.EventNames.Search),
            Build("e-3", ModuleConstants.EventNames.ViewItem),
        ]);

        var counts = await _searchService.GetNameCountsAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId });

        Assert.Equal(2, counts.Single(x => x.Name == ModuleConstants.EventNames.Search).Count);
        Assert.Equal(1, counts.Single(x => x.Name == ModuleConstants.EventNames.ViewItem).Count);
    }

    [Fact]
    public async Task Search_AppliesEveryFilterItIsGiven()
    {
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);
        var now = DateTime.UtcNow;

        var match = Build("e-match", occurredDate: now.AddMinutes(-30));
        match.Subject = "bolt";
        var otherStore = Build("e-store", occurredDate: now.AddMinutes(-30));
        otherStore.StoreId = "store-2";
        otherStore.Subject = "bolt";
        var otherUser = Build("e-user", userId: "user-2", occurredDate: now.AddMinutes(-30));
        otherUser.Subject = "bolt";
        var server = Build("e-server", occurredDate: now.AddMinutes(-30));
        server.Source = ModuleConstants.Sources.Server;
        server.Subject = "bolt";
        var otherSubject = Build("e-subject", occurredDate: now.AddMinutes(-30));
        otherSubject.Subject = "nut";
        var tooOld = Build("e-old", occurredDate: now.AddMinutes(-90));
        tooOld.Subject = "bolt";
        var tooNew = Build("e-new", occurredDate: now.AddMinutes(-1));
        tooNew.Subject = "bolt";
        var noSubject = Build("e-none", ModuleConstants.EventNames.AddToCart, occurredDate: now.AddMinutes(-30));

        await service.SaveChangesAsync([match, otherStore, otherUser, server, otherSubject, tooOld, tooNew, noSubject]);

        var criteria = new CustomerActivityEventSearchCriteria
        {
            StoreId = StoreId,
            UserIds = ["user-1"],
            Source = ModuleConstants.Sources.Browser,
            Subject = "bolt",
            // No kind, as a date that came through JSON without a zone has: read as UTC, like the stored values.
            StartDate = DateTime.SpecifyKind(now.AddMinutes(-60), DateTimeKind.Unspecified),
            EndDate = DateTime.SpecifyKind(now.AddMinutes(-10), DateTimeKind.Unspecified),
        };
        var withSubjectOnly = new CustomerActivityEventSearchCriteria { StoreId = StoreId, UserIds = ["user-1"], Source = ModuleConstants.Sources.Browser, WithSubjectOnly = true };

        Assert.Equal("e-match", Assert.Single((await SearchAsync(criteria)).Results).EventId);
        Assert.DoesNotContain("e-none", (await SearchAsync(withSubjectOnly)).Results.Select(x => x.EventId));
    }

    [Fact]
    public async Task ExcludedUsers_DoNotHideAnonymousRows()
    {
        _settings.CollectAnonymous = true;
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);

        await service.SaveChangesAsync([Build("e-anonymous", userId: null), Build("e-rep", userId: "rep-1")]);
        var result = await SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, ExcludedUserIds = ["rep-1"] });

        Assert.Equal("e-anonymous", Assert.Single(result.Results).EventId);
    }

    [Fact]
    public async Task Cursor_ReadsEveryEventOnce_AcrossBatchesAndRedeliveries_InTheOrderTheyWereStored()
    {
        var now = DateTime.UtcNow;

        await _service.SaveChangesAsync([Build("e-1", now.AddMinutes(-30)), Build("e-2", now.AddMinutes(-1))]);
        await _service.SaveChangesAsync([Build("e-3", now.AddMinutes(-40))]);
        await _service.SaveChangesAsync([Build("e-1", now.AddMinutes(-30)), Build("e-4", now), Build("e-5", now.AddMinutes(-50))]);
        await _service.SaveChangesAsync([Build("e-6", now.AddMinutes(-60))]);

        var read = await ReadAllAsync(new SettledReader(_database.RepositoryFactory), pageSize: 2);

        Assert.Equal(["e-1", "e-2", "e-3", "e-4", "e-5", "e-6"], read.Select(x => x.EventId).Order());
        Assert.Equal(read.Select(x => x.Sequence).Order(), read.Select(x => x.Sequence));
        Assert.Equal(["e-1", "e-2"], read.Take(2).Select(x => x.EventId).Order());
        Assert.Equal("e-3", read[2].EventId);
        Assert.Equal("e-6", read[^1].EventId);
    }

    [Fact]
    public async Task Cursor_EndsAPageAtTheFirstEventTheDatabaseReceivedLessThanFiveMinutesAgo_ThoughLaterOnesAreOlder()
    {
        var now = DateTime.UtcNow;
        await WriteEachAsync("e-1", "e-2", "e-3");

        await SetReceivedDateAsync(new Dictionary<string, DateTime> { ["e-1"] = now.AddMinutes(-6), ["e-2"] = now.AddMinutes(-4), ["e-3"] = now.AddMinutes(-10) });
        var whileRecent = await _searchService.GetEventsAfterAsync(0, 10);
        await SetReceivedDateAsync(new Dictionary<string, DateTime> { ["e-1"] = now.AddMinutes(-6), ["e-2"] = now.AddMinutes(-5.5), ["e-3"] = now.AddMinutes(-10) });
        var once = await _searchService.GetEventsAfterAsync(0, 10);

        Assert.Equal("e-1", Assert.Single(whileRecent).EventId);
        Assert.Equal(["e-1", "e-2", "e-3"], once.Select(x => x.EventId));
    }

    [Fact]
    public async Task Cursor_OrdersBySequence_NotByWhatTheDatabaseHappensToReadFirst()
    {
        await WriteEachAsync("e-1", "e-2", "e-3");

        // Without the index SQLite reads in rowid order, so only the query's own ORDER BY gives sequence order.
        using (var repository = _database.RepositoryFactory())
        {
            var dbContext = ((CustomerActivityRepository)repository).DbContext;
            await dbContext.Database.ExecuteSqlRawAsync("DROP INDEX IX_CustomerActivityEvent_Sequence", TestContext.Current.CancellationToken);
            await dbContext.Database.ExecuteSqlRawAsync("UPDATE CustomerActivityEvent SET Sequence = 100 - Sequence", TestContext.Current.CancellationToken);
        }

        var read = await new SettledReader(_database.RepositoryFactory).GetEventsAfterAsync(0, 10);

        Assert.Equal(["e-3", "e-2", "e-1"], read.Select(x => x.EventId));
    }

    [Fact]
    public async Task Cursor_ReadsAtMostItsLimit_HoweverManyAreAskedFor()
    {
        var reader = new SettledReader(_database.RepositoryFactory, maxEventsPerRead: 2);
        await WriteEachAsync("e-1", "e-2", "e-3");

        Assert.Equal(2, (await reader.GetEventsAfterAsync(0, int.MaxValue)).Count);
        Assert.Empty(await reader.GetEventsAfterAsync(0, 0));
        Assert.Empty(await reader.GetEventsAfterAsync(0, -1));
    }

    [Fact]
    public async Task ReceivedDate_IsTheDatabasesTimeOfTheInsert_WhateverTheInstanceSends()
    {
        var before = DateTime.UtcNow;

        using (var repository = _database.RepositoryFactory())
        {
            repository.Add(new CustomerActivityEventEntity().FromModel(Build("e-1", before, receivedDate: new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)), new PrimaryKeyResolvingMap()));
            await repository.UnitOfWork.CommitAsync();
        }

        var stored = Assert.Single(await new SettledReader(_database.RepositoryFactory).GetEventsAfterAsync(0, 10));

        Assert.InRange(stored.ReceivedDate, before.AddSeconds(-1), DateTime.UtcNow.AddSeconds(1));
    }

    [Fact]
    public async Task ReceivedDate_OfEventsStoredOneByOneAfterAFailedBatch_IsTheTimeOfTheirOwnInsert()
    {
        var service = new SlowlyRefusingService(_database.RepositoryFactory, _settingsResolver.Object, TimeSpan.FromMilliseconds(400));
        var before = DateTime.UtcNow;

        await service.SaveChangesAsync([Build("e-1", before), Build("e-2", before)]);

        var stored = await new SettledReader(_database.RepositoryFactory).GetEventsAfterAsync(0, 10);
        Assert.Equal(2, stored.Count);
        Assert.All(stored, x => Assert.True(x.ReceivedDate >= before.AddMilliseconds(350), $"{x.EventId} received at {x.ReceivedDate:O}, the batch started at {before:O}"));
    }

    private async Task WriteEachAsync(params string[] eventIds)
    {
        foreach (var eventId in eventIds)
        {
            await _service.SaveChangesAsync([Build(eventId, DateTime.UtcNow)]);
        }
    }

    private async Task SetReceivedDateAsync(IDictionary<string, DateTime> receivedDate)
    {
        using var repository = _database.RepositoryFactory();

        foreach (var entity in await repository.CustomerActivityEvents.ToListAsync(TestContext.Current.CancellationToken))
        {
            entity.ReceivedDate = receivedDate[entity.EventId];
        }

        await repository.UnitOfWork.CommitAsync();
    }

    private static async Task<List<CustomerActivityEvent>> ReadAllAsync(ICustomerActivityEventSearchService reader, int pageSize)
    {
        var result = new List<CustomerActivityEvent>();
        var sequence = 0L;
        IList<CustomerActivityEvent> page;

        while ((page = await reader.GetEventsAfterAsync(sequence, pageSize)).Count > 0)
        {
            result.AddRange(page);
            sequence = page[^1].Sequence;
        }

        return result;
    }

    private Task<CustomerActivityEventSearchResult> SearchAsync(CustomerActivityEventSearchCriteria criteria)
    {
        criteria.Take = 50;

        return _searchService.SearchAsync(criteria);
    }

    private static CustomerActivityEvent Search(string eventId, string term, int itemsCount, DateTime occurredDate)
    {
        var result = Build(eventId, ModuleConstants.EventNames.Search, occurredDate: occurredDate);
        result.Properties["search_term"] = term;
        result.Properties["items_count"] = itemsCount;

        return result;
    }

    private static CustomerActivityEvent Build(
        string eventId,
        string name = ModuleConstants.EventNames.Search,
        string organizationId = null,
        string userId = "user-1",
        DateTime? occurredDate = null)
    {
        return new CustomerActivityEvent
        {
            EventId = eventId,
            Source = ModuleConstants.Sources.Browser,
            Name = name,
            OccurredDate = occurredDate ?? DateTime.UtcNow,
            StoreId = StoreId,
            UserId = userId,
            OrganizationId = organizationId,
        };
    }

    private static CustomerActivityEvent Build(string eventId, DateTime occurredDate, DateTime? receivedDate = null)
    {
        return new CustomerActivityEvent
        {
            Id = Guid.NewGuid().ToString("N"),
            EventId = eventId,
            Source = ModuleConstants.Sources.Browser,
            Name = ModuleConstants.EventNames.Search,
            OccurredDate = occurredDate,
            ReceivedDate = receivedDate ?? default,
            StoreId = StoreId,
            UserId = "user-1",
        };
    }

    /// <summary>Takes a row as settled the moment it is stored.</summary>
    private sealed class SettledReader(Func<ICustomerActivityRepository> repositoryFactory, int maxEventsPerRead = 1000)
        : CustomerActivityEventSearchService(repositoryFactory)
    {
        protected override TimeSpan CursorSettleDelay => TimeSpan.FromSeconds(-1);

        protected override int MaxEventsPerRead => maxEventsPerRead;
    }

    /// <summary>A batch waits, as behind a lock, and is refused; the events are then stored one by one.</summary>
    private sealed class SlowlyRefusingService(Func<ICustomerActivityRepository> repositoryFactory, ICustomerActivityStoreSettingsResolver settingsResolver, TimeSpan wait)
        : CustomerActivityEventService(repositoryFactory, settingsResolver, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance)
    {
        protected override async Task<int> SaveNewAsync(IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken cancellationToken)
        {
            if (events.Count == 1)
            {
                return await base.SaveNewAsync(events, cancellationToken);
            }

            await Task.Delay(wait);

            throw new DbUpdateException("Refused");
        }
    }
}
