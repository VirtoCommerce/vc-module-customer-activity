using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Xapi.Models;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CustomerActivity.Xapi.Commands;

public class PushCustomerActivityEventsCommandHandler(ICustomerActivityEventService customerActivityEventService)
    : IRequestHandler<PushCustomerActivityEventsCommand, int>
{
    public virtual Task<int> Handle(PushCustomerActivityEventsCommand request, CancellationToken cancellationToken)
    {
        var events = (request.Events ?? [])
            .Take(ModuleConstants.Limits.MaxBatchSize)
            .Where(x => x != null && IsSameSession(x, request))
            .Select(x => ToEvent(x, request))
            .Where(x => x != null)
            .ToArray();

        return customerActivityEventService.SaveChangesAsync(events);
    }

    // The session may have changed between the action and the delivery; the event would then be filed under another identity.
    protected virtual bool IsSameSession(CustomerActivityEventInput input, PushCustomerActivityEventsCommand request)
    {
        return NullIfEmpty(input.UserId) == request.UserId
            && NullIfEmpty(input.OrganizationId) == request.OrganizationId;
    }

    protected virtual CustomerActivityEvent ToEvent(CustomerActivityEventInput input, PushCustomerActivityEventsCommand request)
    {
        if (!TryParse(input.Properties, ModuleConstants.Limits.MaxPropertiesLength, out var properties)
            || !TryParse(input.Context, ModuleConstants.Limits.MaxContextLength, out var context))
        {
            return null;
        }

        var result = AbstractTypeFactory<CustomerActivityEvent>.TryCreateInstance();

        result.EventId = input.Id;
        result.Source = ModuleConstants.Sources.Browser;
        result.Name = input.Name;
        result.OccurredDate = input.OccurredDate.ToUniversalTime();
        result.StoreId = request.StoreId;
        result.UserId = request.UserId;
        result.AnonymousId = Limit(request.AnonymousId, ModuleConstants.Limits.MaxAnonymousIdLength);
        result.MemberId = request.MemberId;
        result.OrganizationId = request.OrganizationId;
        result.OperatorUserId = request.OperatorUserId;
        result.SessionId = Limit(request.SessionId, ModuleConstants.Limits.MaxSessionIdLength);
        result.Properties = properties;
        result.Context = context;

        return result;
    }

    // An event with a body that is too long or is not a JSON object is dropped whole: half an event misleads a report.
    private static bool TryParse(string json, int maxLength, out IDictionary<string, object> result)
    {
        result = new Dictionary<string, object>();

        if (string.IsNullOrWhiteSpace(json))
        {
            return true;
        }

        if (json.Length > maxLength)
        {
            return false;
        }

        try
        {
            result = JsonConvert.DeserializeObject<JObject>(json, _parseSettings)?.ToObject<Dictionary<string, object>>();

            return result != null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // A property that looks like a date is still the text that was sent.
    private static readonly JsonSerializerSettings _parseSettings = new() { DateParseHandling = DateParseHandling.None };

    private static string Limit(string value, int maxLength)
    {
        return string.IsNullOrEmpty(value) || value.Length > maxLength ? null : value;
    }

    private static string NullIfEmpty(string value)
    {
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
