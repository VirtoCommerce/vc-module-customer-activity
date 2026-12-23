using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using VirtoCommerce.CustomerActivity.Core;
using VirtoCommerce.CustomerActivity.Core.Models;
using VirtoCommerce.CustomerActivity.Core.Services;

namespace VirtoCommerce.CustomerActivity.Data.Services;

/// <summary>Server events wait here for the background writer. What is queued when the process dies is lost; a graceful stop goes on writing for <see cref="StopTimeout"/>.</summary>
public class CustomerActivityEventQueue : BackgroundService, ICustomerActivityEventQueue
{
    private const int Capacity = 10_000;
    private const int BatchSize = 100;
    private const int MaxQueuedJsonLength = ModuleConstants.Limits.MaxPropertiesLength + ModuleConstants.Limits.MaxContextLength;

    // The brackets and the comma of the pair.
    private const int PairPunctuationLength = 3;
    private static readonly TimeSpan _dropReportInterval = TimeSpan.FromMinutes(1);

    private readonly Channel<CustomerActivityEvent> _channel = Channel.CreateBounded<CustomerActivityEvent>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    private readonly ICustomerActivityEventService _customerActivityEventService;
    private readonly ILogger<CustomerActivityEventQueue> _logger;

    private long _droppedWhileFull;
    private long? _lastDropReport;
    private volatile bool _isStopped;
    private int _stoppedReported;

    public CustomerActivityEventQueue(ICustomerActivityEventService customerActivityEventService, ILogger<CustomerActivityEventQueue> logger)
    {
        _customerActivityEventService = customerActivityEventService;
        _logger = logger;
    }

    public virtual void Enqueue(IReadOnlyCollection<CustomerActivityEvent> events)
    {
        foreach (var activityEvent in events ?? [])
        {
            if (activityEvent == null || !FitsLimits(activityEvent) || _channel.Writer.TryWrite(activityEvent))
            {
                continue;
            }

            if (!_isStopped)
            {
                // Counted here and logged by the writing loop: a full queue would otherwise log once per request.
                Interlocked.Increment(ref _droppedWhileFull);
            }
            else if (Interlocked.Exchange(ref _stoppedReported, 1) == 0)
            {
                _logger.LogWarning("Customer activity: the host is stopping and the event queue no longer takes events, {Name} and any later server event are not stored", activityEvent.Name);
            }
        }
    }

    // One serialization on the request thread bounds what a queued event holds; the service checks each limit on its own.
    private bool FitsLimits(CustomerActivityEvent activityEvent)
    {
        try
        {
            if (JsonConvert.SerializeObject(new[] { activityEvent.Properties, activityEvent.Context }).Length <= MaxQueuedJsonLength + PairPunctuationLength)
            {
                return true;
            }

            _logger.LogWarning("Customer activity: server event {Name} {EventId} has properties or a context over the size limit, dropped", activityEvent.Name, activityEvent.EventId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Customer activity: server event {Name} {EventId} could not be serialized, dropped", activityEvent.Name, activityEvent.EventId);
        }

        return false;
    }

    /// <summary>How long a graceful stop goes on writing, from the moment the host stops.</summary>
    protected virtual TimeSpan StopTimeout => TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Cancels the write under way at the stop too, so nothing still writes when the host disposes the services.
        using var deadline = new CancellationTokenSource();
        using var startDeadline = stoppingToken.Register(() => deadline.CancelAfter(StopTimeout));

        try
        {
            try
            {
                while (await _channel.Reader.WaitToReadAsync(stoppingToken))
                {
                    await WriteQueuedAsync(deadline.Token);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested && !deadline.IsCancellationRequested)
            {
                // The host is stopping: whatever is queued is written below.
            }

            Stop();
            await WriteQueuedAsync(deadline.Token);
        }
        catch (Exception) when (deadline.IsCancellationRequested)
        {
            _logger.LogWarning("Customer activity: the events still queued at shutdown were not all stored in time");
        }
        finally
        {
            Stop();
        }

        ReportDropped(force: true);
    }

    private void Stop()
    {
        _isStopped = true;
        _channel.Writer.TryComplete();
    }

    /// <summary>Writes everything queued at the moment, a batch at a time.</summary>
    public virtual async Task WriteQueuedAsync(CancellationToken cancellationToken = default)
    {
        var batch = new List<CustomerActivityEvent>(BatchSize);

        while (_channel.Reader.TryRead(out var activityEvent))
        {
            batch.Add(activityEvent);

            if (batch.Count == BatchSize)
            {
                await WriteAsync(batch, cancellationToken);
                batch = new List<CustomerActivityEvent>(BatchSize);

                // Producers that outpace the database keep the queue from ever running empty.
                ReportDropped(force: false);
            }
        }

        if (batch.Count > 0)
        {
            await WriteAsync(batch, cancellationToken);
        }

        ReportDropped(force: false);
    }

    private void ReportDropped(bool force)
    {
        var now = Environment.TickCount64;

        if (Interlocked.Read(ref _droppedWhileFull) == 0 || (!force && now - _lastDropReport < (long)_dropReportInterval.TotalMilliseconds))
        {
            return;
        }

        _lastDropReport = now;
        _logger.LogWarning("Customer activity: the event queue was full, {Count} server event(s) were not stored", Interlocked.Exchange(ref _droppedWhileFull, 0));
    }

    private async Task WriteAsync(List<CustomerActivityEvent> batch, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _customerActivityEventService.SaveChangesAsync(batch, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Customer activity: {Count} server event(s) could not be stored", batch.Count);
        }
    }
}
