// <copyright file="CollectingLogSink.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Unit.Components;

using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Collects Serilog events and rendered messages in arrival order.
/// </summary>
public sealed class CollectingLogSink : ILogEventSink, IDisposable
{
    private readonly Lock gate = new();
    private readonly List<LogEvent> events = [];
    private readonly List<string> messages = [];
    private int disposeCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectingLogSink"/> class.
    /// </summary>
    /// <param name="formatProvider">The format provider used to render messages, or <see langword="null"/> to use the default rendering.</param>
    public CollectingLogSink(IFormatProvider? formatProvider = null)
    {
        this.FormatProvider = formatProvider;
    }

    /// <summary>
    /// Gets a snapshot of collected events in arrival order.
    /// </summary>
    public IReadOnlyList<LogEvent> Events
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.events];
            }
        }
    }

    /// <summary>
    /// Gets a snapshot of rendered messages in arrival order.
    /// </summary>
    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (this.gate)
            {
                return [.. this.messages];
            }
        }
    }

    /// <summary>
    /// Gets the number of times <see cref="Dispose"/> has been called.
    /// </summary>
    public int DisposeCount
    {
        get
        {
            lock (this.gate)
            {
                return this.disposeCount;
            }
        }
    }

    /// <summary>
    /// Gets the format provider used to render messages, or <see langword="null"/> for default rendering.
    /// </summary>
    private IFormatProvider? FormatProvider { get; }

    /// <inheritdoc />
    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        string rendered = this.FormatProvider is null
            ? logEvent.RenderMessage()
            : logEvent.RenderMessage(this.FormatProvider);
        lock (this.gate)
        {
            this.events.Add(logEvent);
            this.messages.Add(rendered);
        }
    }

    /// <summary>
    /// Removes every collected event and rendered message.
    /// </summary>
    public void Clear()
    {
        lock (this.gate)
        {
            this.events.Clear();
            this.messages.Clear();
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> when any collected message contains <paramref name="text"/>.
    /// </summary>
    /// <param name="text">The text to find.</param>
    /// <returns><see langword="true"/> when a message contains the text.</returns>
    public bool Contains(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        lock (this.gate)
        {
            return this.messages.Exists(message => message.Contains(text, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Waits until a collected message contains <paramref name="text"/>.
    /// </summary>
    /// <param name="text">The text to find.</param>
    /// <param name="cancellationToken">The wait cancellation token.</param>
    /// <returns>A task that completes when the text appears.</returns>
    public async Task WaitForMessageAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        while (!this.Contains(text))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (this.gate)
        {
            this.disposeCount++;
        }
    }
}