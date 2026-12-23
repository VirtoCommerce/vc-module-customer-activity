using System;

namespace VirtoCommerce.CustomerActivity.Xapi.Models;

public class CustomerActivityEventInput
{
    public string Id { get; set; }

    public string Name { get; set; }

    public DateTime OccurredDate { get; set; }

    /// <summary>Who the browser believed was signed in when the action happened. Compared with the token, never stored.</summary>
    public string UserId { get; set; }

    /// <summary>The organization the browser believed was current when the action happened. Compared with the token, never stored.</summary>
    public string OrganizationId { get; set; }

    public string Properties { get; set; }

    public string Context { get; set; }
}
