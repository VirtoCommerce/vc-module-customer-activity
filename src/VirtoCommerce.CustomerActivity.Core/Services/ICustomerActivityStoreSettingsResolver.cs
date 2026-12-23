using System.Threading.Tasks;
using VirtoCommerce.CustomerActivity.Core.Models;

namespace VirtoCommerce.CustomerActivity.Core.Services;

public interface ICustomerActivityStoreSettingsResolver
{
    /// <summary>Never null: an unknown store reads as disabled.</summary>
    Task<CustomerActivityStoreSettings> ResolveAsync(string storeId);
}
