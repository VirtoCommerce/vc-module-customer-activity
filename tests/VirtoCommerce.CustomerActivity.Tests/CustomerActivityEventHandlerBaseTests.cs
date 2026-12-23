using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Handlers;
using VirtoCommerce.Platform.Core.Events;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

[Trait("Category", "Unit")]
public class CustomerActivityEventHandlerBaseTests
{
    [Fact]
    public async Task Handler_QueuesWhatItMapped_AndNeverLetsAFailureOut()
    {
        var queue = new Mock<ICustomerActivityEventQueue>();
        var mapped = new[] { TestEvents.Browser("e-1") };

        await new TestHandler(queue.Object, _ => mapped).Handle(new TestEvent());
        await new TestHandler(queue.Object, _ => throw new InvalidOperationException("mapping failed")).Handle(new TestEvent());
        await new TestHandler(queue.Object, _ => []).Handle(new TestEvent());

        queue.Verify(x => x.Enqueue(mapped), Times.Once);
        queue.Verify(x => x.Enqueue(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>()), Times.Once);
    }

    private sealed class TestEvent : DomainEvent
    {
    }

    private sealed class TestHandler(ICustomerActivityEventQueue queue, Func<TestEvent, IEnumerable<CustomerActivityEvent>> map)
        : CustomerActivityEventHandlerBase<TestEvent>(queue, NullLogger.Instance)
    {
        protected override IEnumerable<CustomerActivityEvent> Map(TestEvent message)
        {
            return map(message);
        }
    }
}
