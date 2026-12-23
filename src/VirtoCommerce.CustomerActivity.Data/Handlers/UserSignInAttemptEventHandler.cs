using System.Collections.Generic;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security.SignInLog;

namespace VirtoCommerce.CustomerActivity.Data.Handlers;

public class UserSignInAttemptEventHandler(
    ICustomerActivityEventQueue queue,
    UserEventMapper mapper,
    IHttpContextAccessor httpContextAccessor,
    ILogger<UserSignInAttemptEventHandler> logger)
    : CustomerActivityEventHandlerBase<UserSignInAttemptEvent>(queue, logger)
{
    protected override IEnumerable<CustomerActivityEvent> Map(UserSignInAttemptEvent message)
    {
        return mapper.MapSignInAttempt(message, GetGrantType(httpContextAccessor.HttpContext));
    }

    // The form OpenIddict already read for the token request: the body is never read here.
    private static string GetGrantType(HttpContext httpContext)
    {
        return httpContext?.Features.Get<IFormFeature>()?.Form?["grant_type"].ToString().EmptyToNull();
    }
}
