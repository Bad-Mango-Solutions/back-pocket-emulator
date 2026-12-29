// <copyright file="PocketSerialLiveCard.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net.Sockets;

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
    /// Waits until <paramref name="condition"/> is true while pumping one live card.
    /// </summary>
    /// <param name="condition">The condition to observe on the machine thread.</param>
    /// <param name="live">The live card to pump.</param>
    /// <param name="timeout">Optional timeout. Defaults to five seconds.</param>
    /// <param name="signals">Optional test-double wait handles that wake the wait.</param>
    /// <param name="sockets">Optional sockets that wake the wait when readable.</param>
    public static void WaitUntil(
        Func<bool> condition,
        PocketSerialLiveCard live,
        TimeSpan? timeout = null,
        WaitHandle[]? signals = null,
        params Socket[] sockets)
    {
        ArgumentNullException.ThrowIfNull(live);
        WaitUntil(condition, [live], timeout, signals, sockets);
    }

    /// <summary>
    /// Waits until <paramref name="condition"/> is true while pumping each live card.
    /// </summary>
    /// <param name="condition">The condition to observe on the machine thread.</param>
    /// <param name="cards">The live cards to pump.</param>
    /// <param name="timeout">Optional timeout. Defaults to five seconds.</param>
    /// <param name="signals">Optional test-double wait handles that wake the wait.</param>
    /// <param name="sockets">Optional sockets that wake the wait when readable.</param>
    public static void WaitUntil(
        Func<bool> condition,
        IReadOnlyList<PocketSerialLiveCard> cards,
        TimeSpan? timeout = null,
        WaitHandle[]? signals = null,
        params Socket[] sockets)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(cards);
        WaitUntilCore(
            condition,
            () =>
            {
                foreach (PocketSerialLiveCard card in cards)
                {
                    card.Context.PumpLive(card.Card);
                }
            },
            [.. cards.Select(card => card.Context)],
            timeout,
            signals,
            sockets);
    }

    /// <summary>
    /// Waits until <paramref name="condition"/> is true while pumping posted work only.
    /// </summary>
    /// <param name="condition">The condition to observe on the machine thread.</param>
    /// <param name="context">The test context whose posted work is pumped.</param>
    /// <param name="timeout">Optional timeout. Defaults to five seconds.</param>
    /// <param name="signals">Optional test-double wait handles that wake the wait.</param>
    /// <param name="sockets">Optional sockets that wake the wait when readable.</param>
    public static void WaitUntil(
        Func<bool> condition,
        PocketSerialTestContext context,
        TimeSpan? timeout = null,
        WaitHandle[]? signals = null,
        params Socket[] sockets)
    {
        ArgumentNullException.ThrowIfNull(context);
        WaitUntilCore(condition, context.Pump, [context], timeout, signals, sockets);
    }

    /// <summary>
    /// Waits until preceding input has been processed, then pumps posted work without advancing receive time.
    /// </summary>
    /// <param name="live">The live card.</param>
    /// <param name="processed">Optional test-double signal that the input was observed.</param>
    /// <param name="timeout">Optional timeout. Defaults to five seconds.</param>
    /// <param name="signals">Optional test-double wait handles that wake the wait.</param>
    /// <param name="sockets">Optional sockets that wake the wait when readable.</param>
    public static void WaitForProcessedInput(
        PocketSerialLiveCard live,
        Func<bool>? processed = null,
        TimeSpan? timeout = null,
        WaitHandle[]? signals = null,
        params Socket[] sockets)
    {
        ArgumentNullException.ThrowIfNull(live);
        TimeSpan ceiling = timeout ?? TimeSpan.FromSeconds(5);
        DateTime deadline = DateTime.UtcNow + ceiling;
        WaitHandle[] handles = CollectHandles([live.Context], signals);
        if (processed is not null)
        {
            while (DateTime.UtcNow < deadline)
            {
                live.Context.Pump();
                if (processed())
                {
                    live.Context.Pump();
                    return;
                }

                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }

                WaitForWake(handles, sockets, remaining);
            }

            live.Context.Pump();
            return;
        }

        live.Context.Pump();
        if (sockets.Length > 0 && AnySocketReadable(sockets))
        {
            live.Context.Pump();
            return;
        }

        TimeSpan leftover = deadline - DateTime.UtcNow;
        if (leftover > TimeSpan.Zero)
        {
            WaitForWake(handles, sockets, leftover);
        }

        live.Context.Pump();
    }

    /// <inheritdoc />
    public void Dispose() => Card.Dispose();

    private static void WaitUntilCore(
        Func<bool> condition,
        Action pump,
        IReadOnlyList<PocketSerialTestContext> contexts,
        TimeSpan? timeout,
        WaitHandle[]? signals,
        Socket[] sockets)
    {
        ArgumentNullException.ThrowIfNull(condition);
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        WaitHandle[] handles = CollectHandles(contexts, signals);
        while (DateTime.UtcNow < deadline)
        {
            pump();
            if (condition())
            {
                return;
            }

            TimeSpan remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            WaitForWake(handles, sockets, remaining);
        }

        Assert.Fail("Timed out waiting for the PocketSerial condition.");
    }

    private static WaitHandle[] CollectHandles(
        IReadOnlyList<PocketSerialTestContext> contexts,
        WaitHandle[]? signals)
    {
        IEnumerable<WaitHandle> handles = contexts.Select(context => context.PostedWorkWaitHandle);
        return signals is { Length: > 0 } ? [.. handles, .. signals] : [.. handles];
    }

    private static void WaitForWake(
        WaitHandle[] handles,
        Socket[] sockets,
        TimeSpan remaining)
    {
        if (sockets.Length == 0)
        {
            WaitHandle.WaitAny(handles, remaining);
            return;
        }

        if (AnySocketReadable(sockets))
        {
            return;
        }

        using var socketReady = new ManualResetEventSlim(false);
        var poller = new Thread(() =>
        {
            try
            {
                var readable = new List<Socket>(sockets);
                int microseconds = (int)Math.Clamp(remaining.TotalMilliseconds * 1000.0, 0, int.MaxValue);
                Socket.Select(readable, null, null, microseconds);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                socketReady.Set();
            }
        })
        {
            IsBackground = true,
            Name = "pocketserial-test-socket-wait",
        };
        poller.Start();
        WaitHandle.WaitAny([.. handles, socketReady.WaitHandle], remaining);
        socketReady.Set();
        _ = poller.Join(TimeSpan.FromSeconds(1));
    }

    private static bool AnySocketReadable(Socket[] sockets)
    {
        foreach (Socket socket in sockets)
        {
            try
            {
                if (socket.Poll(0, SelectMode.SelectRead))
                {
                    return true;
                }
            }
            catch (SocketException)
            {
                return true;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }

        return false;
    }
}