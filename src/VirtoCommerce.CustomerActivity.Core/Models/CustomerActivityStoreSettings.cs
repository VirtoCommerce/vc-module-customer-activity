using System;
using System.Collections.Generic;

namespace VirtoCommerce.CustomerActivity.Core.Models;

public class CustomerActivityStoreSettings
{
    /// <summary>The store's id as the platform spells it, whatever spelling the caller used to find it.</summary>
    public string StoreId { get; set; }

    public bool IsEnabled { get; set; }

    /// <summary>Whether browser events of signed-out visitors are kept. Server-side facts are kept either way.</summary>
    public bool CollectAnonymous { get; set; }

    public int RetentionDays { get; set; } = ModuleConstants.Settings.DefaultRetentionDays;

    /// <summary>Empty accepts every well-formed name.</summary>
    public ISet<string> AllowedEvents { get; set; } = new HashSet<string>();

    /// <summary>An event of a user with an email in one of these domains, or in a subdomain of one, is not stored.</summary>
    public ISet<string> ExcludedEmailDomains { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Events recorded in one of these organizations are stored as <see cref="ModuleConstants.SessionKinds.Internal"/>.</summary>
    public ISet<string> InternalOrganizationIds { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public bool Allows(string eventName)
    {
        return AllowedEvents.Count == 0 || AllowedEvents.Contains(eventName);
    }

    public bool IsExcludedEmail(string email)
    {
        var at = email?.LastIndexOf('@') ?? -1;

        if (ExcludedEmailDomains.Count == 0 || at <= 0)
        {
            return false;
        }

        var domain = email[(at + 1)..].Trim().TrimEnd('.');

        while (domain.Length > 0)
        {
            if (ExcludedEmailDomains.Contains(domain))
            {
                return true;
            }

            var dot = domain.IndexOf('.');
            domain = dot < 0 ? string.Empty : domain[(dot + 1)..];
        }

        return false;
    }

    public bool IsInternalOrganization(string organizationId)
    {
        return !string.IsNullOrEmpty(organizationId) && InternalOrganizationIds.Contains(organizationId);
    }
}
