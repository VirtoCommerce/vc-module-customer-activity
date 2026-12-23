using System.Collections.Generic;
using System.Security.Claims;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CustomerActivity.Tests;

public static class TestPrincipals
{
    // The claim types the platform configures at startup.
    static TestPrincipals()
    {
        ClaimsPrincipalExtensions.UserIdClaimTypes = ["sub", ClaimTypes.NameIdentifier];
    }

    public static ClaimsPrincipal SignedOut => new ClaimsPrincipal(new ClaimsIdentity());

    public static ClaimsPrincipal SignedIn(string userId, string operatorUserId = null, string memberId = null)
    {
        var claims = new List<Claim> { new Claim("sub", userId) };

        if (operatorUserId != null)
        {
            claims.Add(new Claim(PlatformConstants.Security.Claims.OperatorUserId, operatorUserId));
        }

        if (memberId != null)
        {
            claims.Add(new Claim(PlatformConstants.Security.Claims.MemberIdClaimType, memberId));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }
}
