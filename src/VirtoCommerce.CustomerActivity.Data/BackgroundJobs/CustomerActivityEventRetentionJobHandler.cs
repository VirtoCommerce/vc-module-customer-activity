using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.Platform.Core.DistributedLock;
using VirtoCommerce.Platform.Core.Jobs;

namespace VirtoCommerce.CustomerActivity.Data.BackgroundJobs;

public class CustomerActivityEventRetentionJobHandler(
    ICustomerActivityEventService customerActivityEventService,
    IDistributedLock distributedLock,
    ILogger<CustomerActivityEventRetentionJobHandler> logger)
    : IBackgroundJobHandler<CustomerActivityEventRetentionJobPayload>
{
    private const string LockResource = "customer-activity:job:retention";

    // One run at a time across instances: a run that outlasts the schedule would delete the same rows side by side.
    public virtual async Task Execute(CustomerActivityEventRetentionJobPayload payload, IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        var executed = await distributedLock.TryExecuteAsync(
            LockResource,
            token => customerActivityEventService.DeleteExpiredAsync(DateTime.UtcNow, token),
            cancellationToken: cancellationToken);

        if (!executed)
        {
            logger.LogInformation("Customer activity: the retention cleanup is already running, this run is skipped");
        }
    }
}
