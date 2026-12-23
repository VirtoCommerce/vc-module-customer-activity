using System;
using VirtoCommerce.CustomerActivity.Core.Models;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

public static class EventAssert
{
    private static readonly string[] _personalDataKeyFragments = ["name", "email", "address", "phone"];

    public static void HasNoPersonalData(CustomerActivityEvent activityEvent)
    {
        foreach (var key in activityEvent.Properties.Keys)
        {
            Assert.DoesNotContain(_personalDataKeyFragments, fragment => key.Contains(fragment, StringComparison.OrdinalIgnoreCase));
        }
    }
}
