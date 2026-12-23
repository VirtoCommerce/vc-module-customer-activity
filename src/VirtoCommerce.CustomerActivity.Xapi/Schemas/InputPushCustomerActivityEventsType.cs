using GraphQL.Types;
using VirtoCommerce.CustomerActivity.Xapi.Commands;
using VirtoCommerce.Xapi.Core.Schemas;

namespace VirtoCommerce.CustomerActivity.Xapi.Schemas;

public class InputPushCustomerActivityEventsType : ExtendableInputObjectGraphType<PushCustomerActivityEventsCommand>
{
    public InputPushCustomerActivityEventsType()
    {
        Field<NonNullGraphType<StringGraphType>>(nameof(PushCustomerActivityEventsCommand.StoreId));
        Field<StringGraphType>(nameof(PushCustomerActivityEventsCommand.SessionId))
            .Description("The browser session the events belong to.");
        Field<StringGraphType>(nameof(PushCustomerActivityEventsCommand.AnonymousId))
            .Description("The visitor's own id while signed out. Stored as reported, never used as an identity.");
        Field<NonNullGraphType<ListGraphType<NonNullGraphType<InputCustomerActivityEventType>>>>(nameof(PushCustomerActivityEventsCommand.Events))
            .Description("At most 50 events; the rest of a longer batch is ignored.");
    }
}
