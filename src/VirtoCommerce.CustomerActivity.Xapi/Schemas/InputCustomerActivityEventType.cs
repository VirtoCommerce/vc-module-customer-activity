using GraphQL.Types;
using VirtoCommerce.CustomerActivity.Xapi.Models;
using VirtoCommerce.Xapi.Core.Schemas;

namespace VirtoCommerce.CustomerActivity.Xapi.Schemas;

public class InputCustomerActivityEventType : ExtendableInputObjectGraphType<CustomerActivityEventInput>
{
    public InputCustomerActivityEventType()
    {
        Field<NonNullGraphType<StringGraphType>>(nameof(CustomerActivityEventInput.Id))
            .Description("Assigned once by the sender and kept on every retry: an event delivered twice is stored once.");
        Field<NonNullGraphType<StringGraphType>>(nameof(CustomerActivityEventInput.Name));
        Field<NonNullGraphType<DateTimeGraphType>>(nameof(CustomerActivityEventInput.OccurredDate));
        Field<StringGraphType>(nameof(CustomerActivityEventInput.UserId))
            .Description("Who was signed in when the action happened; empty for a signed-out visitor. An event whose user or organization differs from the caller's token is dropped: the session changed between the action and the delivery.");
        Field<StringGraphType>(nameof(CustomerActivityEventInput.OrganizationId))
            .Description("The organization that was current when the action happened.");
        Field<StringGraphType>(nameof(CustomerActivityEventInput.Properties))
            .Description("A JSON object with the event's own properties.");
        Field<StringGraphType>(nameof(CustomerActivityEventInput.Context))
            .Description("A JSON object describing the page and the visit: url, referrer, campaign.");
    }
}
