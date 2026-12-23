using System;

namespace VirtoCommerce.CustomerActivity.Core.Models;

public class CustomerActivityNameCount
{
    public string Name { get; set; }

    public int Count { get; set; }

    public DateTime LastOccurredDate { get; set; }
}
