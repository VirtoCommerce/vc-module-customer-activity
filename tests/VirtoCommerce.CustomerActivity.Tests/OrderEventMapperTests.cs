using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Handlers;
using VirtoCommerce.CustomerActivity.Data.Services;
using VirtoCommerce.CustomerActivity.Web;
using VirtoCommerce.OrdersModule.Core.Events;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.Modularity;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

[Trait("Category", "Unit")]
public class OrderEventMapperTests
{
    private static readonly DateTime _created = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly OrderEventMapper _mapper = new OrderEventMapper();

    [Fact]
    public void Order_Added_GivesOrderCreatedUnderTheCustomerWithIdsAndAmountsOnly()
    {
        var created = Assert.Single(_mapper.Map(new GenericChangedEntry<CustomerOrder>(BuildOrder(), EntryState.Added), null));

        Assert.Equal(ModuleConstants.EventNames.OrderCreated, created.Name);
        Assert.Equal("order_created:o-1", created.EventId);
        Assert.Equal(ModuleConstants.Sources.Server, created.Source);
        Assert.Equal("store-1", created.StoreId);
        Assert.Equal("user-1", created.UserId);
        Assert.Equal("org-1", created.OrganizationId);
        Assert.Equal("o-1", created.Subject);
        Assert.Equal(100m, created.Value);
        Assert.Equal(new[] { "SKU-1" }, (string[])created.Properties[ModuleConstants.PropertyNames.ItemSkus]);
        EventAssert.HasNoPersonalData(created);
    }

    [Fact]
    public void Order_Prototype_GivesNothing()
    {
        var order = BuildOrder();
        order.IsPrototype = true;

        Assert.Empty(_mapper.Map(new GenericChangedEntry<CustomerOrder>(order, EntryState.Added), null));
    }

    [Fact]
    public void Order_Anonymous_HasNoUserAndNoOrganization()
    {
        var order = BuildOrder();
        order.IsAnonymous = true;

        var created = Assert.Single(_mapper.Map(new GenericChangedEntry<CustomerOrder>(order, EntryState.Added), null));

        Assert.Null(created.UserId);
        Assert.Null(created.OrganizationId);
    }

    [Fact]
    public void Order_PaidSumCrossingTheTotal_GivesOrderPaidOnce()
    {
        var unpaid = BuildOrder();
        var paid = BuildOrder(paidSum: 100m);
        var paidAgain = BuildOrder(paidSum: 150m);

        var crossing = _mapper.Map(new GenericChangedEntry<CustomerOrder>(paid, unpaid, EntryState.Modified), null).ToList();
        var afterCrossing = _mapper.Map(new GenericChangedEntry<CustomerOrder>(paidAgain, paid, EntryState.Modified), null).ToList();

        Assert.Equal(ModuleConstants.EventNames.OrderPaid, Assert.Single(crossing).Name);
        Assert.Empty(afterCrossing);
    }

    [Fact]
    public void Order_PartlyPaid_IsNotPaid()
    {
        var events = _mapper.Map(new GenericChangedEntry<CustomerOrder>(BuildOrder(paidSum: 40m), BuildOrder(), EntryState.Modified), null);

        Assert.Empty(events);
    }

    [Fact]
    public void Order_Cancelled_GivesOrderCancelledOnTheFlipOnly()
    {
        var cancelled = BuildOrder();
        cancelled.IsCancelled = true;

        var flip = _mapper.Map(new GenericChangedEntry<CustomerOrder>(cancelled, BuildOrder(), EntryState.Modified), null).ToList();
        var later = _mapper.Map(new GenericChangedEntry<CustomerOrder>(cancelled, cancelled, EntryState.Modified), null).ToList();

        Assert.Equal(ModuleConstants.EventNames.OrderCancelled, Assert.Single(flip).Name);
        Assert.Empty(later);
    }

    [Fact]
    public void Order_PaidOrCancelledWhenCreated_SaysSo_AndOnlyPaidPaymentsCount()
    {
        var paidAndCancelled = new CustomerOrder
        {
            Id = "o-1",
            StoreId = TestEvents.StoreId,
            CustomerId = "user-1",
            Total = 10m,
            IsCancelled = true,
            InPayments = [new PaymentIn { Sum = 10m, PaymentStatus = PaymentStatus.Paid }],
        };
        var authorizedOnly = new CustomerOrder
        {
            Id = "o-2",
            StoreId = TestEvents.StoreId,
            CustomerId = "user-1",
            Total = 10m,
            InPayments = [new PaymentIn { Sum = 10m, PaymentStatus = PaymentStatus.Authorized }],
        };
        var free = new CustomerOrder { Id = "o-3", StoreId = TestEvents.StoreId, CustomerId = "user-1", Total = 0m };

        Assert.Equal(
            [ModuleConstants.EventNames.OrderCreated, ModuleConstants.EventNames.OrderPaid, ModuleConstants.EventNames.OrderCancelled],
            new OrderEventMapper().Map(new GenericChangedEntry<CustomerOrder>(paidAndCancelled, EntryState.Added), null).Select(x => x.Name));
        Assert.Equal(
            [ModuleConstants.EventNames.OrderCreated],
            new OrderEventMapper().Map(new GenericChangedEntry<CustomerOrder>(authorizedOnly, EntryState.Added), null).Select(x => x.Name));
        Assert.Equal(
            [ModuleConstants.EventNames.OrderCreated],
            new OrderEventMapper().Map(new GenericChangedEntry<CustomerOrder>(free, EntryState.Added), null).Select(x => x.Name));
    }

    [Fact]
    public void TopLevelOrder_PaidWhenPlaced_GivesOrderCreatedOrderPaidAndPaymentPaid()
    {
        var order = Order(payments: [Payment("pay-1", PaymentStatus.Paid, 100m, "Card")]);

        var events = _mapper.Map(Added(order), null);

        Assert.Equal(
            [ModuleConstants.EventNames.OrderCreated, ModuleConstants.EventNames.OrderPaid, ModuleConstants.EventNames.PaymentPaid],
            events.Select(x => x.Name));
    }

    // Not a malformed server event for the service to warn about on every save: such an order is ordinary data.
    [Fact]
    public void AnOrderWithoutAStore_GivesNothing()
    {
        var placed = Order(payments: [Payment("pay-1", PaymentStatus.Paid, 100m, "Card")]);
        placed.StoreId = null;
        var processed = Order(status: "Processing");
        processed.StoreId = string.Empty;

        Assert.Empty(_mapper.Map(Added(placed), null));
        Assert.Empty(_mapper.Map(Modified(processed, Order()), null));
    }

    [Fact]
    public void ChildOrder_Placed_GivesOnlyThePaymentPaidOfItsPayment()
    {
        var childOrder = Order("o-child", parentId: "o-parent", payments: [Payment("pay-child", PaymentStatus.Paid, 100m, "Invoice")]);

        var paid = Assert.Single(_mapper.Map(Added(childOrder), null));

        Assert.Equal(ModuleConstants.EventNames.PaymentPaid, paid.Name);
        Assert.Equal("payment_paid:pay-child", paid.EventId);
        Assert.Equal("o-child", paid.Subject);
        Assert.Equal(100m, paid.Value);
        Assert.Equal("user-1", paid.UserId);
        Assert.Equal("pay-child", paid.Properties[ModuleConstants.PropertyNames.PaymentId]);
        Assert.Equal("o-child", paid.Properties[ModuleConstants.PropertyNames.OrderId]);
        Assert.Equal("CO-o-child", paid.Properties[ModuleConstants.PropertyNames.OrderNumber]);
        Assert.Equal("o-parent", paid.Properties[ModuleConstants.PropertyNames.ParentOrderId]);
        Assert.Equal("Invoice", paid.Properties[ModuleConstants.PropertyNames.GatewayCode]);
        Assert.Equal("EUR", paid.Properties[ModuleConstants.PropertyNames.Currency]);
    }

    [Fact]
    public void ChildOrder_PaidCancelledOrWithANewStatus_GivesNoOrderEvent()
    {
        var before = Order("o-child", parentId: "o-parent", payments: [Payment("pay-child", PaymentStatus.Pending, 100m, "Invoice")]);
        var after = Order("o-child", parentId: "o-parent", status: "Completed", payments: [Payment("pay-child", PaymentStatus.Paid, 100m, "Invoice")]);
        after.IsCancelled = true;

        var paid = Assert.Single(_mapper.Map(Modified(after, before), null));

        Assert.Equal(ModuleConstants.EventNames.PaymentPaid, paid.Name);
        Assert.Equal("o-parent", paid.Properties[ModuleConstants.PropertyNames.ParentOrderId]);
    }

    [Fact]
    public void TopLevelOrder_HasNoParentOrderIdOnItsPayment()
    {
        var before = Order(payments: [Payment("pay-1", PaymentStatus.Authorized, 100m, "Card")]);
        var captured = Order(payments: [Payment("pay-1", PaymentStatus.Paid, 100m, "Card")]);

        var events = _mapper.Map(Modified(captured, before), null);
        var paid = events.Single(x => x.Name == ModuleConstants.EventNames.PaymentPaid);

        Assert.Contains(events, x => x.Name == ModuleConstants.EventNames.OrderPaid);
        Assert.False(paid.Properties.ContainsKey(ModuleConstants.PropertyNames.ParentOrderId));
    }

    [Fact]
    public void Payment_AlreadyPaidGivesNothing_AndANewPaidPaymentGivesItsOwnEvent()
    {
        var before = Order(total: 300m, payments: [Payment("pay-1", PaymentStatus.Paid, 100m, "Card")]);
        var after = Order(total: 300m, payments: [Payment("pay-1", PaymentStatus.Paid, 100m, "Card"), Payment("pay-2", PaymentStatus.Paid, 50m, "Invoice")]);

        var paid = Assert.Single(_mapper.Map(Modified(after, before), null));

        Assert.Equal("payment_paid:pay-2", paid.EventId);
        Assert.Equal(50m, paid.Value);
    }

    [Fact]
    public void Payment_OfAPrototype_GivesNothing()
    {
        var prototype = Order(payments: [Payment("pay-1", PaymentStatus.Paid, 100m, "Card")]);
        prototype.IsPrototype = true;

        Assert.Empty(_mapper.Map(Added(prototype), null));
    }

    [Fact]
    public void CountedOrder_TurningIntoAPrototype_GivesOrderWithdrawnKeyedByTheReplacedVersion()
    {
        var placed = Order(status: "New");
        var prototype = Order(status: "Processing");
        prototype.IsPrototype = true;
        var prototypeLater = Order(status: "Archived");
        prototypeLater.IsPrototype = true;

        var withdrawn = Assert.Single(_mapper.Map(Modified(prototype, placed), null));

        Assert.Equal(ModuleConstants.EventNames.OrderWithdrawn, withdrawn.Name);
        Assert.Equal($"order_withdrawn:o-1:{_created.Ticks}", withdrawn.EventId);
        Assert.Equal("o-1", withdrawn.Subject);
        Assert.Equal(100m, withdrawn.Value);
        Assert.Empty(_mapper.Map(Modified(prototypeLater, prototype, modifiedAt: _created.AddHours(1)), null));
    }

    [Fact]
    public void ChildOrder_TurningIntoAPrototype_GivesNothing()
    {
        var placed = Order("o-child", parentId: "o-parent");
        var prototype = Order("o-child", parentId: "o-parent");
        prototype.IsPrototype = true;

        Assert.Empty(_mapper.Map(Modified(prototype, placed), null));
    }

    [Fact]
    public void Prototype_BecomingAnOrder_GivesWhatANewSaleGives_AndOrderRestored()
    {
        var prototype = Order(payments: [Payment("pay-1", PaymentStatus.Paid, 100m, "Card")]);
        prototype.IsPrototype = true;
        var order = Order(payments: [Payment("pay-1", PaymentStatus.Paid, 100m, "Card")]);

        var events = _mapper.Map(Modified(order, prototype, modifiedAt: _created.AddHours(2)), null);

        Assert.Empty(_mapper.Map(Added(prototype), null));
        Assert.Equal(
            [ModuleConstants.EventNames.OrderCreated, ModuleConstants.EventNames.OrderPaid, ModuleConstants.EventNames.OrderRestored, ModuleConstants.EventNames.PaymentPaid],
            events.Select(x => x.Name));
        Assert.Equal("order_created:o-1", events[0].EventId);
        Assert.Equal($"order_restored:o-1:{_created.AddHours(2).Ticks}", events[2].EventId);
    }

    [Fact]
    public void WithdrawnAndRestoredAgain_EveryChangeHasItsOwnId_AndOneSaveMappedTwiceRepeatsIt()
    {
        var prototype = Order();
        prototype.IsPrototype = true;
        var withdraw = Modified(prototype, Order(), modifiedAt: _created.AddHours(1));
        var restore = Modified(Order(), Order(), modifiedAt: _created.AddHours(2));
        restore.OldEntry.IsPrototype = true;
        var withdrawAgain = Modified(prototype, Order(), modifiedAt: _created.AddHours(3));

        var ids = new[] { withdraw, withdraw, restore, restore, withdrawAgain }
            .SelectMany(x => _mapper.Map(x, null))
            .Where(x => x.Name is ModuleConstants.EventNames.OrderWithdrawn or ModuleConstants.EventNames.OrderRestored)
            .Select(x => x.EventId)
            .ToList();

        Assert.Equal(5, ids.Count);
        Assert.Equal(3, ids.Distinct().Count());
    }

    [Fact]
    public void IsCountedOverride_FlippingFromFalseToTrueOnALaterSave_GivesOrderCreated()
    {
        var mapper = new CountedWhenConfirmedMapper();
        var placed = Order(status: "New");
        var confirmed = Order(status: "Confirmed");

        var whenPlaced = mapper.Map(Added(placed), null);
        var whenConfirmed = mapper.Map(Modified(confirmed, placed, modifiedAt: _created.AddMinutes(5)), null);
        var whenReopened = mapper.Map(Modified(Order(status: "New"), confirmed, modifiedAt: _created.AddMinutes(10)), null);

        Assert.Empty(whenPlaced);
        Assert.Equal([ModuleConstants.EventNames.OrderCreated, ModuleConstants.EventNames.OrderRestored], whenConfirmed.Select(x => x.Name));
        Assert.Equal("order_created:o-1", whenConfirmed[0].EventId);
        Assert.Equal(ModuleConstants.EventNames.OrderWithdrawn, Assert.Single(whenReopened).Name);
    }

    [Fact]
    public void LongIds_AreHashedIntoAnIdThatFits_TheSameOnEverySave()
    {
        var orderId = new string('o', 127) + "1";
        var otherOrderId = new string('o', 127) + "2";
        var paymentId = new string('p', 128);
        var before = Order(orderId, payments: [Payment(paymentId, PaymentStatus.Pending, 100m, "Card")]);
        var after = Order(orderId, status: "Processing", payments: [Payment(paymentId, PaymentStatus.Paid, 100m, "Card")]);

        var created = Assert.Single(_mapper.Map(Added(before), null));
        var saved = _mapper.Map(Modified(after, before), null);
        var savedAgain = _mapper.Map(Modified(after, before), null);
        var otherCreated = Assert.Single(_mapper.Map(Added(Order(otherOrderId)), null));

        Assert.Equal(128, orderId.Length);
        Assert.Equal(
            [ModuleConstants.EventNames.OrderPaid, ModuleConstants.EventNames.OrderStatusChanged, ModuleConstants.EventNames.PaymentPaid],
            saved.Select(x => x.Name));
        Assert.All(saved.Append(created), x => Assert.True(CustomerActivityEventNormalizer.IsWellFormed(x), x.EventId));
        Assert.Equal(saved.Select(x => x.EventId), savedAgain.Select(x => x.EventId));
        Assert.NotEqual(created.EventId, otherCreated.EventId);
        Assert.Equal(orderId, created.Subject);
        Assert.Equal("order_created:o-1", Assert.Single(_mapper.Map(Added(Order()), null)).EventId);
    }

    [Fact]
    public void StatusChange_GivesThePreviousAndTheNewStatus()
    {
        var changed = Assert.Single(_mapper.Map(Modified(Order(status: "Processing"), Order(status: "New")), null));

        Assert.Equal(ModuleConstants.EventNames.OrderStatusChanged, changed.Name);
        Assert.Equal($"order_status_changed:o-1:{_created.Ticks}", changed.EventId);
        Assert.Equal("Processing", changed.Properties[ModuleConstants.PropertyNames.Status]);
        Assert.Equal("New", changed.Properties[ModuleConstants.PropertyNames.PreviousStatus]);
        Assert.Equal("o-1", changed.Subject);
    }

    [Fact]
    public void StatusChange_KeyedByTheReplacedVersion_SoTheSameSaveRepeatsItsIdAndALaterOneDoesNot()
    {
        var first = Modified(Order(status: "Processing"), Order(status: "New"), modifiedAt: _created.AddMinutes(5));
        var back = Modified(Order(status: "New"), Order(status: "Processing"), modifiedAt: _created.AddMinutes(10));
        var again = Modified(Order(status: "Processing"), Order(status: "New"), modifiedAt: _created.AddMinutes(20));

        var firstId = Assert.Single(_mapper.Map(first, null)).EventId;
        var firstRepeatedId = Assert.Single(_mapper.Map(first, null)).EventId;
        var backId = Assert.Single(_mapper.Map(back, null)).EventId;
        var againId = Assert.Single(_mapper.Map(again, null)).EventId;

        Assert.Equal(firstId, firstRepeatedId);
        Assert.Equal(3, new[] { firstId, backId, againId }.Distinct().Count());
    }

    [Fact]
    public void StatusChange_OfAnOrderNeverModified_IsKeyedByItsCreation()
    {
        var old = Order(status: "New");
        old.ModifiedDate = null;

        var changed = Assert.Single(_mapper.Map(new GenericChangedEntry<CustomerOrder>(Order(status: "Processing"), old, EntryState.Modified), null));

        Assert.Equal($"order_status_changed:o-1:{_created.Ticks}", changed.EventId);
    }

    [Fact]
    public void CustomerCheckout_HasNoOperatorAndNoActor()
    {
        var created = Assert.Single(_mapper.Map(Added(Order()), TestPrincipals.SignedIn("user-1")));

        Assert.Equal("user-1", created.UserId);
        Assert.Null(created.OperatorUserId);
        Assert.False(created.Properties.ContainsKey(ModuleConstants.PropertyNames.ActorUserId));
    }

    [Fact]
    public void CheckoutOnBehalf_IsTheCustomersOrderWithTheOperatorOfTheToken()
    {
        var created = Assert.Single(_mapper.Map(Added(Order()), TestPrincipals.SignedIn("user-1", operatorUserId: "rep-1")));

        Assert.Equal("user-1", created.UserId);
        Assert.Equal("org-1", created.OrganizationId);
        Assert.Equal("rep-1", created.OperatorUserId);
        Assert.False(created.Properties.ContainsKey(ModuleConstants.PropertyNames.ActorUserId));
    }

    [Fact]
    public void BackOfficeSave_KeepsTheOrdersCustomerAndNoOperator_AndRecordsTheSavingUserAsActor()
    {
        var order = Order(customerId: "contact-1");
        var captured = Order(customerId: "contact-1", payments: [Payment("pay-1", PaymentStatus.Paid, 100m, "Card")]);

        var created = Assert.Single(_mapper.Map(Added(order), TestPrincipals.SignedIn("admin-1")));
        var capture = _mapper.Map(Modified(captured, order), TestPrincipals.SignedIn("admin-1"));

        Assert.Equal("contact-1", created.UserId);
        Assert.Null(created.OperatorUserId);
        Assert.Equal("admin-1", created.Properties[ModuleConstants.PropertyNames.ActorUserId]);
        Assert.All(capture, x => Assert.Null(x.OperatorUserId));
        Assert.All(capture, x => Assert.Equal("admin-1", x.Properties[ModuleConstants.PropertyNames.ActorUserId]));
        Assert.Equal([ModuleConstants.EventNames.OrderPaid, ModuleConstants.EventNames.PaymentPaid], capture.Select(x => x.Name));
    }

    [Fact]
    public void BackgroundJobOrSignedOutCaller_HasNoOperatorAndNoActor()
    {
        var byJob = Assert.Single(_mapper.Map(Added(Order()), null));
        var bySignedOut = Assert.Single(_mapper.Map(Added(Order(customerId: "contact-1")), TestPrincipals.SignedOut));

        Assert.Null(byJob.OperatorUserId);
        Assert.Null(bySignedOut.OperatorUserId);
        Assert.False(byJob.Properties.ContainsKey(ModuleConstants.PropertyNames.ActorUserId));
        Assert.False(bySignedOut.Properties.ContainsKey(ModuleConstants.PropertyNames.ActorUserId));
    }

    [Fact]
    public void BuildOverride_KeepsTheOperatorAndActorItSet()
    {
        var created = Assert.Single(new IntegrationMapper().Map(Added(Order()), TestPrincipals.SignedIn("admin-1", operatorUserId: "rep-1")));

        Assert.Equal("integration-operator", created.OperatorUserId);
        Assert.Equal("integration", created.Properties[ModuleConstants.PropertyNames.ActorUserId]);
    }

    [Fact]
    public async Task Handler_ReadsThePrincipalWhileTheSaveRuns_AndAJobHasNone()
    {
        var queued = new List<CustomerActivityEvent>();
        var queue = new Mock<ICustomerActivityEventQueue>();
        queue.Setup(x => x.Enqueue(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>())).Callback<IReadOnlyCollection<CustomerActivityEvent>>(queued.AddRange);
        var request = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = TestPrincipals.SignedIn("user-1", operatorUserId: "rep-1") } };
        var job = new HttpContextAccessor();

        await Handler(queue.Object, request).Handle(new OrderChangedEvent([Added(Order("o-1"))]));
        // The request is over by the time the queue writes: what it queued must already say who acted.
        request.HttpContext = null;
        await Handler(queue.Object, job).Handle(new OrderChangedEvent([Added(Order("o-2"))]));

        Assert.Equal("rep-1", queued.Single(x => x.Subject == "o-1").OperatorUserId);
        Assert.Null(queued.Single(x => x.Subject == "o-2").OperatorUserId);
    }

    [Fact]
    public async Task MapperAndServiceOfADependentModule_Win_AsItInitializesLater()
    {
        var queued = new List<CustomerActivityEvent>();
        var queue = new Mock<ICustomerActivityEventQueue>();
        queue.Setup(x => x.Enqueue(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>())).Callback<IReadOnlyCollection<CustomerActivityEvent>>(queued.AddRange);
        var services = new ServiceCollection();
        var module = new Module
        {
            ModuleInfo = new ManifestModuleInfo(),
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { ["DatabaseProvider"] = "SqlServer" }).Build(),
        };

        module.Initialize(services);
        RegisterDependentModule(services);

        services.AddSingleton(queue.Object);
        services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        var handler = services.BuildServiceProvider().GetRequiredService<OrderChangedEventHandler>();
        await handler.Handle(new OrderChangedEvent([Added(Order("o-child", parentId: "o-parent"))]));

        Assert.Equal(ModuleConstants.EventNames.OrderCreated, Assert.Single(queued).Name);
        Assert.Equal(typeof(OtherModuleService), services.Last(x => x.ServiceType == typeof(ICustomerActivityEventService)).ImplementationType);
    }

    private static void RegisterDependentModule(IServiceCollection services)
    {
        services.AddSingleton<OrderEventMapper, EveryOrderCountsMapper>();
        services.AddSingleton<ICustomerActivityEventService, OtherModuleService>();
    }

    private static OrderChangedEventHandler Handler(ICustomerActivityEventQueue queue, IHttpContextAccessor httpContextAccessor)
    {
        return new OrderChangedEventHandler(queue, new OrderEventMapper(), httpContextAccessor, NullLogger<OrderChangedEventHandler>.Instance);
    }

    private static GenericChangedEntry<CustomerOrder> Added(CustomerOrder order)
    {
        return new GenericChangedEntry<CustomerOrder>(order, EntryState.Added);
    }

    // The old entry is the version the save replaced, as the order service loads it before saving.
    private static GenericChangedEntry<CustomerOrder> Modified(CustomerOrder newOrder, CustomerOrder oldOrder, DateTime? modifiedAt = null)
    {
        oldOrder.ModifiedDate = modifiedAt ?? _created;

        return new GenericChangedEntry<CustomerOrder>(newOrder, oldOrder, EntryState.Modified);
    }

    private static PaymentIn Payment(string id, PaymentStatus status, decimal sum, string gatewayCode)
    {
        return new PaymentIn { Id = id, PaymentStatus = status, Sum = sum, GatewayCode = gatewayCode, Currency = "EUR" };
    }

    private static CustomerOrder Order(
        string id = "o-1",
        string parentId = null,
        string status = "New",
        string customerId = "user-1",
        decimal total = 100m,
        List<PaymentIn> payments = null)
    {
        return new CustomerOrder
        {
            Id = id,
            Number = $"CO-{id}",
            ParentOperationId = parentId,
            StoreId = "store-1",
            CustomerId = customerId,
            OrganizationId = "org-1",
            Currency = "EUR",
            Total = total,
            Status = status,
            CreatedDate = _created,
            InPayments = payments ?? [],
        };
    }

    /// <summary>What a module with its own idea of a sale does: here every order counts, a child order included.</summary>
    private sealed class EveryOrderCountsMapper : OrderEventMapper
    {
        protected override bool IsCounted(CustomerOrder order)
        {
            return !order.IsPrototype;
        }
    }

    /// <summary>A store where an order counts once confirmed, which happens on a later save.</summary>
    private sealed class CountedWhenConfirmedMapper : OrderEventMapper
    {
        protected override bool IsCounted(CustomerOrder order)
        {
            return base.IsCounted(order) && order.Status == "Confirmed";
        }
    }

    /// <summary>Orders saved by an integration, which names itself instead of the signed-in user.</summary>
    private sealed class IntegrationMapper : OrderEventMapper
    {
        protected override CustomerActivityEvent BuildOrderEvent(CustomerOrder order, string eventName)
        {
            var result = base.BuildOrderEvent(order, eventName);

            result.OperatorUserId = "integration-operator";
            result.Properties[ModuleConstants.PropertyNames.ActorUserId] = "integration";

            return result;
        }
    }

    private sealed class OtherModuleService : ICustomerActivityEventService
    {
        public Task<int> SaveChangesAsync(IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(0);
        }

        public Task<int> DeleteExpiredAsync(DateTime now, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(0);
        }
    }

    private static CustomerOrder BuildOrder(decimal paidSum = 0m)
    {
        return new CustomerOrder
        {
            Id = "o-1",
            Number = "CO-1",
            StoreId = "store-1",
            CustomerId = "user-1",
            CustomerName = "Jane Doe",
            OrganizationId = "org-1",
            OrganizationName = "Acme",
            Currency = "USD",
            Total = 100m,
            SubTotal = 90m,
            Status = "New",
            Items = new List<LineItem> { new LineItem { ProductId = "p-1", Sku = "SKU-1", Name = "Bolt", Quantity = 2 } },
            InPayments = paidSum > 0
                ? new List<PaymentIn> { new PaymentIn { GatewayCode = "Manual", Sum = paidSum, PaymentStatus = PaymentStatus.Paid } }
                : new List<PaymentIn>(),
        };
    }
}
