using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.Platform.Core.Events;

namespace VirtoCommerce.CustomerActivity.Data.Handlers;

/// <summary>Only maps and queues, and lets no failure out: it runs inside the request that saved the order or signed the user in.</summary>
public abstract class CustomerActivityEventHandlerBase<TEvent> : IEventHandler<TEvent>
    where TEvent : IEvent
{
    private readonly ICustomerActivityEventQueue _queue;
    private readonly ILogger _logger;

    protected CustomerActivityEventHandlerBase(ICustomerActivityEventQueue queue, ILogger logger)
    {
        _queue = queue;
        _logger = logger;
    }

    public virtual Task Handle(TEvent message)
    {
        try
        {
            var events = Map(message).ToArray();

            if (events.Length > 0)
            {
                _queue.Enqueue(events);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Customer activity: recording {Event} failed", typeof(TEvent).Name);
        }

        return Task.CompletedTask;
    }

    protected abstract IEnumerable<CustomerActivityEvent> Map(TEvent message);
}
