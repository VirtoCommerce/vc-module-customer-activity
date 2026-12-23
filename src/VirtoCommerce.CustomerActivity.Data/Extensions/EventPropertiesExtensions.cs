using System.Collections.Generic;

namespace VirtoCommerce.CustomerActivity.Data.Extensions;

internal static class EventPropertiesExtensions
{
    /// <summary>Skips empty values so an absent fact is absent, not <c>null</c>, in the stored event.</summary>
    public static Dictionary<string, object> With(this Dictionary<string, object> properties, string name, object value)
    {
        if (value == null || (value is string text && string.IsNullOrEmpty(text)))
        {
            return properties;
        }

        properties[name] = value;

        return properties;
    }
}
