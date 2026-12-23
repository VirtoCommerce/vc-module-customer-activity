using System.Linq;
using VirtoCommerce.CustomerActivity.Data.Models;
using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.CustomerActivity.Data.Repositories;

public interface ICustomerActivityRepository : IRepository
{
    IQueryable<CustomerActivityEventEntity> CustomerActivityEvents { get; }
}
