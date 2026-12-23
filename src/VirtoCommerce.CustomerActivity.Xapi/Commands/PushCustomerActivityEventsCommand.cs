using System.Collections.Generic;
using VirtoCommerce.CustomerActivity.Xapi.Models;
using VirtoCommerce.Xapi.Core.Infrastructure;

namespace VirtoCommerce.CustomerActivity.Xapi.Commands;

public class PushCustomerActivityEventsCommand : ICommand<int>
{
    public string StoreId { get; set; }

    public string SessionId { get; set; }

    public string AnonymousId { get; set; }

    public IList<CustomerActivityEventInput> Events { get; set; } = [];

    // Everything below is stamped from the token by the builder and is never part of the input type.

    public string UserId { get; set; }

    public string MemberId { get; set; }

    public string OrganizationId { get; set; }

    public string OperatorUserId { get; set; }
}
