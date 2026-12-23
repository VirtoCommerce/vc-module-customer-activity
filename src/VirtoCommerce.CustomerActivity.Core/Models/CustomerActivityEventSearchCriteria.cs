using System;
using System.Collections.Generic;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CustomerActivity.Core.Models;

public class CustomerActivityEventSearchCriteria : SearchCriteriaBase
{
    public string StoreId { get; set; }

    public IList<string> Names { get; set; } = [];

    public IList<string> OrganizationIds { get; set; } = [];

    public IList<string> UserIds { get; set; } = [];

    /// <summary>Rows of these users are left out. A row with no user, such as a signed-out visitor's, is none of them and is kept.</summary>
    public IList<string> ExcludedUserIds { get; set; } = [];

    /// <summary>All rows of these members, an order that names no user included: one created in the admin for a contact with no account or several.</summary>
    public IList<string> MemberIds { get; set; } = [];

    /// <summary>Rows of these members are left out. A row with no member is none of them and is kept, as with <see cref="ExcludedUserIds"/>.</summary>
    public IList<string> ExcludedMemberIds { get; set; } = [];

    /// <summary>Any of <see cref="ModuleConstants.SessionKinds"/>; empty keeps every kind.</summary>
    public IList<string> SessionKinds { get; set; } = [];

    public string Source { get; set; }

    public string Subject { get; set; }

    /// <summary>Only rows that have a subject: a search without a term or a view without a product says nothing in a grouped report.</summary>
    public bool WithSubjectOnly { get; set; }

    public DateTime? StartDate { get; set; }

    public DateTime? EndDate { get; set; }
}
