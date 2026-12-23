using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json.Linq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Services;
using VirtoCommerce.CustomerActivity.Xapi.Commands;
using VirtoCommerce.CustomerActivity.Xapi.Models;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Security.SignInLog;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

/// <summary>What the store keeps of an order save, and whose events it leaves out or marks as internal.</summary>
[Trait("Category", "Unit")]
public sealed class EventAcceptanceTests : IDisposable
{
    private const string StoreId = "store-1";
    private static readonly DateTime _created = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly SqliteCustomerActivityDatabase _database = new SqliteCustomerActivityDatabase();
    private readonly CustomerActivityStoreSettings _settings = new CustomerActivityStoreSettings { IsEnabled = true };
    private readonly Mock<ICustomerActivityStoreSettingsResolver> _settingsResolver = new Mock<ICustomerActivityStoreSettingsResolver>();
    private readonly OrderEventMapper _orderMapper = new OrderEventMapper();
    private readonly UserEventMapper _userMapper = new UserEventMapper();
    private readonly TestUsers _users = new TestUsers()
        .Add("user-1", "jane@customer.example", memberId: "contact-1")
        .Add("user-2", "joe@customer.example")
        .Add("staff-1", "ann@staff.example")
        .Add("staff-2", "bob@mail.staff.example")
        .Add("qa-1", "qa-1", userName: "qa@test.example")
        .Add("buyer-1", "max@customer.example", memberId: "contact-buyer")
        .Add("twin-1", "kim@customer.example", memberId: "contact-twins")
        .Add("twin-2", "kim.b@customer.example", memberId: "contact-twins")
        .Add("staff-3", "carl@staff.example", memberId: "contact-staff")
        .Add("mixed-customer", "lee@customer.example", memberId: "contact-mixed")
        .Add("mixed-staff", "lee@staff.example", memberId: "contact-mixed")
        .AddContact("contact-1")
        .AddContact("contact-buyer")
        .AddContact("contact-twins")
        .AddContact("contact-staff")
        .AddContact("contact-lonely")
        .AddContact("contact-mixed")
        .AddOrganization("org-customer");
    private readonly ListLogger<CustomerActivityEventService> _logger = new ListLogger<CustomerActivityEventService>();
    private readonly CustomerActivityEventService _service;
    private readonly CustomerActivityEventSearchService _searchService;

    public EventAcceptanceTests()
    {
        _settingsResolver.Setup(x => x.ResolveAsync(It.IsAny<string>())).ReturnsAsync(_settings);
        _service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, _users.Factory, _users.Members, [], TestOptions.Default, _logger);
        _searchService = new CustomerActivityEventSearchService(_database.RepositoryFactory);
    }

    public void Dispose()
    {
        _database.Dispose();
    }

    [Fact]
    public async Task AnOrderSaveHandledTwice_AndALaterSaveThatChangesNothingCounted_StoreEachFactOnce()
    {
        var placed = Order(payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.Paid, Sum = 100m }]);
        var edited = Order(payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.Paid, Sum = 100m }]);
        edited.Comment = "Leave at the door";

        await WriteAsync(Added(placed));
        await WriteAsync(Added(placed));
        await WriteAsync(Modified(edited, placed, _created.AddMinutes(1)));

        Assert.Equal(
            [ModuleConstants.EventNames.OrderCreated, ModuleConstants.EventNames.OrderPaid, ModuleConstants.EventNames.PaymentPaid],
            (await SearchAsync()).Select(x => x.Name).Order());
    }

    [Fact]
    public async Task AnOrderOfTwoThousandLines_StoresEveryOrderEvent_ListingTheFirstLinesAndCountingThemAll()
    {
        var lines = Enumerable.Range(0, 2_000)
            .Select(i => new LineItem { ProductId = i.ToString("D128"), Sku = i.ToString("D128"), Quantity = 1 })
            .ToList();
        CustomerOrder Large(string status = "New", bool isPrototype = false)
        {
            var order = Order(status: status, payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.Paid, Sum = 100m }]);
            order.Items = lines;
            order.IsCancelled = true;
            order.IsPrototype = isPrototype;

            return order;
        }

        var queue = new CustomerActivityEventQueue(_service, NullLogger<CustomerActivityEventQueue>.Instance);
        var saves = new[]
        {
            Added(Large()),
            Modified(Large(status: "Processing"), Large(), _created.AddMinutes(1)),
            Modified(Large(status: "Processing", isPrototype: true), Large(status: "Processing"), _created.AddMinutes(2)),
            Modified(Large(status: "Processing"), Large(status: "Processing", isPrototype: true), _created.AddMinutes(3)),
        };

        foreach (var save in saves)
        {
            queue.Enqueue(_orderMapper.Map(save, null).ToArray());
            await queue.WriteQueuedAsync();
        }

        var stored = await SearchAsync();
        var created = Assert.Single(stored, x => x.Name == ModuleConstants.EventNames.OrderCreated);

        Assert.Equal(
            [
                ModuleConstants.EventNames.OrderCancelled, ModuleConstants.EventNames.OrderCreated, ModuleConstants.EventNames.OrderPaid,
                ModuleConstants.EventNames.OrderRestored, ModuleConstants.EventNames.OrderStatusChanged, ModuleConstants.EventNames.OrderWithdrawn,
                ModuleConstants.EventNames.PaymentPaid,
            ],
            stored.Select(x => x.Name).Order());
        Assert.Equal(2_000L, created.Properties[ModuleConstants.PropertyNames.ItemsCount]);
        Assert.Equal(true, created.Properties[ModuleConstants.PropertyNames.ItemsTruncated]);
        Assert.Equal(50, ((JArray)created.Properties[ModuleConstants.PropertyNames.ItemIds]).Count);
        Assert.Equal(50, ((JArray)created.Properties[ModuleConstants.PropertyNames.ItemSkus]).Count);
        Assert.DoesNotContain(_logger.Entries, x => x.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TwoChangesToTheSameStatusAtDifferentTimes_AreBothKept_AndARepeatedSaveIsNot()
    {
        var process = Modified(Order(status: "Processing"), Order(status: "New"), _created.AddMinutes(5));
        var reopen = Modified(Order(status: "New"), Order(status: "Processing"), _created.AddMinutes(10));
        var processAgain = Modified(Order(status: "Processing"), Order(status: "New"), _created.AddMinutes(20));

        await WriteAsync(process);
        await WriteAsync(process);
        await WriteAsync(reopen);
        await WriteAsync(processAgain);

        var changes = await SearchAsync(ModuleConstants.EventNames.OrderStatusChanged);

        Assert.Equal(3, changes.Count);
        Assert.Equal(2, changes.Count(x => (string)x.Properties[ModuleConstants.PropertyNames.Status] == "Processing"));
    }

    [Fact]
    public async Task WithdrawalsAndReturns_AreAllKept_SoWhetherAnOrderCountsFollowsFromItsEvents()
    {
        var prototype = Order();
        prototype.IsPrototype = true;
        var withdraw = Modified(prototype, Order(), _created.AddHours(1));
        var restore = Modified(Order(), prototype, _created.AddHours(2));

        await WriteAsync(Added(Order()));
        await WriteAsync(withdraw);
        await WriteAsync(withdraw);
        Assert.False(CountsNow(await SearchAsync()));

        await WriteAsync(restore);
        await WriteAsync(restore);
        Assert.True(CountsNow(await SearchAsync()));

        await WriteAsync(Modified(prototype, Order(), _created.AddHours(3)));
        var stored = await SearchAsync();

        Assert.False(CountsNow(stored));
        Assert.Equal(
            [ModuleConstants.EventNames.OrderCreated, ModuleConstants.EventNames.OrderRestored, ModuleConstants.EventNames.OrderWithdrawn, ModuleConstants.EventNames.OrderWithdrawn],
            stored.Select(x => x.Name).Order());
    }

    [Fact]
    public async Task AnOrderSavedInTheBackOffice_KeepsTheKindOfItsCustomer_AndNamesTheSaverAsActor()
    {
        var guestOrder = Order("o-guest", customerId: "guest-1");
        guestOrder.IsAnonymous = true;
        var editedGuestOrder = Order("o-guest", status: "Processing", customerId: "guest-1");
        editedGuestOrder.IsAnonymous = true;
        var admin = TestPrincipals.SignedIn("admin-1");

        await _service.SaveChangesAsync(_orderMapper.Map(Modified(editedGuestOrder, guestOrder, _created.AddMinutes(1)), admin).ToArray());
        await _service.SaveChangesAsync(_orderMapper.Map(Modified(Order(status: "Processing"), Order(), _created.AddMinutes(1)), admin).ToArray());
        var stored = (await SearchAsync()).ToDictionary(x => x.Subject);

        Assert.Equal(ModuleConstants.SessionKinds.Anonymous, stored["o-guest"].SessionKind);
        Assert.Equal(ModuleConstants.SessionKinds.Self, stored["o-1"].SessionKind);
        Assert.All(stored.Values, x => Assert.Null(x.OperatorUserId));
        Assert.All(stored.Values, x => Assert.Equal("admin-1", (string)x.Properties[ModuleConstants.PropertyNames.ActorUserId]));
    }

    [Fact]
    public async Task AnOrderWithA128CharacterId_IsStoredWithEveryEvent()
    {
        var orderId = new string('o', 128);
        var placed = Order(orderId);
        var paid = Order(orderId, status: "Processing", payments: [new PaymentIn { Id = new string('p', 128), PaymentStatus = PaymentStatus.Paid, Sum = 100m }]);

        await WriteAsync(Added(placed));
        await WriteAsync(Modified(paid, placed, _created.AddMinutes(1)));

        Assert.Equal(
            [ModuleConstants.EventNames.OrderCreated, ModuleConstants.EventNames.OrderPaid, ModuleConstants.EventNames.OrderStatusChanged, ModuleConstants.EventNames.PaymentPaid],
            (await SearchAsync()).Select(x => x.Name).Order());
    }

    [Fact]
    public async Task EventsOfAStoreIdInAnotherSpelling_AreStoredUnderTheStoresOwnId()
    {
        _settings.StoreId = StoreId;
        var browser = Browser("e-1", "user-1");
        browser.StoreId = "Store-1";
        var order = Order("o-upper");
        order.StoreId = "STORE-1";

        await _service.SaveChangesAsync([browser, .. _orderMapper.Map(Added(order), null)]);

        Assert.Equal([StoreId, StoreId], (await SearchAsync()).Select(x => x.StoreId));
    }

    [Fact]
    public async Task LoginOnBehalf_IsTheGrantOnly_HoweverLongTheSessionIsRefreshed()
    {
        // As the platform publishes them: the storefront's grant has no session id yet, its refreshes do.
        var storefrontGrant = OnBehalf(null);
        var refreshes = new[] { OnBehalf("auth-1"), OnBehalf("auth-1"), OnBehalf("auth-1") };
        var grantOfAClientWithSessions = OnBehalf("auth-2");

        await _service.SaveChangesAsync(_userMapper.MapSignInAttempt(storefrontGrant, "impersonate").ToArray());
        await _service.SaveChangesAsync(refreshes.SelectMany(x => _userMapper.MapSignInAttempt(x, "refresh_token")).ToArray());
        await _service.SaveChangesAsync(_userMapper.MapSignInAttempt(OnBehalf("auth-1"), "authorization_code").ToArray());
        await _service.SaveChangesAsync(_userMapper.MapSignInAttempt(grantOfAClientWithSessions, "impersonate").ToArray());
        await _service.SaveChangesAsync(_userMapper.MapSignInAttempt(grantOfAClientWithSessions, "impersonate").ToArray());

        var stored = await SearchAsync(ModuleConstants.EventNames.LoginOnBehalf);

        Assert.Equal(2, stored.Count);
        Assert.Contains(stored, x => x.EventId == "login_on_behalf:auth-2");
        Assert.DoesNotContain(stored, x => x.EventId == "login_on_behalf:auth-1");
        Assert.All(stored, x => Assert.Equal("rep-1", x.OperatorUserId));
    }

    [Fact]
    public async Task AFailingUserRead_DropsTheEventsOfTheUsersItWasFor_KeepsTheAnonymousOnes_AndIsLoggedOnce()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        _settings.CollectAnonymous = true;
        var users = new TestUsers().Add("user-1", "jane@customer.example").FailUserRead();
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, users.Factory, users.Members, [], TestOptions.Default, _logger);

        var written = await service.SaveChangesAsync(
        [
            Browser("e-customer-1", "user-1"), Browser("e-customer-2", "user-1"),
            Browser("e-staff", "staff-1"), Browser("e-anonymous", null),
        ]);

        Assert.Equal(1, written);
        Assert.Equal(["e-anonymous"], (await SearchAsync()).Select(x => x.EventId));
        Assert.Equal(LogLevel.Warning, Assert.Single(_logger.Entries).Level);
        Assert.IsType<InvalidOperationException>(_logger.Entries[0].Exception);
    }

    [Fact]
    public void ListSettings_AreLongText_SoALongListIsNotCut()
    {
        Assert.All(
            new[] { ModuleConstants.Settings.General.AllowedEvents, ModuleConstants.Settings.General.ExcludedEmailDomains, ModuleConstants.Settings.General.InternalOrganizationIds },
            x => Assert.Equal(SettingValueType.LongText, x.ValueType));
    }

    [Fact]
    public async Task ExcludedDomain_DropsABrowserEventOfThatUser_WhateverTheBodySays()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        var handler = new PushCustomerActivityEventsCommandHandler(_service);

        await handler.Handle(BrowserCommand("staff-1", "e-staff", "{\"email\":\"jane@customer.example\"}"), CancellationToken.None);
        await handler.Handle(BrowserCommand("user-1", "e-customer", "{\"email\":\"ann@staff.example\"}"), CancellationToken.None);

        Assert.Equal("e-customer", Assert.Single(await SearchAsync()).EventId);
    }

    [Fact]
    public async Task ExcludedDomain_DropsServerSignInsOfThatUser_AndAFailedSignInByItsAttemptedEmail()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        var staffLogin = SignIn("staff-1", "ann@staff.example", succeeded: true);
        var customerLogin = SignIn("user-1", "jane@customer.example", succeeded: true);
        var failedUnknownToTheUsers = SignIn("deleted-1", "gone@staff.example", succeeded: false);
        var failedWithoutEmail = SignIn("deleted-2", "gone-user", succeeded: false);

        await _service.SaveChangesAsync(new[] { staffLogin, customerLogin, failedUnknownToTheUsers, failedWithoutEmail }.SelectMany(x => _userMapper.MapSignInAttempt(x, null)).ToArray());

        Assert.Equal(["deleted-2", "user-1"], (await SearchAsync()).Select(x => x.UserId).Order());
    }

    [Fact]
    public async Task ExcludedDomain_DropsAnOrderOfThatUser_ButNotACustomersOrderTheyPlacedOnBehalf()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        _settings.ExcludedEmailDomains.Add("test.example");

        await _service.SaveChangesAsync(_orderMapper.Map(Added(Order("o-staff", customerId: "staff-2")), null).ToArray());
        await _service.SaveChangesAsync(_orderMapper.Map(Added(Order("o-qa", customerId: "qa-1")), null).ToArray());
        await _service.SaveChangesAsync(_orderMapper.Map(Added(Order("o-customer")), TestPrincipals.SignedIn("user-1", operatorUserId: "staff-1")).ToArray());

        var stored = Assert.Single(await SearchAsync());
        Assert.Equal("o-customer", stored.Subject);
        Assert.Equal(ModuleConstants.SessionKinds.Impersonated, stored.SessionKind);
    }

    [Fact]
    public async Task ExcludedDomains_LookUpEachUserOncePerBatch()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        _settings.CollectAnonymous = true;

        await _service.SaveChangesAsync(
        [
            Browser("e-1", "user-1"), Browser("e-2", "user-1"), Browser("e-3", "user-1"),
            Browser("e-4", "user-2"), Browser("e-5", "user-2"),
            Browser("e-6", null),
        ]);

        Assert.Equal(1, _users.ManagersCreated);
        Assert.Equal(["user-1", "user-2"], Assert.Single(_users.UserReads).Order());
    }

    [Fact]
    public async Task ASingleUserToLookUp_GoesThroughThePlatformsCachedLookup_SeveralThroughOneQuery()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        var handler = new PushCustomerActivityEventsCommandHandler(_service);

        await handler.Handle(BrowserCommand("user-1", "e-1", "{}"), CancellationToken.None);
        await _service.SaveChangesAsync([Browser("e-2", "user-1"), Browser("e-3", "user-2")]);

        Assert.Equal(["user-1"], _users.UserFinds);
        Assert.Equal(["user-1", "user-2"], Assert.Single(_users.UserReads).Order());
        Assert.Equal(3, (await SearchAsync()).Count);
    }

    [Fact]
    public async Task EmptySettings_LookUpNoUserAndKeepTheKindsAsBefore()
    {
        _settings.CollectAnonymous = true;
        var onBehalf = Browser("e-on-behalf", "user-1", "org-internal");
        onBehalf.OperatorUserId = "staff-1";

        await _service.SaveChangesAsync([Browser("e-staff", "staff-1", "org-internal"), onBehalf, Browser("e-anonymous", null)]);
        var kinds = (await SearchAsync()).ToDictionary(x => x.EventId, x => x.SessionKind);

        Assert.Equal(0, _users.ManagersCreated);
        Assert.Equal(ModuleConstants.SessionKinds.Self, kinds["e-staff"]);
        Assert.Equal(ModuleConstants.SessionKinds.Impersonated, kinds["e-on-behalf"]);
        Assert.Equal(ModuleConstants.SessionKinds.Anonymous, kinds["e-anonymous"]);
    }

    [Fact]
    public async Task AStorefrontOrder_AndItsPayment_NameTheContactOfTheCustomersUser()
    {
        await WriteAsync(Added(Order(payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.Paid, Sum = 100m }])));
        var stored = await SearchAsync();

        Assert.Equal(
            [ModuleConstants.EventNames.OrderCreated, ModuleConstants.EventNames.OrderPaid, ModuleConstants.EventNames.PaymentPaid],
            stored.Select(x => x.Name).Order());
        Assert.All(stored, x =>
        {
            Assert.Equal("user-1", x.UserId);
            Assert.Equal("contact-1", x.MemberId);
            Assert.Equal(ModuleConstants.SessionKinds.Self, x.SessionKind);
        });
    }

    [Fact]
    public async Task AnOrderCreatedInTheAdminForAContact_AndItsPayment_NameTheContact_AndItsOnlyAccountAsTheUser()
    {
        var placed = Order(customerId: "contact-buyer", payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.Paid, Sum = 100m }]);

        await _service.SaveChangesAsync(_orderMapper.Map(Added(placed), TestPrincipals.SignedIn("admin-1")).ToArray());
        var stored = await SearchAsync();

        Assert.Equal(3, stored.Count);
        Assert.All(stored, x =>
        {
            Assert.Equal("buyer-1", x.UserId);
            Assert.Equal("contact-buyer", x.MemberId);
            Assert.Equal(ModuleConstants.SessionKinds.Self, x.SessionKind);
            Assert.Equal("admin-1", (string)x.Properties[ModuleConstants.PropertyNames.ActorUserId]);
        });
    }

    [Fact]
    public async Task TheContactsOwnAccount_PayingAnOrderCreatedForItInTheAdmin_IsNotRecordedAsAnotherActor()
    {
        var created = Order(customerId: "contact-buyer", payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.New, Sum = 100m }]);
        var paid = Order(customerId: "contact-buyer", payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.Paid, Sum = 100m }]);
        var paidByTheCustomer = _orderMapper.Map(Modified(paid, created, _created), TestPrincipals.SignedIn("buyer-1", memberId: "contact-buyer"));
        var paidByAColleague = _orderMapper.Map(Modified(paid, created, _created), TestPrincipals.SignedIn("staff-3", memberId: "contact-staff"));

        Assert.Equal(2, paidByTheCustomer.Count);
        Assert.All(paidByTheCustomer, x => Assert.False(x.Properties.ContainsKey(ModuleConstants.PropertyNames.ActorUserId)));
        Assert.All(paidByAColleague, x => Assert.Equal("staff-3", x.Properties[ModuleConstants.PropertyNames.ActorUserId]));

        await _service.SaveChangesAsync(paidByTheCustomer.ToArray());

        Assert.All(await SearchAsync(), x =>
        {
            Assert.Equal("buyer-1", x.UserId);
            Assert.False(x.Properties.ContainsKey(ModuleConstants.PropertyNames.ActorUserId));
        });
    }

    [Fact]
    public async Task AnOrderForAContactWithSeveralAccounts_NamesTheContactAlone_AndIsNotAnonymous()
    {
        _settings.InternalOrganizationIds.Add("org-internal");

        await _service.SaveChangesAsync(
        [
            .. Placed(Order("o-twins", customerId: "contact-twins")),
            .. Placed(Order("o-internal", customerId: "contact-twins", organizationId: "org-internal")),
        ]);
        var stored = (await SearchAsync()).ToDictionary(x => x.Subject);

        Assert.Null(stored["o-twins"].UserId);
        Assert.Equal("contact-twins", stored["o-twins"].MemberId);
        Assert.Equal(ModuleConstants.SessionKinds.Self, stored["o-twins"].SessionKind);
        Assert.Equal(ModuleConstants.SessionKinds.Internal, stored["o-internal"].SessionKind);
    }

    [Fact]
    public async Task AnOrderForAContactWithoutAnAccount_NamesTheContactAlone_AndIsNotAnonymous()
    {
        _settings.InternalOrganizationIds.Add("org-internal");
        var placed = Order("o-lonely", customerId: "contact-lonely", payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.Paid, Sum = 100m }]);

        await _service.SaveChangesAsync([.. Placed(placed), .. Placed(Order("o-internal", customerId: "contact-lonely", organizationId: "org-internal"))]);
        var stored = await SearchAsync();

        Assert.Equal(4, stored.Count);
        Assert.All(stored, x =>
        {
            Assert.Null(x.UserId);
            Assert.Equal("contact-lonely", x.MemberId);
        });
        Assert.All(stored.Where(x => x.Subject == "o-lonely"), x => Assert.Equal(ModuleConstants.SessionKinds.Self, x.SessionKind));
        Assert.Equal(ModuleConstants.SessionKinds.Internal, Assert.Single(stored, x => x.Subject == "o-internal").SessionKind);
    }

    [Fact]
    public async Task AnIdThatIsNeitherAUserNorAContact_IsKeptAsItCame_NextToAContactThatIsNamed()
    {
        await _service.SaveChangesAsync(
        [
            .. Placed(Order("o-gone", customerId: "deleted-user-1")),
            .. Placed(Order("o-organization", customerId: "org-customer")),
            .. Placed(Order("o-lonely", customerId: "contact-lonely")),
        ]);
        var stored = (await SearchAsync()).ToDictionary(x => x.Subject);

        Assert.Equal("deleted-user-1", stored["o-gone"].UserId);
        Assert.Null(stored["o-gone"].MemberId);
        Assert.Equal("org-customer", stored["o-organization"].UserId);
        Assert.Null(stored["o-organization"].MemberId);
        Assert.Equal("contact-lonely", stored["o-lonely"].MemberId);
        Assert.Equal(["contact-lonely", "deleted-user-1", "org-customer"], Assert.Single(_users.MemberCalls).Ids);
    }

    [Fact]
    public async Task AGuestsOrder_StaysAnonymous_NextToACustomersOrderThatGetsItsContact()
    {
        var guestOrder = Order("o-guest", customerId: "guest-1", payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.Paid, Sum = 100m }]);
        guestOrder.IsAnonymous = true;

        await _service.SaveChangesAsync([.. Placed(guestOrder), .. Placed(Order("o-customer"))]);
        var stored = await SearchAsync();

        Assert.All(stored.Where(x => x.Subject == "o-guest"), x =>
        {
            Assert.Null(x.UserId);
            Assert.Null(x.MemberId);
            Assert.Equal("guest-1", x.AnonymousId);
            Assert.Equal(ModuleConstants.SessionKinds.Anonymous, x.SessionKind);
        });
        Assert.Equal(3, stored.Count(x => x.Subject == "o-guest"));
        Assert.Equal("contact-1", Assert.Single(stored, x => x.Subject == "o-customer").MemberId);
        Assert.Equal(["user-1"], _users.UserFinds);
    }

    [Fact]
    public async Task AFailedMemberLookup_StoresTheContactsOrderAsItCame_NextToAUsersOrderWithItsContact_AndIsLoggedOnce()
    {
        var users = new TestUsers().Add("buyer-1", "max@customer.example", memberId: "contact-buyer").AddContact("contact-buyer").FailMemberLookup();
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, users.Factory, users.Members, [], TestOptions.Default, _logger);

        await service.SaveChangesAsync([.. Placed(Order("o-contact", customerId: "contact-buyer")), .. Placed(Order("o-customer", customerId: "buyer-1"))]);
        var stored = (await SearchAsync()).ToDictionary(x => x.Subject);

        Assert.Equal("contact-buyer", stored["o-contact"].UserId);
        Assert.Null(stored["o-contact"].MemberId);
        Assert.Equal("contact-buyer", stored["o-customer"].MemberId);
        var warning = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.IsType<InvalidOperationException>(warning.Exception);
    }

    [Fact]
    public async Task AFailedUserRead_StoresTheOrdersAsTheyCame_AndIsLoggedOnce()
    {
        var users = new TestUsers().Add("buyer-1", "max@customer.example", memberId: "contact-buyer").AddContact("contact-buyer").FailUserRead();
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, users.Factory, users.Members, [], TestOptions.Default, _logger);

        await service.SaveChangesAsync([.. Placed(Order("o-contact", customerId: "contact-buyer")), .. Placed(Order("o-customer", customerId: "buyer-1"))]);
        var stored = (await SearchAsync()).ToDictionary(x => x.Subject);

        Assert.Equal("contact-buyer", stored["o-contact"].UserId);
        Assert.Equal("buyer-1", stored["o-customer"].UserId);
        Assert.All(stored.Values, x => Assert.Null(x.MemberId));
        Assert.Empty(users.MemberCalls);
        Assert.Equal(LogLevel.Warning, Assert.Single(_logger.Entries).Level);
    }

    [Fact]
    public async Task AUserReadThatFailsOnceTheWriteIsCancelled_IsNotLoggedAsAFailedLookup_AndGoesNoFurther()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        using var cancellation = new CancellationTokenSource();
        var users = new TestUsers().Add("user-1", "jane@customer.example", memberId: "contact-1").AddContact("contact-buyer").FailUserRead(cancellation.Cancel);
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, users.Factory, users.Members, [], TestOptions.Default, _logger);

        await Assert.ThrowsAnyAsync<Exception>(() => service.SaveChangesAsync([.. Placed(Order("o-contact", customerId: "contact-buyer")), .. Placed(Order("o-customer"))], cancellation.Token));

        Assert.Empty(_logger.Entries);
        Assert.Empty(users.MemberCalls);
        Assert.Empty(await SearchAsync());
    }

    [Fact]
    public async Task ExcludedDomain_DropsAnOrderCreatedInTheAdminForAContactWhoseAccountIsInIt()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");

        await _service.SaveChangesAsync(
        [
            .. Placed(Order("o-staff-contact", customerId: "contact-staff")),
            .. Placed(Order("o-buyer", customerId: "contact-buyer")),
            .. Placed(Order("o-no-account", customerId: "contact-lonely")),
        ]);

        Assert.Equal(["o-buyer", "o-no-account"], (await SearchAsync()).Select(x => x.Subject).Order());
    }

    [Fact]
    public async Task ExcludedDomain_DropsAnOrderOfAContactWhoseAccountsCannotBeLookedUp()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        var users = new TestUsers().Add("user-1", "jane@customer.example", memberId: "contact-1").AddContact("contact-buyer").FailMemberLookup();
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, users.Factory, users.Members, [], TestOptions.Default, _logger);

        await service.SaveChangesAsync(
        [
            .. Placed(Order("o-contact", customerId: "contact-buyer")),
            .. Placed(Order("o-customer")),
            Server("quote_requested:q-contact", userId: null, memberId: "contact-buyer"),
        ]);

        Assert.Equal("o-customer", Assert.Single(await SearchAsync()).Subject);
    }

    [Fact]
    public async Task ExcludedDomain_DropsAServerEventOfAContactWithAnAccountInIt_WhicheverIdNamesTheContact()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");

        await _service.SaveChangesAsync(
        [
            Server("quote_requested:q-contact-id", userId: null, memberId: "contact-staff"),
            Server("quote_requested:q-user-id", userId: "contact-staff", memberId: null),
            Server("quote_requested:q-customer", userId: null, memberId: "contact-buyer"),
            Server("quote_requested:q-no-account", userId: null, memberId: "contact-lonely"),
        ]);

        Assert.Equal(["quote_requested:q-customer", "quote_requested:q-no-account"], (await SearchAsync()).Select(x => x.EventId).Order());
        Assert.Equal(["contact-staff"], _users.UserFinds);
        Assert.Equal(["contact-buyer", "contact-lonely", "contact-staff"], Assert.Single(_users.MemberCalls).Ids);
    }

    [Fact]
    public async Task ExcludedDomain_JudgesAnEventThatNamesAUserByThatUser_NotByTheOtherAccountsOfItsContact()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        var login = SignIn("mixed-customer", "lee@customer.example", succeeded: true);
        login.MemberId = "contact-mixed";
        var registered = new ApplicationUser { Id = "mixed-customer", StoreId = StoreId, MemberId = "contact-mixed" };
        var search = Browser("e-search", "mixed-customer");
        search.MemberId = "contact-mixed";

        await _service.SaveChangesAsync(
        [
            .. _userMapper.MapSignInAttempt(login, null),
            .. _userMapper.MapRegistered(new GenericChangedEntry<ApplicationUser>(registered, EntryState.Added)),
            search,
        ]);
        var memberCallsForTheUsersEvents = _users.MemberCalls.Count;
        await _service.SaveChangesAsync([Server("quote_requested:q-contact", userId: null, memberId: "contact-mixed")]);

        Assert.Equal(
            new[] { ModuleConstants.EventNames.Login, ModuleConstants.EventNames.UserRegistered, ModuleConstants.EventNames.Search }.Order(),
            (await SearchAsync()).Select(x => x.Name).Order());
        Assert.Equal(0, memberCallsForTheUsersEvents);
        Assert.Equal(["contact-mixed"], Assert.Single(_users.MemberCalls).Ids);
    }

    [Fact]
    public async Task ExcludedDomain_ASignInNeedsNoMemberCall_SoItIsKeptWhileTheMemberServiceIsDown()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        var users = new TestUsers().Add("user-1", "jane@customer.example", memberId: "contact-1").AddContact("contact-1").FailMemberLookup();
        var service = new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, users.Factory, users.Members, [], TestOptions.Default, _logger);
        var login = SignIn("user-1", "jane@customer.example", succeeded: true);
        login.MemberId = "contact-1";

        await service.SaveChangesAsync(_userMapper.MapSignInAttempt(login, null).ToArray());

        Assert.Equal(ModuleConstants.EventNames.Login, Assert.Single(await SearchAsync()).Name);
        Assert.Empty(users.MemberCalls);
        Assert.Empty(_logger.Entries);
    }

    [Fact]
    public async Task ExcludedDomain_TwoSpellingsOfAStaffUsersIdInOneBatch_AreBothLookedUp_AndBothDropped()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");

        await _service.SaveChangesAsync([Server("quote_requested:q-upper", userId: "STAFF-1", memberId: null), Server("quote_requested:q-lower", userId: "staff-1", memberId: null)]);

        Assert.Empty(await SearchAsync());
        Assert.Equal(["STAFF-1", "staff-1"], Assert.Single(_users.UserReads).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ABrowserEventsContact_IsNotLookedUp_ItsUserIs()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        var browser = Browser("e-1", "user-1");
        browser.MemberId = "contact-staff";

        await _service.SaveChangesAsync([browser]);

        Assert.Equal("e-1", Assert.Single(await SearchAsync()).EventId);
        Assert.Equal(["user-1"], _users.UserFinds);
        Assert.Empty(_users.MemberCalls);
    }

    [Fact]
    public async Task AServerEventThatNamesItsContact_KeepsIt_AndIsNotLookedUp()
    {
        var quote = new CustomerActivityEvent
        {
            EventId = "quote_requested:q-1",
            Source = ModuleConstants.Sources.Server,
            Name = "quote_requested",
            OccurredDate = DateTime.UtcNow,
            StoreId = StoreId,
            UserId = "user-1",
            MemberId = "contact-of-the-quote",
        };

        await _service.SaveChangesAsync([quote, .. Placed(Order("o-buyer", customerId: "contact-buyer"))]);
        var stored = (await SearchAsync()).ToDictionary(x => x.Subject ?? x.EventId);

        Assert.Equal("user-1", stored["quote_requested:q-1"].UserId);
        Assert.Equal("contact-of-the-quote", stored["quote_requested:q-1"].MemberId);
        Assert.Equal("contact-buyer", stored["o-buyer"].MemberId);
        Assert.Equal(["contact-buyer"], _users.UserFinds);
    }

    [Fact]
    public async Task ABrowserEvent_KeepsTheIdentityOfItsToken_WhileAnOrderOfTheSameUserGetsTheContact()
    {
        await _service.SaveChangesAsync([Browser("e-user", "user-1"), Browser("e-contact-id", "contact-buyer"), .. Placed(Order())]);
        var stored = (await SearchAsync()).ToDictionary(x => x.Subject ?? x.EventId);

        Assert.Equal("user-1", stored["e-user"].UserId);
        Assert.Null(stored["e-user"].MemberId);
        Assert.Equal("contact-buyer", stored["e-contact-id"].UserId);
        Assert.Null(stored["e-contact-id"].MemberId);
        Assert.Equal("contact-1", stored["o-1"].MemberId);
        Assert.Equal(["user-1"], _users.UserFinds);
    }

    [Fact]
    public async Task CustomerIds_AreReadInOneQueryPerBatch_TheContactsInOneMemberCall_ForTheExclusionAndTheContactAlike()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");

        await _service.SaveChangesAsync(
        [
            .. Placed(Order("o-1", customerId: "contact-buyer", payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.Paid, Sum = 100m }])),
            .. Placed(Order("o-2", customerId: "contact-buyer")),
            .. Placed(Order("o-3", customerId: "contact-twins")),
            .. Placed(Order("o-4", payments: [new PaymentIn { Id = "pay-4", PaymentStatus = PaymentStatus.Paid, Sum = 100m }])),
            Browser("e-1", "user-1"), Browser("e-2", "user-1"),
        ]);

        Assert.Equal(1, _users.ManagersCreated);
        Assert.Equal(["contact-buyer", "contact-twins", "user-1"], Assert.Single(_users.UserReads).Order());
        var call = Assert.Single(_users.MemberCalls);
        Assert.Equal(["contact-buyer", "contact-twins"], call.Ids);
        Assert.Equal(nameof(MemberResponseGroup.WithSecurityAccounts), call.ResponseGroup);
    }

    [Fact]
    public async Task InternalOrganization_MarksItsMembers_ButImpersonationComesFirst()
    {
        _settings.InternalOrganizationIds.Add("org-internal");
        var onBehalf = Browser("e-on-behalf", "user-1", "org-internal");
        onBehalf.OperatorUserId = "rep-1";
        var staffOrder = _orderMapper.Map(Added(Order("o-staff", customerId: "staff-1", organizationId: "org-internal")), TestPrincipals.SignedIn("staff-1"));

        await _service.SaveChangesAsync([Browser("e-staff", "staff-1", "org-internal"), onBehalf, Browser("e-customer", "user-1", "org-1"), .. staffOrder]);
        var kinds = (await SearchAsync()).ToDictionary(x => x.Subject ?? x.EventId, x => x.SessionKind);

        Assert.Equal(ModuleConstants.SessionKinds.Internal, kinds["e-staff"]);
        Assert.Equal(ModuleConstants.SessionKinds.Impersonated, kinds["e-on-behalf"]);
        Assert.Equal(ModuleConstants.SessionKinds.Self, kinds["e-customer"]);
        Assert.Equal(ModuleConstants.SessionKinds.Internal, kinds["o-staff"]);
    }

    [Fact]
    public async Task Search_SelectsOrLeavesOutAContactsRows_KeepingRowsWithNoContactWhenLeavingOut()
    {
        var guestOrder = Order("o-guest", customerId: "guest-1");
        guestOrder.IsAnonymous = true;
        var browser = Browser("e-1", "user-1");
        browser.MemberId = "contact-1";
        await _service.SaveChangesAsync([.. Placed(Order("o-twins", customerId: "contact-twins")), .. Placed(Order("o-buyer", customerId: "contact-buyer")), .. Placed(guestOrder), browser]);

        var twins = await _searchService.SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, MemberIds = ["contact-twins"], Take = 10 });
        var others = await _searchService.SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, ExcludedMemberIds = ["contact-twins", "contact-1"], Take = 10 });

        Assert.Null(Assert.Single(twins.Results).UserId);
        Assert.Equal("o-twins", twins.Results[0].Subject);
        Assert.Equal(["o-buyer", "o-guest"], others.Results.Select(x => x.Subject).Order());
    }

    [Fact]
    public async Task Search_FiltersTheInternalKindLikeTheOthers()
    {
        _settings.InternalOrganizationIds.Add("org-internal");
        await _service.SaveChangesAsync([Browser("e-staff", "staff-1", "org-internal"), Browser("e-customer", "user-1", "org-1")]);

        var internalOnly = await _searchService.SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, SessionKinds = [ModuleConstants.SessionKinds.Internal], Take = 10 });
        var selfOnly = await _searchService.SearchAsync(new CustomerActivityEventSearchCriteria { StoreId = StoreId, SessionKinds = [ModuleConstants.SessionKinds.Self], Take = 10 });

        Assert.Equal("e-staff", Assert.Single(internalOnly.Results).EventId);
        Assert.Equal("e-customer", Assert.Single(selfOnly.Results).EventId);
    }

    [Fact]
    public async Task AnAcceptanceFilter_DecidesAmongWhatTheStoreKeeps()
    {
        _settings.InternalOrganizationIds.Add("org-internal");
        _settings.ExcludedEmailDomains.Add("mail.staff.example");
        var filter = new TermsAcceptedFilter("user-1", "staff-1");

        await ServiceWith(filter).SaveChangesAsync([Browser("e-1", "user-1"), Browser("e-2", "user-2"), Browser("e-3", "staff-1", "org-internal"), Browser("e-4", "staff-2")]);

        Assert.Equal(["e-1", "e-3"], (await SearchAsync()).Select(x => x.EventId).Order());
        Assert.Equal(["e-1", "e-2", "e-3"], filter.Seen.Keys.Order());
    }

    [Fact]
    public async Task AnAcceptanceFilter_SeesTheEventsAsTheyWillBeStored()
    {
        _settings.CollectAnonymous = true;
        _settings.InternalOrganizationIds.Add("org-internal");
        var onBehalf = Browser("e-on-behalf", "user-2");
        onBehalf.OperatorUserId = "rep-1";
        var search = Browser("e-self", "user-1");
        search.Properties["search_term"] = " Bolt ";
        var filter = new OwnSessionsOnlyFilter();

        await ServiceWith(filter).SaveChangesAsync([search, onBehalf, Browser("e-anonymous", null), Browser("e-internal", "staff-1", "org-internal")]);

        Assert.Equal(["e-internal", "e-self"], (await SearchAsync()).Select(x => x.EventId).Order());
        Assert.Equal(ModuleConstants.SessionKinds.Self, filter.Seen["e-self"].SessionKind);
        Assert.Equal(ModuleConstants.SessionKinds.Impersonated, filter.Seen["e-on-behalf"].SessionKind);
        Assert.Equal(ModuleConstants.SessionKinds.Anonymous, filter.Seen["e-anonymous"].SessionKind);
        Assert.Equal(ModuleConstants.SessionKinds.Internal, filter.Seen["e-internal"].SessionKind);
        Assert.Equal("bolt", filter.Seen["e-self"].Subject);
    }

    [Fact]
    public async Task AnAcceptanceFilter_SeesPlainValues_OfTheTypesAReaderGetsBack()
    {
        var placed = Order(payments: [new PaymentIn { Id = "pay-1", PaymentStatus = PaymentStatus.Paid, Sum = 100m }]);
        placed.Currency = "USD";
        placed.Items = [new LineItem { ProductId = "p-1", Sku = "SKU-1", Quantity = 2 }];
        var seen = new Dictionary<string, IDictionary<string, object>>();
        var filter = new Mock<ICustomerActivityEventAcceptanceFilter>();
        filter.Setup(x => x.FilterAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>()))
            .Returns((IReadOnlyCollection<CustomerActivityEvent> events) =>
            {
                foreach (var activityEvent in events)
                {
                    seen[activityEvent.Name] = activityEvent.Properties;
                }

                return Task.FromResult<IReadOnlyCollection<CustomerActivityEvent>>(events.Where(x => x.Properties["currency"] is string currency && currency == "USD").ToList());
            });

        var written = await ServiceWith(filter.Object).SaveChangesAsync(_orderMapper.Map(Added(placed), null).ToArray());
        var stored = (await SearchAsync()).ToDictionary(x => x.Name, x => x.Properties);

        Assert.Equal(3, written);
        Assert.Equal(seen.Keys.Order(), stored.Keys.Order());
        Assert.All(stored, row => Assert.Equal(
            row.Value.ToDictionary(x => x.Key, x => x.Value?.GetType()),
            seen[row.Key].ToDictionary(x => x.Key, x => x.Value?.GetType())));
        Assert.IsType<string>(seen[ModuleConstants.EventNames.OrderCreated][ModuleConstants.PropertyNames.OrderId]);
    }

    [Fact]
    public async Task AnAcceptanceFilterThatReturnsNothing_DropsItsBatch_AndIsLogged()
    {
        var filter = new Mock<ICustomerActivityEventAcceptanceFilter>();
        filter.Setup(x => x.FilterAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>())).ReturnsAsync((IReadOnlyCollection<CustomerActivityEvent>)null);

        Assert.Equal(0, await ServiceWith(filter.Object).SaveChangesAsync([Browser("e-1", "user-1")]));

        Assert.Empty(await SearchAsync());
        Assert.Contains(filter.Object.GetType().FullName, Assert.Single(_logger.Entries, x => x.Level == LogLevel.Warning).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AcceptanceFilters_RunInRegistrationOrder_EachOnWhatTheOneBeforeKept()
    {
        var first = new TermsAcceptedFilter("user-1", "staff-1");
        var second = new TermsAcceptedFilter("user-1");

        await ServiceWith(first, second).SaveChangesAsync([Browser("e-1", "user-1"), Browser("e-2", "user-2"), Browser("e-3", "staff-1")]);

        Assert.Equal("e-1", Assert.Single(await SearchAsync()).EventId);
        Assert.Equal(["e-1", "e-3"], second.Seen.Keys.Order());
    }

    [Fact]
    public async Task AnAcceptanceFilterThatFails_DropsItsBatchOnly_AndIsLoggedOnce()
    {
        var calls = 0;
        var failing = new Mock<ICustomerActivityEventAcceptanceFilter>();
        failing.Setup(x => x.FilterAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>()))
            .Returns((IReadOnlyCollection<CustomerActivityEvent> events) => ++calls == 1
                ? Task.FromException<IReadOnlyCollection<CustomerActivityEvent>>(new TimeoutException("The consent service did not answer"))
                : Task.FromResult(events));
        var service = ServiceWith(failing.Object);

        Assert.Equal(0, await service.SaveChangesAsync([Browser("e-1", "user-1"), Browser("e-2", "user-2")]));
        Assert.Equal(1, await service.SaveChangesAsync([Browser("e-3", "user-1")]));

        Assert.Equal("e-3", Assert.Single(await SearchAsync()).EventId);
        var warning = Assert.Single(_logger.Entries, x => x.Level == LogLevel.Warning);
        Assert.IsType<TimeoutException>(warning.Exception);
    }

    [Fact]
    public async Task AnAcceptanceFilter_CannotAddAnEventTheStoreDidNotKeep()
    {
        _settings.ExcludedEmailDomains.Add("staff.example");
        var smuggled = Browser("e-staff", "staff-1");
        var filter = new Mock<ICustomerActivityEventAcceptanceFilter>();
        filter.Setup(x => x.FilterAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>()))
            .ReturnsAsync((IReadOnlyCollection<CustomerActivityEvent> events) => [.. events, smuggled]);

        await ServiceWith(filter.Object).SaveChangesAsync([Browser("e-1", "user-1"), smuggled]);

        Assert.Equal("e-1", Assert.Single(await SearchAsync()).EventId);
    }

    [Fact]
    public async Task SettingsResolver_ReadsTheListsOfTheStore()
    {
        var store = new Store
        {
            Id = StoreId,
            Settings =
            [
                new ObjectSettingEntry(ModuleConstants.Settings.General.Enabled) { Value = true },
                new ObjectSettingEntry(ModuleConstants.Settings.General.ExcludedEmailDomains) { Value = " @Staff.Example, test.example ,, " },
                new ObjectSettingEntry(ModuleConstants.Settings.General.InternalOrganizationIds) { Value = "org-internal, org-qa" },
            ],
        };
        var storeService = new Mock<IStoreService>();
        storeService.Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>())).ReturnsAsync(new List<Store> { store });

        var settings = await new CustomerActivityStoreSettingsResolver(storeService.Object).ResolveAsync("Store-1");
        var empty = await new CustomerActivityStoreSettingsResolver(storeService.Object).ResolveAsync(null);

        Assert.Equal(StoreId, settings.StoreId);
        Assert.Equal(new[] { "staff.example", "test.example" }, settings.ExcludedEmailDomains.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        Assert.True(settings.IsExcludedEmail("ANN@staff.example"));
        Assert.True(settings.IsExcludedEmail("bob@mail.staff.example"));
        Assert.False(settings.IsExcludedEmail("eve@notstaff.example"));
        Assert.False(settings.IsExcludedEmail("staff.example"));
        Assert.True(settings.IsInternalOrganization("org-qa"));
        Assert.Empty(empty.ExcludedEmailDomains);
        Assert.Empty(empty.InternalOrganizationIds);
    }

    private async Task WriteAsync(GenericChangedEntry<CustomerOrder> changedEntry)
    {
        await _service.SaveChangesAsync(_orderMapper.Map(changedEntry, null).ToArray());
    }

    private IList<CustomerActivityEvent> Placed(CustomerOrder order)
    {
        return _orderMapper.Map(Added(order), null);
    }

    private CustomerActivityEventService ServiceWith(params ICustomerActivityEventAcceptanceFilter[] filters)
    {
        return new CustomerActivityEventService(_database.RepositoryFactory, _settingsResolver.Object, _users.Factory, _users.Members, filters, TestOptions.Default, _logger);
    }

    private async Task<IList<CustomerActivityEvent>> SearchAsync(string name = null)
    {
        var criteria = new CustomerActivityEventSearchCriteria { StoreId = StoreId, Take = 50 };

        if (name != null)
        {
            criteria.Names = [name];
        }

        return (await _searchService.SearchAsync(criteria)).Results;
    }

    // Counted when order_created exists and the latest of order_withdrawn / order_restored, if any, is order_restored.
    private static bool CountsNow(IEnumerable<CustomerActivityEvent> orderEvents)
    {
        var events = orderEvents.ToList();
        var latest = events
            .Where(x => x.Name is ModuleConstants.EventNames.OrderWithdrawn or ModuleConstants.EventNames.OrderRestored)
            .MaxBy(x => x.OccurredDate);

        return events.Exists(x => x.Name == ModuleConstants.EventNames.OrderCreated)
            && (latest == null || latest.Name == ModuleConstants.EventNames.OrderRestored);
    }

    private static GenericChangedEntry<CustomerOrder> Added(CustomerOrder order)
    {
        return new GenericChangedEntry<CustomerOrder>(order, EntryState.Added);
    }

    private static GenericChangedEntry<CustomerOrder> Modified(CustomerOrder newOrder, CustomerOrder oldOrder, DateTime replacedVersion)
    {
        oldOrder.ModifiedDate = replacedVersion;

        return new GenericChangedEntry<CustomerOrder>(newOrder, oldOrder, EntryState.Modified);
    }

    private static CustomerOrder Order(
        string id = "o-1",
        string status = "New",
        string customerId = "user-1",
        string organizationId = "org-1",
        List<PaymentIn> payments = null)
    {
        return new CustomerOrder
        {
            Id = id,
            StoreId = StoreId,
            CustomerId = customerId,
            OrganizationId = organizationId,
            Total = 100m,
            Status = status,
            CreatedDate = _created,
            InPayments = payments ?? [],
        };
    }

    private static UserSignInAttemptEvent SignIn(string userId, string userName, bool succeeded)
    {
        return new UserSignInAttemptEvent
        {
            UserId = userId,
            UserName = userName,
            StoreId = StoreId,
            SignInType = SignInType.Password,
            Succeeded = succeeded,
        };
    }

    private static UserSignInAttemptEvent OnBehalf(string sessionId)
    {
        return new UserSignInAttemptEvent
        {
            UserId = "user-1",
            StoreId = StoreId,
            SignInType = SignInType.Impersonation,
            Succeeded = true,
            OperatorUserId = "rep-1",
            SessionId = sessionId,
        };
    }

    private static PushCustomerActivityEventsCommand BrowserCommand(string userId, string eventId, string properties)
    {
        return new PushCustomerActivityEventsCommand
        {
            StoreId = StoreId,
            UserId = userId,
            Events = [new CustomerActivityEventInput { Id = eventId, Name = ModuleConstants.EventNames.Search, OccurredDate = DateTime.UtcNow, UserId = userId, Properties = properties }],
        };
    }

    private static CustomerActivityEvent Server(string eventId, string userId, string memberId)
    {
        return new CustomerActivityEvent
        {
            EventId = eventId,
            Source = ModuleConstants.Sources.Server,
            Name = "quote_requested",
            OccurredDate = DateTime.UtcNow,
            StoreId = StoreId,
            UserId = userId,
            MemberId = memberId,
        };
    }

    private static CustomerActivityEvent Browser(string eventId, string userId, string organizationId = null)
    {
        return new CustomerActivityEvent
        {
            EventId = eventId,
            Source = ModuleConstants.Sources.Browser,
            Name = ModuleConstants.EventNames.Search,
            OccurredDate = DateTime.UtcNow,
            StoreId = StoreId,
            UserId = userId,
            OrganizationId = organizationId,
        };
    }

    private sealed class OwnSessionsOnlyFilter : ICustomerActivityEventAcceptanceFilter
    {
        public Dictionary<string, (string SessionKind, string Subject)> Seen { get; } = [];

        public Task<IReadOnlyCollection<CustomerActivityEvent>> FilterAsync(IReadOnlyCollection<CustomerActivityEvent> events)
        {
            foreach (var activityEvent in events)
            {
                Seen[activityEvent.EventId] = (activityEvent.SessionKind, activityEvent.Subject);
            }

            return Task.FromResult<IReadOnlyCollection<CustomerActivityEvent>>(events
                .Where(x => x.SessionKind is not (ModuleConstants.SessionKinds.Impersonated or ModuleConstants.SessionKinds.Anonymous))
                .ToList());
        }
    }

    /// <summary>An installation's own rule on top of the product's: nothing is kept until the user accepted the current terms.</summary>
    private sealed class TermsAcceptedFilter(params string[] acceptedUserIds) : ICustomerActivityEventAcceptanceFilter
    {
        /// <summary>The session kind of every event it was offered, by event id.</summary>
        public Dictionary<string, string> Seen { get; } = [];

        public Task<IReadOnlyCollection<CustomerActivityEvent>> FilterAsync(IReadOnlyCollection<CustomerActivityEvent> events)
        {
            foreach (var activityEvent in events)
            {
                Seen[activityEvent.EventId] = activityEvent.SessionKind;
            }

            return Task.FromResult<IReadOnlyCollection<CustomerActivityEvent>>(events.Where(x => acceptedUserIds.Contains(x.UserId)).ToList());
        }
    }
}
