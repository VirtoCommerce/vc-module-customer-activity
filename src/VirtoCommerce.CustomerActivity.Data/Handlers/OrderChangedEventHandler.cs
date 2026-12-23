using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Services;
using VirtoCommerce.OrdersModule.Core.Events;

namespace VirtoCommerce.CustomerActivity.Data.Handlers;

public class OrderChangedEventHandler(
    ICustomerActivityEventQueue queue,
    OrderEventMapper mapper,
    IHttpContextAccessor httpContextAccessor,
    ILogger<OrderChangedEventHandler> logger)
    : CustomerActivityEventHandlerBase<OrderChangedEvent>(queue, logger)
{
    // Read now, inside the request that saved the order: the queue stores the events after the request is gone.
    protected override IEnumerable<CustomerActivityEvent> Map(OrderChangedEvent message)
    {
        var principal = httpContextAccessor.HttpContext?.User;

        return message.ChangedEntries.SelectMany(x => mapper.Map(x, principal));
    }
}
