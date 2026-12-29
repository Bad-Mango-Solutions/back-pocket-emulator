// <copyright file="PocketSerialLiveCard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// PocketSerial card initialized on a shared test context, with wait helpers that pump the machine thread.
/// </summary>
internal sealed class PocketSerialLiveCard : IDisposable
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialLiveCard"/> class.
    /// </summary>
    /// <param name="card">The initialized card.</param>
    /// <param name="context">The machine-thread test context.</param>
    public PocketSerialLiveCard(PocketSerialCard card, PocketSerialTestContext context)
    {
        Card = card;
        Context = context;
    }

    /// <summary>
    /// Gets the initialized card.
    /// </summary>
    public PocketSerialCard Card { get; }

    /// <summary>
    /// Gets the test context that owns the card.
    /// </summary>
    public PocketSerialTestContext Context { get; }

    /// <summary>
    /// Creates, initializes, and pumps a card.
    /// </summary>
    /// <param name="config">The card configuration.</param>
    /// <param name="factory">Optional transport factory.</param>
    /// <returns>The live card session.</returns>
    public static PocketSerialLiveCard Start(PocketSerialConfig config, ISerialTransportFactory? factory = null)
    {
        var context = new PocketSerialTestContext();
        var card = factory is null
            ? new PocketSerialCard(config)
            : new PocketSerialCard(config, logger: null, factory);
        context.Attach(card);
        return new PocketSerialLiveCard(card, context);
    }

    /// <summary>
    /// Waits until <paramref name="condition"/> is true while pumping live transport work.
    /// </summary>
    /// <param name="condition">The condition to observe on the machine thread.</param>
    /// <param name="timeout">Optional timeout. Defaults to five seconds.</param>
    public void WaitUntil(Func<bool> condition, TimeSpan? timeout = null)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            Context.PumpLive(Card);
            if (condition())
            {
                return;
            }

            Thread.Sleep(10);
        }

        Assert.Fail("Timed out waiting for the PocketSerial live-card condition.");
    }

    /// <inheritdoc />
    public void Dispose() => Card.Dispose();
}