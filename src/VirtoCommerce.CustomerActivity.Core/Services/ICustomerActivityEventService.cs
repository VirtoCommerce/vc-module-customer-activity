using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VirtoCommerce.CustomerActivity.Core.Models;

namespace VirtoCommerce.CustomerActivity.Core.Services;

/// <summary>Stores and deletes activity events at once; a request that must not wait hands them to <see cref="ICustomerActivityEventQueue"/>.</summary>
public interface ICustomerActivityEventService
{
    /// <summary>Stores the events their store accepts and returns how many were new: one already stored under the same source and event id is skipped.</summary>
    /// <param name="cancellationToken">Stops the database work; a batch already being committed is finished.</param>
    Task<int> SaveChangesAsync(IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken cancellationToken = default);

    /// <summary>Deletes the events past their store's retention and returns how many. A store that fails does not stop the others; the call then throws, naming it.</summary>
    Task<int> DeleteExpiredAsync(DateTime now, CancellationToken cancellationToken = default);
}
