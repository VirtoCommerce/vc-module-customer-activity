using System;
using System.Security.Cryptography;
using System.Text;

namespace VirtoCommerce.CustomerActivity.Data.Services;

/// <summary>Event ids composed from what makes the fact unique, so a handler that runs twice gives the same id.</summary>
public static class EventIds
{
    public const int MaxLength = 128;

    /// <summary><c>{eventName}:{entityId}[:{version}]</c>, with the SHA-256 of an entity id too long to fit, so the event is not dropped as malformed.</summary>
    public static string Compose(string eventName, string entityId, string version = null)
    {
        var result = Join(eventName, entityId, version);

        return result.Length <= MaxLength
            ? result
            : Join(eventName, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entityId ?? string.Empty))), version);
    }

    private static string Join(string eventName, string entityId, string version)
    {
        return version == null ? $"{eventName}:{entityId}" : $"{eventName}:{entityId}:{version}";
    }
}
