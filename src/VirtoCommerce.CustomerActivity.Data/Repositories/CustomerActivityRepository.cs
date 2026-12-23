using System.Linq;
using VirtoCommerce.CustomerActivity.Data.Models;
using VirtoCommerce.Platform.Core.Domain;
using VirtoCommerce.Platform.Data.Infrastructure;

namespace VirtoCommerce.CustomerActivity.Data.Repositories;

public class CustomerActivityRepository : DbContextRepositoryBase<CustomerActivityDbContext>, ICustomerActivityRepository
{
    public CustomerActivityRepository(CustomerActivityDbContext dbContext, IUnitOfWork unitOfWork = null)
        : base(dbContext, unitOfWork)
    {
    }

    public virtual IQueryable<CustomerActivityEventEntity> CustomerActivityEvents => DbContext.Set<CustomerActivityEventEntity>();
}
