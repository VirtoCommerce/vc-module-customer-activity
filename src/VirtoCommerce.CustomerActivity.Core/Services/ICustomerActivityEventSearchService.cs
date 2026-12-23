using System.Collections.Generic;
using System.Threading.Tasks;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.Platform.Core.GenericCrud;

namespace VirtoCommerce.CustomerActivity.Core.Services;

/// <summary>The read side for other modules. The criteria are applied as given: access rules are the caller's. Nothing is cached.</summary>
public interface ICustomerActivityEventSearchService : ISearchService<CustomerActivityEventSearchCriteria, CustomerActivityEventSearchResult, CustomerActivityEvent>
{
    /// <summary>Groups the matching events by subject; the criteria sort (by <see cref="CustomerActivitySubjectSummary"/> properties) and page the groups, the most frequent first by default.</summary>
    Task<IList<CustomerActivitySubjectSummary>> GetSubjectSummariesAsync(CustomerActivityEventSearchCriteria criteria);

    Task<IList<CustomerActivityNameCount>> GetNameCountsAsync(CustomerActivityEventSearchCriteria criteria);

    /// <summary>Every store's events after <paramref name="sequence"/> in order, 1,000 at most, up to the first one stored less than five minutes ago.</summary>
    Task<IList<CustomerActivityEvent>> GetEventsAfterAsync(long sequence, int take);
}
