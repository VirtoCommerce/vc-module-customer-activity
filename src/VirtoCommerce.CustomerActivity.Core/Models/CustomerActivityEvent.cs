using System;
using System.Collections.Generic;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CustomerActivity.Core.Models;

public class CustomerActivityEvent : Entity
{
    /// <summary>Insert order, numbered by the database and set on events read back: the cursor of <see cref="Services.ICustomerActivityEventSearchService.GetEventsAfterAsync"/>.</summary>
    public long Sequence { get; set; }

    /// <summary>
    /// Assigned once by whoever produced the event and kept on every retry: a repeated delivery is the same event.
    /// </summary>
    public string EventId { get; set; }

    /// <summary>One of <see cref="ModuleConstants.Sources"/>.</summary>
    public string Source { get; set; }

    public string Name { get; set; }

    public int SchemaVersion { get; set; } = ModuleConstants.SchemaVersion;

    /// <summary>When the action happened (UTC). For a browser event this is the visitor's clock, bounded on receipt.</summary>
    public DateTime OccurredDate { get; set; }

    /// <summary>When the database inserted the row (UTC), by its own clock, on events read back; before the insert, the writing instance's time.</summary>
    public DateTime ReceivedDate { get; set; }

    public string StoreId { get; set; }

    /// <summary>The platform user id. Empty for a signed-out visitor, and for a member that has no account or several.</summary>
    public string UserId { get; set; }

    /// <summary>An email the server knows for the user when mapping the event (a sign-in's user name); checked against excluded domains, never stored.</summary>
    public string UserEmail { get; set; }

    /// <summary>A signed-out visitor's own id, as the browser reports it. Never trusted as an identity.</summary>
    public string AnonymousId { get; set; }

    /// <summary>The user's member: a contact, an employee or a vendor. Filled in on saving for a server event that names a user and no member.</summary>
    public string MemberId { get; set; }

    /// <summary>The organization the user acted for at the time of the action.</summary>
    public string OrganizationId { get; set; }

    /// <summary>Who acted on the user's behalf, when someone did.</summary>
    public string OperatorUserId { get; set; }

    /// <summary>One of <see cref="ModuleConstants.SessionKinds"/>.</summary>
    public string SessionKind { get; set; }

    public string SessionId { get; set; }

    /// <summary>What the event is about, on a plain column a report can group by: a search term, a product code, a page type, an order id.</summary>
    public string Subject { get; set; }

    /// <summary>The one number that goes with <see cref="Subject"/>: results found, quantity, order total.</summary>
    public decimal? Value { get; set; }

    /// <summary>Plain values (text, numbers, booleans, and lists or dictionaries of them), at most 16,384 characters as stored JSON.</summary>
    public IDictionary<string, object> Properties { get; set; } = new Dictionary<string, object>();

    /// <summary>Where and how the visitor was: page, referrer, campaign, device; at most 4,096 characters as stored JSON. Empty for server events.</summary>
    public IDictionary<string, object> Context { get; set; } = new Dictionary<string, object>();
}
