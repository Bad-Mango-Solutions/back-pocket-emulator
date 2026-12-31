// <copyright file="PocketSerialTestHelpers.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net;
using System.Net.Sockets;
using System.Text;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;

/// <summary>
/// Shared PocketSerial test helpers for guest I/O, sockets, and bus access.
/// </summary>
internal static class PocketSerialTestHelpers
{
    /// <summary>
    /// Builds a decomposed data-read access.
    /// </summary>
    /// <param name="address">The bus address.</param>
    /// <param name="cycle">The access cycle.</param>
    /// <returns>The bus access.</returns>
    public static BusAccess DataRead(Addr address, ulong cycle = 0)
        => CreateAccess(address, 0, AccessIntent.DataRead, AccessFlags.None, BusAccessMode.Decomposed, 0, cycle);

    /// <summary>
    /// Builds a decomposed data-write access.
    /// </summary>
    /// <param name="address">The bus address.</param>
    /// <param name="value">The written byte.</param>
    /// <param name="cycle">The access cycle.</param>
    /// <returns>The bus access.</returns>
    public static BusAccess DataWrite(Addr address, byte value, ulong cycle = 0)
        => CreateAccess(address, value, AccessIntent.DataWrite, AccessFlags.None, BusAccessMode.Decomposed, 0, cycle);

    /// <summary>
    /// Builds a decomposed debug-read access.
    /// </summary>
    /// <param name="address">The bus address.</param>
    /// <param name="cycle">The access cycle.</param>
    /// <returns>The bus access.</returns>
    public static BusAccess DebugRead(Addr address, ulong cycle = 0)
        => CreateAccess(address, 0, AccessIntent.DebugRead, AccessFlags.NoSideEffects, BusAccessMode.Decomposed, 0, cycle);

    /// <summary>
    /// Builds a decomposed debug-write access.
    /// </summary>
    /// <param name="address">The bus address.</param>
    /// <param name="value">The written byte.</param>
    /// <param name="cycle">The access cycle.</param>
    /// <returns>The bus access.</returns>
    public static BusAccess DebugWrite(Addr address, byte value, ulong cycle = 0)
        => CreateAccess(address, value, AccessIntent.DebugWrite, AccessFlags.NoSideEffects, BusAccessMode.Decomposed, 0, cycle);

    /// <summary>
    /// Builds an atomic interrupt-test access.
    /// </summary>
    /// <param name="address">The bus address.</param>
    /// <param name="intent">The access intent.</param>
    /// <param name="flags">The access flags.</param>
    /// <param name="cycle">The access cycle.</param>
    /// <returns>The bus access.</returns>
    public static BusAccess Access(ushort address, AccessIntent intent, AccessFlags flags, ulong cycle)
        => CreateAccess(address, 0, intent, flags, BusAccessMode.Atomic, 1, cycle);

    /// <summary>
    /// Returns whether the card receive path has no queued, shifting, or holding byte.
    /// </summary>
    /// <param name="card">The card to inspect.</param>
    /// <returns><see langword="true"/> when receive is idle.</returns>
    public static bool ReceiveIdle(PocketSerialCard card)
        => card.ReceiveFifoCount == 0
            && !card.ReceiveShifterBusy
            && (card.Acia.PeekStatus() & Acia6551.StatusRdrf) == 0;

    /// <summary>
    /// Returns whether <paramref name="text"/> contains <paramref name="token"/> and its Hayes terminator.
    /// </summary>
    /// <param name="text">The guest text received so far.</param>
    /// <param name="token">The result token to find.</param>
    /// <param name="numeric">Whether the modem is in numeric result mode.</param>
    /// <returns><see langword="true"/> when the result line is complete.</returns>
    public static bool HayesResultComplete(string text, string token, bool numeric)
    {
        int index = text.IndexOf(token, StringComparison.Ordinal);
        if (index < 0)
        {
            return false;
        }

        int cr = text.IndexOf('\r', index + token.Length);
        if (cr < 0)
        {
            return false;
        }

        return numeric || (cr + 1 < text.Length && text[cr + 1] == '\n');
    }

    /// <summary>
    /// Returns the requested Hayes result through its terminator and stores any suffix in <paramref name="pending"/>.
    /// </summary>
    /// <param name="text">The guest text received so far.</param>
    /// <param name="token">The result token.</param>
    /// <param name="pending">The buffer that keeps unread suffix bytes.</param>
    /// <returns>The result text through its terminator.</returns>
    public static string SplitHayesResult(string text, string token, StringBuilder pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        int end = HayesResultEnd(text, token);
        pending.Clear();
        if (end < text.Length)
        {
            pending.Append(text[end..]);
        }

        return text[..end];
    }

    /// <summary>
    /// Returns the index immediately after the Hayes terminator that follows <paramref name="token"/>.
    /// </summary>
    /// <param name="text">The completed guest text.</param>
    /// <param name="token">The result token.</param>
    /// <returns>The index after the terminator, or the text length when none is present.</returns>
    public static int HayesResultEnd(string text, string token)
    {
        int index = text.IndexOf(token, StringComparison.Ordinal);
        if (index < 0)
        {
            return text.Length;
        }

        int cr = text.IndexOf('\r', index + token.Length);
        if (cr < 0)
        {
            return text.Length;
        }

        int end = cr + 1;
        if (end < text.Length && text[end] == '\n')
        {
            end++;
        }

        return end;
    }

    /// <summary>
    /// Enables the ACIA at 9600 8N1 with DTR and RTS asserted.
    /// </summary>
    /// <param name="card">The card to enable.</param>
    public static void EnablePort(PocketSerialCard card)
    {
        card.Acia.WriteControl(0x1E, sideEffectFree: false);
        card.Acia.WriteCommand(0x0B, sideEffectFree: false);
    }

    /// <summary>
    /// Returns 1 when the ACIA holding register is full.
    /// </summary>
    /// <param name="card">The card to inspect.</param>
    /// <returns>The holding-register occupancy.</returns>
    public static int HoldingCount(PocketSerialCard card)
        => (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0 ? 1 : 0;

    /// <summary>
    /// Returns the ACIA command that preserves the card's current RTS state.
    /// </summary>
    /// <param name="card">The card whose RTS line is inspected.</param>
    /// <returns><c>$0B</c> when RTS is asserted; otherwise <c>$01</c>.</returns>
    public static byte CommandPreservingRts(PocketSerialCard card)
        => card.RtsAsserted ? (byte)0x0B : (byte)0x01;

    /// <summary>
    /// Writes every byte and flushes the stream.
    /// </summary>
    /// <param name="stream">The destination stream.</param>
    /// <param name="bytes">The bytes to write.</param>
    public static void WriteAll(NetworkStream stream, byte[] bytes)
    {
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    /// <summary>
    /// Connects a loopback TCP client to <paramref name="port"/>.
    /// </summary>
    /// <param name="port">The listener port.</param>
    /// <returns>The connected client.</returns>
    public static TcpClient ConnectLoopback(int port)
    {
        var client = new TcpClient
        {
            NoDelay = true,
        };
        client.Connect("127.0.0.1", port);
        return client;
    }

    /// <summary>
    /// Reads bytes already available on <paramref name="client"/> without blocking.
    /// </summary>
    /// <param name="client">The connected client.</param>
    /// <param name="receive">The callback for each received byte.</param>
    public static void ReadAvailable(TcpClient client, Action<byte> receive)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(receive);
        NetworkStream stream = client.GetStream();
        while (client.Available > 0)
        {
            int value = stream.ReadByte();
            if (value < 0)
            {
                return;
            }

            receive((byte)value);
        }
    }

    /// <summary>
    /// Returns whether the peer has closed and no unread bytes remain.
    /// </summary>
    /// <param name="client">The connected client.</param>
    /// <returns><see langword="true"/> when the connection is closed.</returns>
    public static bool IsPeerClosed(TcpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.Client.Poll(0, SelectMode.SelectRead) && client.Available == 0;
    }

    /// <summary>
    /// Starts a loopback listener on an ephemeral port.
    /// </summary>
    /// <param name="port">The bound port.</param>
    /// <returns>The started listener.</returns>
    public static TcpListener StartServer(out int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return listener;
    }

    /// <summary>
    /// Accepts one loopback client while pumping <paramref name="live"/>.
    /// </summary>
    /// <param name="live">The live card to pump.</param>
    /// <param name="listener">The listener to accept from.</param>
    /// <returns>The accepted client.</returns>
    public static TcpClient Accept(PocketSerialLiveCard live, TcpListener listener)
    {
        TcpClient? accepted = null;
        PocketSerialLiveCard.WaitUntil(
            () =>
            {
                if (!listener.Pending())
                {
                    return false;
                }

                accepted = listener.AcceptTcpClient();
                accepted.NoDelay = true;
                accepted.ReceiveTimeout = 5000;
                return true;
            },
            live,
            sockets: listener.Server);
        return accepted!;
    }

    /// <summary>
    /// Reads <paramref name="count"/> bytes from a peer stream.
    /// </summary>
    /// <param name="live">The live card to pump.</param>
    /// <param name="stream">The peer stream.</param>
    /// <param name="count">The byte count.</param>
    /// <returns>The received bytes.</returns>
    public static byte[] ReadPeerBytes(PocketSerialLiveCard live, NetworkStream stream, int count)
        => ReadPeerBytes(stream, count, live, context: null);

    /// <summary>
    /// Reads peer bytes while pumping posted work on <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The test context to pump.</param>
    /// <param name="stream">The peer stream.</param>
    /// <param name="count">The byte count.</param>
    /// <returns>The received bytes.</returns>
    public static byte[] ReadPeerBytes(PocketSerialTestContext context, NetworkStream stream, int count)
        => ReadPeerBytes(stream, count, live: null, context);

    /// <summary>
    /// Reads <paramref name="count"/> guest bytes from the ACIA data register.
    /// </summary>
    /// <param name="live">The live card to pump.</param>
    /// <param name="count">The byte count.</param>
    /// <param name="command">The command byte written after each data read.</param>
    /// <param name="pump">Optional extra pump used by harness tests.</param>
    /// <returns>The received bytes.</returns>
    public static byte[] ReadGuestBytes(
        PocketSerialLiveCard live,
        int count,
        Func<PocketSerialCard, byte> command,
        Action? pump = null)
        => ReadGuestBytes(live.Card, count, command, cards: [live], context: null, pump);

    /// <summary>
    /// Reads guest bytes while pumping every live card.
    /// </summary>
    /// <param name="cards">The live cards to pump.</param>
    /// <param name="card">The card whose ACIA is read.</param>
    /// <param name="count">The byte count.</param>
    /// <param name="command">The command byte written after each data read.</param>
    /// <returns>The received bytes.</returns>
    public static byte[] ReadGuestBytes(
        IReadOnlyList<PocketSerialLiveCard> cards,
        PocketSerialCard card,
        int count,
        byte command)
        => ReadGuestBytes(card, count, _ => command, cards, context: null, pump: null);

    /// <summary>
    /// Reads guest bytes while pumping posted work on <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The test context to pump.</param>
    /// <param name="card">The card whose ACIA is read.</param>
    /// <param name="count">The byte count.</param>
    /// <param name="command">The command byte written after each data read.</param>
    /// <param name="pump">Optional extra pump.</param>
    /// <returns>The received bytes.</returns>
    public static byte[] ReadGuestBytes(
        PocketSerialTestContext context,
        PocketSerialCard card,
        int count,
        Func<PocketSerialCard, byte> command,
        Action? pump = null)
        => ReadGuestBytes(card, count, command, cards: null, context, pump);

    /// <summary>
    /// Writes one guest byte and waits for the transmitter to drain.
    /// </summary>
    /// <param name="live">The live card to pump.</param>
    /// <param name="value">The byte to write.</param>
    /// <param name="pumpLive">Whether to advance live receive time after the write.</param>
    public static void WriteGuestByte(PocketSerialLiveCard live, byte value, bool pumpLive = false)
    {
        PocketSerialLiveCard.WaitUntil(() => (live.Card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, live);
        live.Card.Acia.WriteData(value, sideEffectFree: false);
        live.Context.Pump();
        live.Context.AdvanceTransmit(live.Card);
        live.Context.Pump();
        if (pumpLive)
        {
            live.Context.PumpLive(live.Card);
        }

        PocketSerialLiveCard.WaitUntil(() => (live.Card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, live);
    }

    /// <summary>
    /// Writes one guest byte while pumping every live card.
    /// </summary>
    /// <param name="cards">The live cards to pump.</param>
    /// <param name="card">The card whose ACIA is written.</param>
    /// <param name="value">The byte to write.</param>
    public static void WriteGuestByte(IReadOnlyList<PocketSerialLiveCard> cards, PocketSerialCard card, byte value)
    {
        PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, cards);
        card.Acia.WriteData(value, sideEffectFree: false);
        foreach (PocketSerialLiveCard session in cards)
        {
            session.Context.Pump();
            session.Context.AdvanceTransmit(session.Card);
            session.Context.Pump();
        }

        PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, cards);
    }

    /// <summary>
    /// Writes one guest byte while pumping posted work on <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The test context to pump.</param>
    /// <param name="card">The card whose ACIA is written.</param>
    /// <param name="value">The byte to write.</param>
    /// <param name="live">Optional live card used when the harness is not active.</param>
    public static void WriteGuestByte(
        PocketSerialTestContext context,
        PocketSerialCard card,
        byte value,
        PocketSerialLiveCard? live)
    {
        WaitTransmitReady(context, card, live);
        card.Acia.WriteData(value, sideEffectFree: false);
        context.Pump();
        context.AdvanceTransmit(card);
        context.Pump();
        WaitTransmitReady(context, card, live);
    }

    /// <summary>
    /// Asserts that a peer read returns EOF or a closed-socket error.
    /// </summary>
    /// <param name="client">The peer client.</param>
    public static void AssertPeerClosed(TcpClient client)
    {
        client.ReceiveTimeout = 2000;
        try
        {
            int read = client.GetStream().ReadByte();
            Assert.That(read, Is.EqualTo(-1), "A closed peer returns EOF.");
        }
        catch (IOException ex) when (IsClosedPeer(ex))
        {
            Assert.That(ex.InnerException, Is.InstanceOf<SocketException>());
        }
    }

    /// <summary>
    /// Drains a peer stream until it closes.
    /// </summary>
    /// <param name="client">The peer client.</param>
    public static void DrainUntilClosed(TcpClient client)
    {
        client.ReceiveTimeout = 2000;
        NetworkStream stream = client.GetStream();
        byte[] buffer = new byte[1024];
        try
        {
            while (stream.Read(buffer, 0, buffer.Length) > 0)
            {
                // Drain leftover negotiation replies until the closed peer returns EOF.
            }
        }
        catch (IOException ex) when (IsClosedPeer(ex))
        {
            Assert.That(ex.InnerException, Is.InstanceOf<SocketException>());
        }
    }

    /// <summary>
    /// Sends an AT command, optionally draining Hayes echo.
    /// </summary>
    /// <param name="live">The live card to pump.</param>
    /// <param name="command">The AT command without CR.</param>
    /// <param name="pumpLive">Whether each guest write advances live receive time.</param>
    /// <param name="commandEchoEnabled">Current Hayes echo state.</param>
    /// <param name="drainEcho">Optional override for whether this command waits for echo.</param>
    /// <param name="drainOneEcho">Drains one echoed byte when echo is enabled.</param>
    public static void SendAt(
        PocketSerialLiveCard live,
        string command,
        bool pumpLive = false,
        bool commandEchoEnabled = false,
        bool? drainEcho = null,
        Action? drainOneEcho = null)
    {
        bool waitForEcho = drainOneEcho is not null && (drainEcho ?? commandEchoEnabled);
        foreach (char ch in command)
        {
            WriteGuestByte(live, (byte)ch, pumpLive);
            if (waitForEcho)
            {
                drainOneEcho!();
            }
        }

        WriteGuestByte(live, 0x0D, pumpLive);
        if (waitForEcho)
        {
            drainOneEcho!();
        }
    }

    /// <summary>
    /// Updates Hayes echo state after an AT command.
    /// </summary>
    /// <param name="command">The AT command that was sent.</param>
    /// <param name="commandEchoEnabled">The echo flag to update.</param>
    public static void UpdateCommandEcho(string command, ref bool commandEchoEnabled)
    {
        if (command.Contains("ATE0", StringComparison.OrdinalIgnoreCase))
        {
            commandEchoEnabled = false;
        }

        if (command.Contains("ATE1", StringComparison.OrdinalIgnoreCase)
            || command.Equals("ATZ", StringComparison.OrdinalIgnoreCase))
        {
            commandEchoEnabled = true;
        }
    }

    /// <summary>
    /// Disables Hayes command echo and waits for OK.
    /// </summary>
    /// <param name="live">The live card to pump.</param>
    /// <param name="readOk">Reads the OK result.</param>
    /// <param name="pumpLive">Whether each guest write advances live receive time.</param>
    /// <param name="commandEchoEnabled">Current Hayes echo state.</param>
    /// <param name="drainOneEcho">Drains one echoed byte when echo is enabled.</param>
    public static void DisableEcho(
        PocketSerialLiveCard live,
        Action readOk,
        bool pumpLive = false,
        bool commandEchoEnabled = false,
        Action? drainOneEcho = null)
    {
        SendAt(live, "ATE0", pumpLive, commandEchoEnabled, drainEcho: null, drainOneEcho);
        readOk();
    }

    private static bool IsClosedPeer(IOException exception)
        => exception.InnerException is SocketException socket
            && socket.SocketErrorCode is SocketError.ConnectionReset
                or SocketError.ConnectionAborted
                or SocketError.Shutdown
                or SocketError.Disconnecting
                or SocketError.OperationAborted
                or SocketError.NetworkReset;

    private static byte[] ReadPeerBytes(
        NetworkStream stream,
        int count,
        PocketSerialLiveCard? live,
        PocketSerialTestContext? context)
    {
        byte[] buffer = new byte[count];
        int offset = 0;
        if (live is not null)
        {
            PocketSerialLiveCard.WaitUntil(
                () =>
                {
                    if (stream.DataAvailable)
                    {
                        offset += stream.Read(buffer, offset, count - offset);
                    }

                    return offset >= count;
                },
                live,
                sockets: stream.Socket);
        }
        else
        {
            PocketSerialLiveCard.WaitUntil(
                () =>
                {
                    if (stream.DataAvailable)
                    {
                        offset += stream.Read(buffer, offset, count - offset);
                    }

                    return offset >= count;
                },
                context!,
                sockets: stream.Socket);
        }

        return buffer;
    }

    private static byte[] ReadGuestBytes(
        PocketSerialCard card,
        int count,
        Func<PocketSerialCard, byte> command,
        IReadOnlyList<PocketSerialLiveCard>? cards,
        PocketSerialTestContext? context,
        Action? pump)
    {
        byte[] buffer = new byte[count];
        for (int i = 0; i < count; i++)
        {
            if (cards is not null)
            {
                PocketSerialLiveCard.WaitUntil(
                    () =>
                    {
                        pump?.Invoke();
                        return (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0;
                    },
                    cards);
            }
            else
            {
                PocketSerialLiveCard.WaitUntil(
                    () =>
                    {
                        pump?.Invoke();
                        return (card.Acia.PeekStatus() & Acia6551.StatusRdrf) != 0;
                    },
                    context!);
            }

            buffer[i] = card.Acia.ReadData(sideEffectFree: false);
            card.Acia.WriteCommand(command(card), sideEffectFree: false);
            pump?.Invoke();
        }

        return buffer;
    }

    private static void WaitTransmitReady(
        PocketSerialTestContext context,
        PocketSerialCard card,
        PocketSerialLiveCard? live)
    {
        if (live is not null)
        {
            PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, live);
            return;
        }

        PocketSerialLiveCard.WaitUntil(() => (card.Acia.PeekStatus() & Acia6551.StatusTdre) != 0, context);
    }

    private static BusAccess CreateAccess(
        Addr address,
        byte value,
        AccessIntent intent,
        AccessFlags flags,
        BusAccessMode mode,
        int sourceId,
        ulong cycle)
        => new(
            Address: address,
            Value: value,
            WidthBits: 8,
            Mode: mode,
            EmulationFlag: true,
            Intent: intent,
            SourceId: sourceId,
            Cycle: cycle,
            Flags: flags);
}