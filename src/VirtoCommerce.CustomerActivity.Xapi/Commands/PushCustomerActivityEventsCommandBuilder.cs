using System.Security.Claims;
using System.Threading.Tasks;
using GraphQL;
using GraphQL.Types;
using Microsoft.AspNetCore.Authorization;
using VirtoCommerce.CustomerActivity.Core.Extensions;
using VirtoCommerce.CustomerActivity.Xapi.Schemas;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Xapi.Core.BaseQueries;
using VirtoCommerce.Xapi.Core.Extensions;

namespace VirtoCommerce.CustomerActivity.Xapi.Commands;

public class PushCustomerActivityEventsCommandBuilder(IAuthorizationService authorizationService)
    : CommandBuilder<PushCustomerActivityEventsCommand, int, InputPushCustomerActivityEventsType, IntGraphType>(authorizationService)
{
    protected override string Name => "pushCustomerActivityEvents";

    // No authorization on purpose: a signed-out visitor sends events too, and the store's setting decides what is kept.
    protected override async Task BeforeMediatorSend(IResolveFieldContext<object> context, PushCustomerActivityEventsCommand request)
    {
        await base.BeforeMediatorSend(context, request);

        var principal = context.GetCurrentPrincipal();

        // GetCurrentUserId() answers with a placeholder name for a signed-out caller, so the check comes first.
        request.UserId = context.IsAuthenticated() ? context.GetCurrentUserId() : null;
        request.OrganizationId = request.UserId != null ? NullIfEmpty(context.GetCurrentOrganizationId()) : null;
        request.MemberId = request.UserId != null ? NullIfEmpty(principal?.FindFirstValue(PlatformConstants.Security.Claims.MemberIdClaimType)) : null;
        request.OperatorUserId = request.UserId != null ? principal.GetOperatorUserId() : null;
    }

    private static string NullIfEmpty(string value)
    {
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
