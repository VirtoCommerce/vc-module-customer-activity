using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Extensions;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Data.Extensions;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Events;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CustomerActivity.Data.Services;

/// <summary>Registered in DI, so another module can register a derived class to change what an order save records.</summary>
public class OrderEventMapper
{
    private const int DefaultMaxListedItems = 50;

    /// <param name="principal">Who made the save; null outside a request, as in a background job.</param>
    public virtual IList<CustomerActivityEvent> Map(GenericChangedEntry<CustomerOrder> changedEntry, ClaimsPrincipal principal)
    {
        var order = changedEntry?.NewEntry;

        // An imported or API-created order without a store belongs to no store's activity.
        if (order == null || string.IsNullOrEmpty(order.StoreId))
        {
            return [];
        }

        var events = MapOrderEvents(changedEntry).Concat(MapPaymentEvents(changedEntry)).ToList();

        if (events.Count == 0)
        {
            return events;
        }

        var operatorUserId = GetOperatorUserId(principal);
        var actorUserId = GetActorUserId(order, principal);

        // Fills in only what the event does not say yet, so a Build* override keeps the last word.
        foreach (var activityEvent in events)
        {
            activityEvent.OperatorUserId ??= operatorUserId;

            if (!string.IsNullOrEmpty(actorUserId))
            {
                activityEvent.Properties ??= new Dictionary<string, object>();
                activityEvent.Properties.TryAdd(ModuleConstants.PropertyNames.ActorUserId, actorUserId);
            }
        }

        return events;
    }

    protected virtual IEnumerable<CustomerActivityEvent> MapOrderEvents(GenericChangedEntry<CustomerOrder> changedEntry)
    {
        var order = changedEntry.NewEntry;
        var oldOrder = changedEntry.OldEntry;

        if (changedEntry.EntryState == EntryState.Added)
        {
            return IsCounted(order) ? MapCountedOrderEvents(order) : [];
        }

        if (changedEntry.EntryState != EntryState.Modified || oldOrder == null)
        {
            return [];
        }

        // Both ways, so whether an order counts now follows from its events alone.
        return (IsCounted(oldOrder), IsCounted(order)) switch
        {
            (true, false) => [BuildVersionedOrderEvent(order, oldOrder, ModuleConstants.EventNames.OrderWithdrawn)],
            (false, true) => MapRestoredOrderEvents(order, oldOrder),
            (true, true) => MapOrderChanges(order, oldOrder),
            _ => [],
        };
    }

    private IEnumerable<CustomerActivityEvent> MapRestoredOrderEvents(CustomerOrder order, CustomerOrder oldOrder)
    {
        foreach (var activityEvent in MapCountedOrderEvents(order))
        {
            yield return activityEvent;
        }

        yield return BuildVersionedOrderEvent(order, oldOrder, ModuleConstants.EventNames.OrderRestored);
    }

    private IEnumerable<CustomerActivityEvent> MapOrderChanges(CustomerOrder order, CustomerOrder oldOrder)
    {
        // The crossing only: a later payment or an edited amount on a covered order is not a second payment of it.
        if (!IsFullyPaid(oldOrder) && IsFullyPaid(order))
        {
            yield return BuildOrderEvent(order, ModuleConstants.EventNames.OrderPaid);
        }

        if (!oldOrder.IsCancelled && order.IsCancelled)
        {
            yield return BuildOrderEvent(order, ModuleConstants.EventNames.OrderCancelled);
        }

        if (!string.Equals(oldOrder.Status ?? string.Empty, order.Status ?? string.Empty, StringComparison.Ordinal))
        {
            yield return BuildStatusChangedEvent(order, oldOrder);
        }
    }

    /// <summary>What an order that starts to count gives: on creation, or on a later save that makes it count.</summary>
    protected virtual IEnumerable<CustomerActivityEvent> MapCountedOrderEvents(CustomerOrder order)
    {
        yield return BuildOrderEvent(order, ModuleConstants.EventNames.OrderCreated);

        if (IsFullyPaid(order))
        {
            yield return BuildOrderEvent(order, ModuleConstants.EventNames.OrderPaid);
        }

        if (order.IsCancelled)
        {
            yield return BuildOrderEvent(order, ModuleConstants.EventNames.OrderCancelled);
        }
    }

    // Every order's payments, a child order's included: a payment can sit on either.
    protected virtual IEnumerable<CustomerActivityEvent> MapPaymentEvents(GenericChangedEntry<CustomerOrder> changedEntry)
    {
        var order = changedEntry.NewEntry;

        if (order.IsPrototype || order.InPayments == null || !TryGetOldPayments(changedEntry, out var oldPayments))
        {
            return [];
        }

        return order.InPayments
            .Where(x => !string.IsNullOrEmpty(x.Id) && IsPaid(x) && !oldPayments.Any(old => old.Id == x.Id && IsPaid(old)))
            .Select(x => BuildPaymentEvent(order, x))
            .ToList();
    }

    /// <returns>Whether the save can make a payment paid: an order was added or changed.</returns>
    private static bool TryGetOldPayments(GenericChangedEntry<CustomerOrder> changedEntry, out ICollection<PaymentIn> oldPayments)
    {
        oldPayments = [];

        if (changedEntry.EntryState == EntryState.Added)
        {
            return true;
        }

        if (changedEntry.EntryState != EntryState.Modified || changedEntry.OldEntry == null)
        {
            return false;
        }

        // A prototype's payments gave nothing, so they count as new once it is a prototype no more.
        if (!changedEntry.OldEntry.IsPrototype && changedEntry.OldEntry.InPayments != null)
        {
            oldPayments = changedEntry.OldEntry.InPayments;
        }

        return true;
    }

    /// <summary>A sale: an order without a parent that is not a prototype. Its child orders are parts of the same sale.</summary>
    protected virtual bool IsCounted(CustomerOrder order)
    {
        return string.IsNullOrEmpty(order.ParentOperationId) && !order.IsPrototype;
    }

    // Paid payments against the total, never the editable Status string; a zero total has nothing to pay.
    protected virtual bool IsFullyPaid(CustomerOrder order)
    {
        return order.Total > 0 && order.Total <= (order.InPayments?.Where(IsPaid).Sum(x => x.Sum) ?? 0m);
    }

    protected virtual bool IsPaid(PaymentIn payment)
    {
        return payment.PaymentStatus == PaymentStatus.Paid;
    }

    /// <summary>The operator of a session on someone's behalf, as the token's operator claim names them; the same rule as for browser events.</summary>
    protected virtual string GetOperatorUserId(ClaimsPrincipal principal)
    {
        return principal.GetOperatorUserId();
    }

    /// <summary>A signed-in user other than the order's customer who saved it, such as a back-office user.</summary>
    protected virtual string GetActorUserId(CustomerOrder order, ClaimsPrincipal principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var userId = principal.GetUserId();

        return string.IsNullOrEmpty(userId) || userId == order.CustomerId || IsCustomersAccount(order, principal) ? null : userId;
    }

    // An order created in the admin has a contact as its customer; that contact's account names it as the token's member.
    private static bool IsCustomersAccount(CustomerOrder order, ClaimsPrincipal principal)
    {
        var memberId = principal.FindFirstValue(PlatformConstants.Security.Claims.MemberIdClaimType);

        return !string.IsNullOrEmpty(memberId) && memberId == order.CustomerId;
    }

    protected virtual CustomerActivityEvent BuildStatusChangedEvent(CustomerOrder order, CustomerOrder oldOrder)
    {
        var result = BuildVersionedOrderEvent(order, oldOrder, ModuleConstants.EventNames.OrderStatusChanged);

        if (!string.IsNullOrEmpty(oldOrder.Status))
        {
            result.Properties[ModuleConstants.PropertyNames.PreviousStatus] = oldOrder.Status;
        }

        return result;
    }

    // Keyed by the replaced version: the same when a handler runs twice for one save, new for every later save.
    protected virtual CustomerActivityEvent BuildVersionedOrderEvent(CustomerOrder order, CustomerOrder oldOrder, string eventName)
    {
        var replacedVersion = oldOrder.ModifiedDate ?? oldOrder.CreatedDate;
        var result = BuildOrderEvent(order, eventName);

        result.EventId = EventIds.Compose(eventName, order.Id, replacedVersion.Ticks.ToString(CultureInfo.InvariantCulture));

        return result;
    }

    // 50 ids and SKUs at the order module's 128 characters take about 13,100 of the 16,384; the order keeps every line.
    protected virtual int MaxListedItems => DefaultMaxListedItems;

    protected virtual CustomerActivityEvent BuildOrderEvent(CustomerOrder order, string eventName)
    {
        var items = order.Items ?? new List<LineItem>();
        var listed = items.Take(MaxListedItems).ToList();

        // One such fact per order, so the order id makes the event id and a handler that runs twice stores it once.
        var result = CreateEvent(order, eventName, EventIds.Compose(eventName, order.Id));

        result.Subject = order.Id;
        result.Value = order.Total;
        result.Properties = new Dictionary<string, object>()
            .With(ModuleConstants.PropertyNames.OrderId, order.Id)
            .With(ModuleConstants.PropertyNames.OrderNumber, order.Number)
            .With(ModuleConstants.PropertyNames.Currency, order.Currency)
            .With(ModuleConstants.PropertyNames.Total, order.Total)
            .With(ModuleConstants.PropertyNames.SubTotal, order.SubTotal)
            .With(ModuleConstants.PropertyNames.ItemsCount, items.Count)
            .With(ModuleConstants.PropertyNames.Quantity, items.Sum(x => x.Quantity))
            .With(ModuleConstants.PropertyNames.ItemIds, listed.Select(x => x.ProductId).Where(x => !string.IsNullOrEmpty(x)).ToArray())
            .With(ModuleConstants.PropertyNames.ItemSkus, listed.Select(x => x.Sku).Where(x => !string.IsNullOrEmpty(x)).ToArray())
            .With(ModuleConstants.PropertyNames.ItemsTruncated, listed.Count < items.Count ? true : null)
            .With(ModuleConstants.PropertyNames.Status, order.Status)
            .With(ModuleConstants.PropertyNames.PaymentMethods, order.InPayments?.Select(x => x.GatewayCode).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToArray());

        return result;
    }

    protected virtual CustomerActivityEvent BuildPaymentEvent(CustomerOrder order, PaymentIn payment)
    {
        // A payment becomes paid once, so its id makes the event id.
        var result = CreateEvent(order, ModuleConstants.EventNames.PaymentPaid, EventIds.Compose(ModuleConstants.EventNames.PaymentPaid, payment.Id));

        result.Subject = order.Id;
        result.Value = payment.Sum;
        result.Properties = new Dictionary<string, object>()
            .With(ModuleConstants.PropertyNames.PaymentId, payment.Id)
            .With(ModuleConstants.PropertyNames.OrderId, order.Id)
            .With(ModuleConstants.PropertyNames.OrderNumber, order.Number)
            .With(ModuleConstants.PropertyNames.ParentOrderId, order.ParentOperationId)
            .With(ModuleConstants.PropertyNames.GatewayCode, payment.GatewayCode)
            .With(ModuleConstants.PropertyNames.Currency, payment.Currency ?? order.Currency);

        return result;
    }

    protected virtual CustomerActivityEvent CreateEvent(CustomerOrder order, string eventName, string eventId)
    {
        var isAnonymous = order.IsAnonymous || string.IsNullOrEmpty(order.CustomerId);
        var result = AbstractTypeFactory<CustomerActivityEvent>.TryCreateInstance();

        result.EventId = eventId;
        result.Source = ModuleConstants.Sources.Server;
        result.Name = eventName;
        result.OccurredDate = DateTime.UtcNow;
        result.StoreId = order.StoreId;
        // A contact's id for an order created in the admin; the service tells it from a user's and moves it to MemberId.
        result.UserId = isAnonymous ? null : order.CustomerId;
        // The platform's guest id, the owner of the guest's cart: not the id the storefront tracker gives a visitor.
        result.AnonymousId = isAnonymous ? order.CustomerId : null;
        result.OrganizationId = isAnonymous ? null : order.OrganizationId;

        return result;
    }
}
