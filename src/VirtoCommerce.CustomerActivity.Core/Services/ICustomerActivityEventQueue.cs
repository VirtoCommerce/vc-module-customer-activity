using System.Collections.Generic;
using VirtoCommerce.CustomerActivity.Core.Models;

namespace VirtoCommerce.CustomerActivity.Core.Services;

/// <summary>A module's server events, stored in the background so a request never waits; <see cref="ICustomerActivityEventService"/> stores them at once.</summary>
public interface ICustomerActivityEventQueue
{
    /// <summary>Never blocks or throws; what does not fit is dropped and logged. Pass a new object per event and leave it to the queue.</summary>
    void Enqueue(IReadOnlyCollection<CustomerActivityEvent> events);
}
