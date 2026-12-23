using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;
using VirtoCommerce.CustomerActivity.Data.Services;
using Xunit;

namespace VirtoCommerce.CustomerActivity.Tests;

[Trait("Category", "Unit")]
public class CustomerActivityEventQueueTests
{
    [Fact]
    public async Task Queue_RefusesAnEventOverBothLimitsOrThatCannotBeSerialized_BeforeItTakesASlot()
    {
        var written = new List<CustomerActivityEvent>();
        var service = new Mock<ICustomerActivityEventService>();
        service.Setup(x => x.SaveChangesAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<CustomerActivityEvent>, CancellationToken>((events, _) => written.AddRange(events))
            .ReturnsAsync(0);
        var logger = new ListLogger<CustomerActivityEventQueue>();
        var queue = new CustomerActivityEventQueue(service.Object, logger);
        var unserializable = TestEvents.Server("e-unreadable");
        unserializable.Properties["quote"] = new UnreadableValue();
        var tooLarge = TestEvents.Server("e-large");
        tooLarge.Properties["note"] = new string('x', ModuleConstants.Limits.MaxPropertiesLength);
        tooLarge.Context["note"] = new string('x', ModuleConstants.Limits.MaxContextLength);

        queue.Enqueue([unserializable, tooLarge, TestEvents.Server("e-1")]);
        await queue.WriteQueuedAsync();

        Assert.Equal("e-1", Assert.Single(written).EventId);
        Assert.Equal(2, logger.Entries.Count(x => x.Level == LogLevel.Warning));
    }

    [Fact]
    public async Task Buffer_WritesWhatWasQueued_AndAFailingStoreDoesNotThrow()
    {
        var batches = new List<int>();
        var service = new Mock<ICustomerActivityEventService>();
        service.Setup(x => x.SaveChangesAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyCollection<CustomerActivityEvent>, CancellationToken>((events, _) => batches.Add(events.Count))
            .ThrowsAsync(new InvalidOperationException("the event database is down"));
        var queue = new CustomerActivityEventQueue(service.Object, NullLogger<CustomerActivityEventQueue>.Instance);

        queue.Enqueue(Enumerable.Range(0, 150).Select(i => TestEvents.Browser($"e-{i}")).ToArray());
        await queue.WriteQueuedAsync();
        await queue.WriteQueuedAsync();

        Assert.Equal([100, 50], batches);
    }

    [Fact]
    public async Task Queue_WhenFull_CountsWhatItDrops_AndTheWritingLoopLogsTheCountOncePerInterval()
    {
        var logger = new ListLogger<CustomerActivityEventQueue>();
        var queue = new StoppableQueue(logger);

        queue.Enqueue(Enumerable.Range(0, 10_005).Select(i => TestEvents.Server($"a-{i}")).ToArray());
        var loggedWhileEnqueueing = logger.Entries.Count;
        await queue.WriteQueuedAsync();
        queue.Enqueue(Enumerable.Range(0, 10_002).Select(i => TestEvents.Server($"b-{i}")).ToArray());
        await queue.WriteQueuedAsync();
        var loggedWithinTheInterval = logger.Entries.Select(x => x.Message).ToList();
        await queue.RunUntilStoppedAsync();

        Assert.Equal(0, loggedWhileEnqueueing);
        Assert.Contains("5 server event(s)", Assert.Single(loggedWithinTheInterval), StringComparison.Ordinal);
        Assert.Contains("2 server event(s)", logger.Entries[^1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_WhileProducersOutpaceTheService_LogsTheDropsDuringTheFlood_OncePerInterval()
    {
        var logger = new ListLogger<CustomerActivityEventQueue>();
        CustomerActivityEventQueue queue = null;
        var writes = 0;
        var loggedDuringTheFlood = false;
        var service = new Mock<ICustomerActivityEventService>();
        service.Setup(x => x.SaveChangesAsync(It.IsAny<IReadOnlyCollection<CustomerActivityEvent>>(), It.IsAny<CancellationToken>())).Returns(() =>
        {
            // Every batch written makes room for 100 and 200 arrive, so the queue stays full until the flood stops.
            if (++writes <= 300)
            {
                queue.Enqueue(Enumerable.Range(0, 200).Select(i => TestEvents.Server($"f-{writes}-{i}")).ToArray());
            }

            loggedDuringTheFlood |= writes == 300 && logger.Entries.Count > 0;

            return Task.FromResult(0);
        });
        queue = new CustomerActivityEventQueue(service.Object, logger);

        queue.Enqueue(Enumerable.Range(0, 10_000).Select(i => TestEvents.Server($"e-{i}")).ToArray());
        await queue.WriteQueuedAsync();

        Assert.True(loggedDuringTheFlood);
        Assert.Contains("was full", Assert.Single(logger.Entries).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_AfterTheHostStopped_SaysSo_Once_InsteadOfCallingItFull()
    {
        var logger = new ListLogger<CustomerActivityEventQueue>();
        var queue = new StoppableQueue(logger);
        await queue.RunUntilStoppedAsync();

        queue.Enqueue([TestEvents.Server("e-1"), TestEvents.Server("e-2")]);
        queue.Enqueue([TestEvents.Server("e-3")]);

        var warning = Assert.Single(logger.Entries);
        Assert.Contains("stopping", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("full", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_AtShutdown_StopsTheWriteAtTheDeadline_BeforeItReportsItselfStopped()
    {
        var logger = new ListLogger<CustomerActivityEventQueue>();
        var service = new HangingService();
        // Long enough for a busy machine to start the write before the deadline.
        var queue = new StoppableQueue(logger, service, stopTimeout: TimeSpan.FromSeconds(1));
        queue.Enqueue([TestEvents.Server("e-1")]);

        await queue.RunUntilStoppedAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(service.HasStopped);
        Assert.Contains("not all stored in time", Assert.Single(logger.Entries).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_StoppedWhileItsLoopIsWriting_StopsThatWriteAtTheDeadline_BeforeTheHostGivesUp()
    {
        var logger = new ListLogger<CustomerActivityEventQueue>();
        var service = new HangingService();
        var queue = new StoppableQueue(logger, service, stopTimeout: TimeSpan.FromMilliseconds(50));
        await queue.StartAsync(CancellationToken.None);
        queue.Enqueue([TestEvents.Server("e-1")]);
        await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using (var hostGivesUp = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            await queue.StopAsync(hostGivesUp.Token);
            Assert.False(hostGivesUp.IsCancellationRequested);
        }

        Assert.True(service.HasStopped);
        Assert.True(queue.ExecuteTask.IsCompleted);
        Assert.Contains("not all stored in time", Assert.Single(logger.Entries).Message, StringComparison.Ordinal);
    }

    /// <summary>Runs the shutdown path at once: the host never starts a service it is already stopping.</summary>
    private sealed class StoppableQueue(ILogger<CustomerActivityEventQueue> logger, ICustomerActivityEventService service = null, TimeSpan? stopTimeout = null)
        : CustomerActivityEventQueue(service ?? Mock.Of<ICustomerActivityEventService>(), logger)
    {
        protected override TimeSpan StopTimeout => stopTimeout ?? base.StopTimeout;

        public Task RunUntilStoppedAsync()
        {
            return ExecuteAsync(new CancellationToken(canceled: true));
        }
    }

    /// <summary>A write that never ends on its own, as against a database that stopped answering.</summary>
    private sealed class HangingService : ICustomerActivityEventService
    {
        public TaskCompletionSource Started { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool HasStopped { get; private set; }

        public async Task<int> SaveChangesAsync(IReadOnlyCollection<CustomerActivityEvent> events, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);

                return events.Count;
            }
            finally
            {
                HasStopped = true;
            }
        }

        public Task<int> DeleteExpiredAsync(DateTime now, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class UnreadableValue
    {
        public string Text => throw new InvalidOperationException("not readable");
    }
}
