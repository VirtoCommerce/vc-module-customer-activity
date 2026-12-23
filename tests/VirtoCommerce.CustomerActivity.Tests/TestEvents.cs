using System;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;

namespace VirtoCommerce.CustomerActivity.Tests;

public static class TestEvents
{
    public const string StoreId = "store-1";

    public static CustomerActivityEvent Browser(string eventId, string name = ModuleConstants.EventNames.Search, string userId = "user-1", DateTime? occurredDate = null)
    {
        return new CustomerActivityEvent
        {
            EventId = eventId,
            Source = ModuleConstants.Sources.Browser,
            Name = name,
            OccurredDate = occurredDate ?? DateTime.UtcNow,
            StoreId = StoreId,
            UserId = userId,
        };
    }

    public static CustomerActivityEvent Server(string eventId)
    {
        var result = Browser(eventId, "quote_requested");
        result.Source = ModuleConstants.Sources.Server;

        return result;
    }
}
