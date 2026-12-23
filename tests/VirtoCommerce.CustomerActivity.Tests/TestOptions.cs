using Microsoft.Extensions.Options;
using VirtoCommerce.CustomerActivity.Core.Models;

namespace VirtoCommerce.CustomerActivity.Tests;

public static class TestOptions
{
    /// <summary>No module declares anything of its own.</summary>
    public static IOptions<CustomerActivityOptions> Default => Options.Create(new CustomerActivityOptions());
}
