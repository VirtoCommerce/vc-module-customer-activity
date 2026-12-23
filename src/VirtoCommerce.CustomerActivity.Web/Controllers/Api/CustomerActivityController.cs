using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Permissions = VirtoCommerce.CustomerActivity.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.CustomerActivity.Web.Controllers.Api;

[Authorize]
[Route("api/customer-activity")]
public class CustomerActivityController : Controller
{
    // GET: api/customer-activity
    /// <summary>
    /// Get message
    /// </summary>
    /// <remarks>Return "Hello world!" message</remarks>
    [HttpGet]
    [Route("")]
    [Authorize(Permissions.Read)]
    public ActionResult<string> Get()
    {
        return Ok(new { result = "Hello world!" });
    }
}
