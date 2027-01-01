// <copyright file="CollectingLogSink.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Server.Tests;

using System.Collections.Concurrent;

using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Collects rendered Serilog events for assertions.
/// </summary>
internal sealed class CollectingLogSink : ILogEventSink
{
    private readonly ConcurrentQueue<string> messages = new();

    /// <summary>
    /// Gets the rendered messages in arrival order.
    /// </summary>
    public IReadOnlyList<string> Messages => [.. this.messages];

    /// <inheritdoc />
    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        this.messages.Enqueue(logEvent.RenderMessage());
    }

    /// <summary>
    /// Returns <see langword="true"/> when any collected message contains <paramref name="text"/>.
    /// </summary>
    /// <param name="text">The text to find.</param>
    /// <returns><see langword="true"/> when a message contains the text.</returns>
    public bool Contains(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        return this.messages.Any(message => message.Contains(text, StringComparison.Ordinal));
    }
}