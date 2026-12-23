using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Services;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

[Trait("Category", "Unit")]
public sealed class CustomerActivityEventServiceTests : IDisposable
{
    private const string StoreId = "store-1";

    private readonly SqliteCustomerActivityDatabase _database = new SqliteCustomerActivityDatabase();
    private readonly CustomerActivityStoreSettings _settings = new CustomerActivityStoreSettings { IsEnabled = true };
    private readonly CustomerActivityEventService _service;
    private readonly CustomerActivityEventSearchService _searchService;

    public CustomerActivityEventServiceTests()
    {
        var settingsResolver = new Mock<ICustomerActivityStoreSettingsResolver>();
        settingsResolver.Setup(x => x.ResolveAsync(StoreId)).ReturnsAsync(_settings);
        settingsResolver.Setup(x => x.ResolveAsync(It.Is<string>(id => id != StoreId))).ReturnsAsync(new CustomerActivityStoreSettings());

        _service = new CustomerActivityEventService(_database.RepositoryFactory, settingsResolver.Object, TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);
        _searchService = new CustomerActivityEventSearchService(_database.RepositoryFactory);
    }

    public void Dispose()
    {
        _database.Dispose();
    }

    [Fact]
    public async Task Write_StoresTheEventWithItsIdentityAndBody()
    {
        var search = Build("e-1", ModuleConstants.EventNames.Search, organizationId: "org-1");
        search.Properties["search_term"] = "Bolt";
        search.Context["path"] = "/search";

        var written = await _service.SaveChangesAsync([search]);
        var stored = Assert.Single((await SearchAsync()).Results);

        Assert.Equal(1, written);
        Assert.Equal("e-1", stored.EventId);
        Assert.Equal("user-1", stored.UserId);
        Assert.Equal("org-1", stored.OrganizationId);
        Assert.Equal(ModuleConstants.SessionKinds.Self, stored.SessionKind);
        Assert.Equal("bolt", stored.Subject);
        Assert.Equal("Bolt", stored.Properties["search_term"]);
        Assert.Equal("/search", stored.Context["path"]);
    }

    [Fact]
    public async Task Write_ARepeatedBatch_AddsNothing()
    {
        var first = await _service.SaveChangesAsync([Build("e-1"), Build("e-2")]);
        var repeated = await _service.SaveChangesAsync([Build("e-1"), Build("e-2"), Build("e-3")]);

        Assert.Equal(2, first);
        Assert.Equal(1, repeated);
        Assert.Equal(3, (await SearchAsync()).TotalCount);
    }

    [Fact]
    public async Task Write_TheSameEventTwiceInOneBatch_IsStoredOnce()
    {
        var written = await _service.SaveChangesAsync([Build("e-1"), Build("e-1")]);

        Assert.Equal(1, written);
    }

    [Fact]
    public async Task Write_TheSameEventIdFromAnotherSource_IsAnotherEvent()
    {
        var server = Build("e-1");
        server.Source = ModuleConstants.Sources.Server;

        var written = await _service.SaveChangesAsync([Build("e-1"), server]);

        Assert.Equal(2, written);
    }

    [Fact]
    public async Task Write_ForAStoreThatDoesNotCollect_StoresNothing()
    {
        var other = Build("e-1");
        other.StoreId = "store-2";

        var written = await _service.SaveChangesAsync([other]);

        Assert.Equal(0, written);
    }

    [Fact]
    public async Task Write_AnonymousEvent_IsStoredOnlyWhenTheStoreCollectsAnonymous()
    {
        var dropped = await _service.SaveChangesAsync([Build("e-1", userId: null)]);

        _settings.CollectAnonymous = true;
        var kept = await _service.SaveChangesAsync([Build("e-2", userId: null)]);
        var stored = Assert.Single((await SearchAsync()).Results);

        Assert.Equal(0, dropped);
        Assert.Equal(1, kept);
        Assert.Equal(ModuleConstants.SessionKinds.Anonymous, stored.SessionKind);
    }

    [Fact]
    public async Task Write_KeepsOnlyAllowedEventsWhenTheStoreNamesThem()
    {
        _settings.AllowedEvents = new HashSet<string> { ModuleConstants.EventNames.Search };

        var written = await _service.SaveChangesAsync([Build("e-1", ModuleConstants.EventNames.Search), Build("e-2", ModuleConstants.EventNames.ViewItem)]);

        Assert.Equal(1, written);
    }

    [Fact]
    public async Task Write_DropsMalformedEventsAndKeepsTheRest()
    {
        var written = await _service.SaveChangesAsync([Build("e-1"), Build("e-2", "Not A Name"), Build(null)]);

        Assert.Equal(1, written);
    }

    [Fact]
    public async Task Retention_DeletesOnlyEventsOlderThanTheStoreKeeps()
    {
        var now = DateTime.UtcNow;
        _settings.RetentionDays = 30;

        await _service.SaveChangesAsync([Build("e-recent", occurredDate: now.AddHours(-2)), Build("e-other", occurredDate: now.AddHours(-3))]);

        var retention = new CustomerActivityEventService(_database.RepositoryFactory, SettingsResolverFor(_settings), TestUsers.None, TestUsers.NoMembers, [], TestOptions.Default, NullLogger<CustomerActivityEventService>.Instance);
        var deletedToday = await retention.DeleteExpiredAsync(now, CancellationToken.None);
        var deletedLater = await retention.DeleteExpiredAsync(now.AddDays(31), CancellationToken.None);

        Assert.Equal(0, deletedToday);
        Assert.Equal(2, deletedLater);
        Assert.Equal(0, (await SearchAsync()).TotalCount);
    }

    private static ICustomerActivityStoreSettingsResolver SettingsResolverFor(CustomerActivityStoreSettings settings)
    {
        var resolver = new Mock<ICustomerActivityStoreSettingsResolver>();
        resolver.Setup(x => x.ResolveAsync(It.IsAny<string>())).ReturnsAsync(settings);

        return resolver.Object;
    }

    private Task<CustomerActivityEventSearchResult> SearchAsync()
    {
        return _searchService.SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, Take = 50 });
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
}
