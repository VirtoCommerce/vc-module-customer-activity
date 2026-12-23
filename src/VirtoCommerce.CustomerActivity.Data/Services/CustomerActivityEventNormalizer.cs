using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Data.Models;

namespace VirtoCommerce.CustomerActivity.Data.Services;

public static partial class CustomerActivityEventNormalizer
{
    private static readonly TimeSpan _maxClockLead = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _maxClockLag = TimeSpan.FromDays(1);

    private static readonly string[] _sources = [ModuleConstants.Sources.Browser, ModuleConstants.Sources.Server];

    // By event name: what the event is about, and the property that is its one number. An event may have neither.
    private static readonly Dictionary<string, (Func<JObject, string> GetSubject, string ValueProperty)> _subjectsAndValues = new()
    {
        [ModuleConstants.EventNames.Search] = (GetSearchTerm, ModuleConstants.PropertyNames.ItemsCount),
        [ModuleConstants.EventNames.ViewSearchResults] = (GetSearchTerm, ModuleConstants.PropertyNames.ResultsCount),
        [ModuleConstants.EventNames.ViewItem] = (GetFirstItemId, ModuleConstants.PropertyNames.Value),
        [ModuleConstants.EventNames.SelectItem] = (GetFirstItemId, ModuleConstants.PropertyNames.Value),
        [ModuleConstants.EventNames.AddToCart] = (GetFirstItemId, ModuleConstants.PropertyNames.Value),
        [ModuleConstants.EventNames.RemoveFromCart] = (GetFirstItemId, ModuleConstants.PropertyNames.Value),
        [ModuleConstants.EventNames.UpdateCartItem] = (x => GetString(x, ModuleConstants.PropertyNames.ItemId), ModuleConstants.PropertyNames.NewQuantity),
        [ModuleConstants.EventNames.ClearCart] = (null, ModuleConstants.PropertyNames.Value),
        [ModuleConstants.EventNames.BeginCheckout] = (null, ModuleConstants.PropertyNames.Value),
        [ModuleConstants.EventNames.CampaignDetails] = (x => GetString(x, ModuleConstants.PropertyNames.Source), null),
        [ModuleConstants.EventNames.PageView] = (x => GetString(x, ModuleConstants.PropertyNames.PageType), null),
    };

    public static bool IsWellFormed(CustomerActivityEvent activityEvent)
    {
        if (activityEvent == null || string.IsNullOrEmpty(activityEvent.StoreId))
        {
            return false;
        }

        return IsValidEventId(activityEvent.EventId)
            && _sources.Contains(activityEvent.Source)
            && IsValidName(activityEvent.Name);
    }

    private static bool IsValidEventId(string eventId)
    {
        return !string.IsNullOrEmpty(eventId) && eventId.Length <= ModuleConstants.Limits.MaxEventIdLength && IsStorable(eventId);
    }

    /// <summary>A lower-case letter and up to 62 more lower-case letters, digits or underscores, after an optional <c>$</c>.</summary>
    public static bool IsValidName(string name)
    {
        return !string.IsNullOrEmpty(name) && EventNameRegex().IsMatch(name);
    }

    /// <returns>Whether the properties and the context, as they will be stored, fit <see cref="ModuleConstants.Limits"/>.</returns>
    public static bool Normalize(CustomerActivityEvent activityEvent, DateTime receivedDate)
    {
        activityEvent.ReceivedDate = receivedDate;
        activityEvent.OccurredDate = BoundOccurredDate(activityEvent.OccurredDate, receivedDate);
        activityEvent.SessionKind = GetSessionKind(activityEvent);
        activityEvent.SessionId = IsStorable(activityEvent.SessionId) ? activityEvent.SessionId : null;
        activityEvent.AnonymousId = IsStorable(activityEvent.AnonymousId) ? activityEvent.AnonymousId : null;
        activityEvent.Properties = MakeStorable(activityEvent.Properties, out var properties, out var propertiesLength);
        activityEvent.Context = MakeStorable(activityEvent.Context, out _, out var contextLength);

        if (activityEvent.Subject == null && properties != null)
        {
            SetSubjectAndValue(activityEvent, properties);
        }

        activityEvent.Subject = Truncate(RemoveUnstorableCharacters(activityEvent.Subject)?.Trim(), ModuleConstants.Limits.MaxSubjectLength);
        activityEvent.Value = Bound(activityEvent.Value);

        return propertiesLength <= ModuleConstants.Limits.MaxPropertiesLength && contextLength <= ModuleConstants.Limits.MaxContextLength;
    }

    // A copy shaped as a reader gets the row back, plain values at the top and tokens below, so filters see the same.
    private static IDictionary<string, object> MakeStorable(IDictionary<string, object> values, out JObject json, out int length)
    {
        if (values == null || values.Count == 0)
        {
            json = null;
            length = 0;

            return values;
        }

        var text = JsonConvert.SerializeObject(values);
        json = JsonConvert.DeserializeObject<JObject>(text, CustomerActivityEventEntity.ReadSettings);

        if (RemoveUnstorableCharacters(json))
        {
            text = json.ToString(Formatting.None);
        }

        length = text.Length;

        return json.Properties().ToDictionary(x => x.Name, x => x.Value is JValue value ? value.Value : x.Value);
    }

    private static bool RemoveUnstorableCharacters(JToken token)
    {
        switch (token)
        {
            case JObject json:
                var changed = false;

                foreach (var property in json.Properties().ToList())
                {
                    changed |= RemoveUnstorableCharacters(property.Value);

                    if (IsStorable(property.Name))
                    {
                        continue;
                    }

                    changed = true;

                    var name = RemoveUnstorableCharacters(property.Name);

                    // A clean key keeps its value; of two dirty keys that clean to the same one, the first wins.
                    if (json.ContainsKey(name))
                    {
                        property.Remove();
                    }
                    else
                    {
                        property.Replace(new JProperty(name, property.Value));
                    }
                }

                return changed;
            case JArray array:
                var itemChanged = false;

                foreach (var item in array)
                {
                    itemChanged |= RemoveUnstorableCharacters(item);
                }

                return itemChanged;
            case JValue { Value: string text } value when !IsStorable(text):
                value.Value = RemoveUnstorableCharacters(text);
                return true;
            default:
                return false;
        }
    }

    // A visitor's clock can be years off; the moment of receipt is off by seconds.
    private static DateTime BoundOccurredDate(DateTime occurredDate, DateTime receivedDate)
    {
        var utc = occurredDate.Kind == DateTimeKind.Utc ? occurredDate : occurredDate.ToUniversalTime();

        return utc == default || utc > receivedDate + _maxClockLead || utc < receivedDate - _maxClockLag
            ? receivedDate
            : utc;
    }

    // Impersonated over internal over self: someone acting on a customer's behalf is that, whoever the customer is.
    private static string GetSessionKind(CustomerActivityEvent activityEvent)
    {
        if (!string.IsNullOrEmpty(activityEvent.OperatorUserId))
        {
            return ModuleConstants.SessionKinds.Impersonated;
        }

        // An order created in the admin for a contact with no single account names the member alone.
        if (string.IsNullOrEmpty(activityEvent.UserId) && string.IsNullOrEmpty(activityEvent.MemberId))
        {
            return ModuleConstants.SessionKinds.Anonymous;
        }

        // Only the service knows the store's internal organizations; it marks the event before normalizing it.
        return activityEvent.SessionKind == ModuleConstants.SessionKinds.Internal
            ? ModuleConstants.SessionKinds.Internal
            : ModuleConstants.SessionKinds.Self;
    }

    private static void SetSubjectAndValue(CustomerActivityEvent activityEvent, JObject properties)
    {
        if (activityEvent.Name == null || !_subjectsAndValues.TryGetValue(activityEvent.Name, out var source))
        {
            return;
        }

        activityEvent.Subject = source.GetSubject?.Invoke(properties);

        if (source.ValueProperty != null)
        {
            activityEvent.Value ??= GetNumber(properties, source.ValueProperty);
        }
    }

    // Lower-cased so "Bolt" and "bolt" are one term in a report; the typed spelling stays in the properties.
    private static string GetSearchTerm(JObject properties)
    {
        return GetString(properties, ModuleConstants.PropertyNames.SearchTerm)?.Trim().ToLowerInvariant();
    }

    // Only a single-item event has one product to be about; a bulk add is about none in particular.
    private static string GetFirstItemId(JObject properties)
    {
        return properties[ModuleConstants.PropertyNames.Items] is JArray { Count: 1 } items && items[0] is JObject item
            ? GetString(item, ModuleConstants.PropertyNames.ItemId)
            : null;
    }

    private static string GetString(JObject properties, string name)
    {
        return properties[name] is JValue { Value: not null } value ? Convert.ToString(value.Value, CultureInfo.InvariantCulture) : null;
    }

    // A number too large for decimal, NaN or an infinity is a number in JSON and a failure here.
    private static decimal? GetNumber(JObject properties, string name)
    {
        if (properties[name] is not JValue { Type: JTokenType.Integer or JTokenType.Float } value)
        {
            return null;
        }

        try
        {
            return Convert.ToDecimal(value.Value, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is OverflowException or InvalidCastException or FormatException)
        {
            return null;
        }
    }

    private static decimal? Bound(decimal? value)
    {
        return value is { } number && Math.Abs(number) <= ModuleConstants.Limits.MaxValue ? Math.Round(number, ModuleConstants.Limits.ValueScale) : null;
    }

    /// <summary>The text without what PostgreSQL cannot hold: NUL characters and halves of surrogate pairs.</summary>
    public static string RemoveUnstorableCharacters(string value)
    {
        if (IsStorable(value))
        {
            return value;
        }

        var result = new StringBuilder(value.Length);

        for (var i = 0; i < value.Length; i++)
        {
            var current = value[i];

            if (char.IsHighSurrogate(current) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                result.Append(current).Append(value[++i]);
            }
            else if (current != '\0' && !char.IsSurrogate(current))
            {
                result.Append(current);
            }
        }

        return result.ToString();
    }

    /// <summary>Text PostgreSQL can hold: it refuses a NUL character and half of a surrogate pair.</summary>
    public static bool IsStorable(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var current = value[i];

            if (current == '\0' || char.IsLowSurrogate(current))
            {
                return false;
            }

            if (char.IsHighSurrogate(current) && (++i == value.Length || !char.IsLowSurrogate(value[i])))
            {
                return false;
            }
        }

        return true;
    }

    private static string Truncate(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (value.Length <= maxLength)
        {
            return value;
        }

        // Not through the middle of a surrogate pair.
        return char.IsHighSurrogate(value[maxLength - 1]) ? value[..(maxLength - 1)] : value[..maxLength];
    }

    [GeneratedRegex(@"^\$?[a-z][a-z0-9_]{0,62}\z")]
    private static partial Regex EventNameRegex();
}
