using System.Collections.Generic;
using System.Threading.Tasks;
using VirtoCommerce.CustomerActivity.Core.Models;

namespace VirtoCommerce.CustomerActivity.Core.Services;

/// <summary>An installation's rule on which finished events are stored; register it as a singleton. Filters run in registration order.</summary>
public interface ICustomerActivityEventAcceptanceFilter
{
    /// <returns>The events to store, taken from <paramref name="events"/>; throwing or returning null drops them all.</returns>
    Task<IReadOnlyCollection<CustomerActivityEvent>> FilterAsync(IReadOnlyCollection<CustomerActivityEvent> events);
}
