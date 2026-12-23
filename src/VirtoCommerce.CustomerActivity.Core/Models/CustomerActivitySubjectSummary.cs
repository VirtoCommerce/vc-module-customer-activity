using System;

namespace VirtoCommerce.CustomerActivity.Core.Models;

/// <summary>One row of "what happened how often": a search term, a product, a page type.</summary>
public class CustomerActivitySubjectSummary
{
    public string Subject { get; set; }

    public int Count { get; set; }

    public DateTime LastOccurredDate { get; set; }

    /// <summary>The smallest value seen: zero for a search term that once found nothing.</summary>
    public decimal? MinValue { get; set; }

    public decimal? MaxValue { get; set; }
}
