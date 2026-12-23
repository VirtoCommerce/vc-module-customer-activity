using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Services;
using VirtoCommerce.Platform.Core.Security.Events;

namespace VirtoCommerce.CustomerActivity.Data.Handlers;

public class UserChangedEventHandler(ICustomerActivityEventQueue queue, UserEventMapper mapper, ILogger<UserChangedEventHandler> logger)
    : CustomerActivityEventHandlerBase<UserChangedEvent>(queue, logger)
{
    protected override IEnumerable<CustomerActivityEvent> Map(UserChangedEvent message)
    {
        return message.ChangedEntries.SelectMany(mapper.MapRegistered);
    }
}
