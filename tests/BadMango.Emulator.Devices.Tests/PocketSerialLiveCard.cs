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
    /// <param name="signals">Optional test-double signals that wake the wait.</param>
    /// <param name="sockets">Optional sockets that wake the wait when readable.</param>
    public static void WaitUntil(
        Func<bool> condition,
        PocketSerialLiveCard live,
        TimeSpan? timeout = null,
        ManualResetEventSlim[]? signals = null,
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
    /// <param name="signals">Optional test-double signals that wake the wait.</param>
    /// <param name="sockets">Optional sockets that wake the wait when readable.</param>
    public static void WaitUntil(
        Func<bool> condition,
        IReadOnlyList<PocketSerialLiveCard> cards,
        TimeSpan? timeout = null,
        ManualResetEventSlim[]? signals = null,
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
            sockets,
            [.. cards.Select(card => (card.Context, card.Card))],
            jumpIdleEvents: true);
    }

    /// <summary>
    /// Pumps posted work and advances one receive frame when a byte is still in flight.
    /// </summary>
    /// <param name="context">The test context to pump.</param>
    public static void PumpAndAdvanceReceive(PocketSerialTestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.AttachedCard is not { } card)
        {
            context.Pump();
            return;
        }

        context.Pump();
        if ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0)
        {
            return;
        }

        if (card.ReceiveFifoCount == 0 && !card.ReceiveShifterBusy)
        {
            return;
        }

        ulong frame = (ulong)Math.Max(card.TransmitCyclesPerFrame, card.ReceiveCyclesPerFrame);
        context.Advance(frame);
        context.Pump();
    }

    /// <summary>
    /// Waits until <paramref name="condition"/> is true while pumping posted work and receive pacing.
    /// </summary>
    /// <param name="condition">The condition to observe on the machine thread.</param>
    /// <param name="context">The test context whose posted work is pumped.</param>
    /// <param name="timeout">Optional timeout. Defaults to five seconds.</param>
    /// <param name="signals">Optional test-double signals that wake the wait.</param>
    /// <param name="sockets">Optional sockets that wake the wait when readable.</param>
    public static void WaitUntil(
        Func<bool> condition,
        PocketSerialTestContext context,
        TimeSpan? timeout = null,
        ManualResetEventSlim[]? signals = null,
        params Socket[] sockets)
    {
        ArgumentNullException.ThrowIfNull(context);
        WaitUntilCore(
            condition,
            () => PumpAndAdvanceReceive(context),
            [context],
            timeout,
            signals,
            sockets,
            context.AttachedCard is { } card ? [(context, card)] : null,
            jumpIdleEvents: false);
    }

    /// <inheritdoc />
    public void Dispose() => Card.Dispose();

    private static void WaitUntilCore(
        Func<bool> condition,
        Action pump,
        IReadOnlyList<PocketSerialTestContext> contexts,
        TimeSpan? timeout,
        ManualResetEventSlim[]? signals,
        Socket[] sockets,
        IReadOnlyList<(PocketSerialTestContext Context, PocketSerialCard Card)>? contextCards = null,
        bool jumpIdleEvents = false)
    {
        ArgumentNullException.ThrowIfNull(condition);
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        ManualResetEventSlim? socketReady = sockets.Length == 0 ? null : new ManualResetEventSlim(false);
        ManualResetEventSlim? rearmSockets = sockets.Length == 0 ? null : new ManualResetEventSlim(false);
        CancellationTokenSource? cancelSockets = sockets.Length == 0 ? null : new CancellationTokenSource();
        Task? socketWait = socketReady is null || rearmSockets is null || cancelSockets is null
            ? null
            : Task.Run(() => WaitForSockets(sockets, socketReady, rearmSockets, deadline, cancelSockets.Token));
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                ResetSignals(signals);
                pump();
                if (condition())
                {
                    return;
                }

                if (TryAdvanceLiveTime(contextCards, contexts, jumpIdleEvents))
                {
                    continue;
                }

                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }

                WaitHandle[] handles = CollectHandles(contexts, signals);
                if (socketReady is not null)
                {
                    handles = [.. handles, socketReady.WaitHandle];
                }

                WaitHandle.WaitAny(handles, remaining);
                if (socketReady is null || rearmSockets is null || !socketReady.IsSet)
                {
                    continue;
                }

                socketReady.Reset();
                pump();
                if (condition())
                {
                    return;
                }

                if (AnySocketReadable(sockets))
                {
                    TimeSpan slice = deadline - DateTime.UtcNow;
                    if (slice > TimeSpan.FromMilliseconds(10))
                    {
                        slice = TimeSpan.FromMilliseconds(10);
                    }

                    if (slice > TimeSpan.Zero)
                    {
                        WaitHandle.WaitAny(CollectHandles(contexts, signals), slice);
                    }
                }

                rearmSockets.Set();
            }

            Assert.Fail("Timed out waiting for the PocketSerial condition.");
        }
        finally
        {
            cancelSockets?.Cancel();
            rearmSockets?.Set();
            socketWait?.Wait();
            socketReady?.Dispose();
            rearmSockets?.Dispose();
            cancelSockets?.Dispose();
        }
    }

    private static bool TryAdvanceLiveTime(
        IReadOnlyList<(PocketSerialTestContext Context, PocketSerialCard Card)>? contextCards,
        IReadOnlyList<PocketSerialTestContext> contexts,
        bool jumpIdleEvents)
    {
        if (contextCards is null)
        {
            return false;
        }

        foreach (PocketSerialTestContext context in contexts)
        {
            if (context.HasPostedWork)
            {
                return false;
            }
        }

        bool advanced = false;
        foreach ((PocketSerialTestContext context, PocketSerialCard card) in contextCards)
        {
            if ((card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0)
            {
                continue;
            }

            bool receiveBusy = card.ReceiveFifoCount > 0 || card.ReceiveShifterBusy;
            if (receiveBusy)
            {
                PumpAndAdvanceReceive(context);
                advanced = true;
                continue;
            }

            if (jumpIdleEvents && context.HasPendingEvent)
            {
                context.JumpToNextEventAndDispatch();
                advanced = true;
            }
        }

        return advanced;
    }

    private static WaitHandle[] CollectHandles(
        IReadOnlyList<PocketSerialTestContext> contexts,
        ManualResetEventSlim[]? signals)
    {
        IEnumerable<WaitHandle> handles = contexts.Select(context => context.PostedWorkWaitHandle);
        return signals is { Length: > 0 }
            ? [.. handles, .. signals.Select(signal => signal.WaitHandle)]
            : [.. handles];
    }

    private static void ResetSignals(ManualResetEventSlim[]? signals)
    {
        if (signals is null)
        {
            return;
        }

        foreach (ManualResetEventSlim signal in signals)
        {
            signal.Reset();
        }
    }

    private static void WaitForSockets(
        Socket[] sockets,
        ManualResetEventSlim socketReady,
        ManualResetEventSlim rearmSockets,
        DateTime deadline,
        CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && DateTime.UtcNow < deadline)
            {
                if (!AnySocketReadable(sockets))
                {
                    TimeSpan remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero)
                    {
                        return;
                    }

                    var readable = new List<Socket>(sockets);
                    int microseconds = (int)Math.Clamp(
                        Math.Min(remaining.TotalMilliseconds, 100.0) * 1000.0,
                        0,
                        int.MaxValue);
                    Socket.Select(readable, null, null, microseconds);
                    continue;
                }

                socketReady.Set();
                WaitHandle.WaitAny([rearmSockets.WaitHandle, token.WaitHandle]);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                rearmSockets.Reset();
            }
        }
        catch (SocketException)
        {
            socketReady.Set();
        }
        catch (ObjectDisposedException)
        {
            socketReady.Set();
        }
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