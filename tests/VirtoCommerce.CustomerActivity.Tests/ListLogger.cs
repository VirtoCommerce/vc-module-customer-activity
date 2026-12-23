using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace VirtoCommerce.CustomerActivity.Tests;

public sealed class ListLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, Exception Exception, string Message)> Entries { get; } = [];

    public IDisposable BeginScope<TState>(TState state)
        where TState : notnull
    {
        return null;
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return true;
    }

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
    {
        Entries.Add((logLevel, exception, formatter(state, exception)));
    }
}
