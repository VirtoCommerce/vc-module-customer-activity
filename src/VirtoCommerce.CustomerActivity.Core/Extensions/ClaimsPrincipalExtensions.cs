using System.Security.Claims;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CustomerActivity.Core.Extensions;

public static class ClaimsPrincipalExtensions
{
    /// <summary>For <see cref="Models.CustomerActivityEvent.OperatorUserId"/>: who acts on the signed-in user's behalf, from the token's operator claim.</summary>
    public static string GetOperatorUserId(this ClaimsPrincipal principal)
    {
        return principal?.Identity?.IsAuthenticated == true
            ? principal.FindFirstValue(PlatformConstants.Security.Claims.OperatorUserId).EmptyToNull()
            : null;
    }
}
