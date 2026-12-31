// <copyright file="TcpSerialSession.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using System.Net.Sockets;

using BadMango.Emulator.Devices.Interfaces;

/// <summary>
/// One connected TCP PocketSerial session: queues, telnet decoding, and socket I/O loops.
/// </summary>
internal sealed class TcpSerialSession
{
    private const int ReadBufferBytes = 512;

    private readonly TcpSerialSessionManager manager;
    private readonly Lock writeGate = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="TcpSerialSession"/> class.
    /// </summary>
    /// <param name="manager">The manager that owns this session.</param>
    /// <param name="client">The connected TCP client.</param>
    /// <param name="cancellation">The session cancellation source.</param>
    /// <param name="observeIncomingBreak">Whether IAC BRK posts an incoming break.</param>
    /// <param name="stripNullAfterCr">Whether a NUL after CR is stripped.</param>
    /// <param name="stripLfAfterCr">Whether an LF after CR is stripped.</param>
    public TcpSerialSession(
        TcpSerialSessionManager manager,
        TcpClient client,
        CancellationTokenSource cancellation,
        bool observeIncomingBreak,
        bool stripNullAfterCr,
        bool stripLfAfterCr)
    {
        this.manager = manager;
        Client = client;
        Stream = client.GetStream();
        Cancellation = cancellation;
        Token = cancellation.Token;
        Telnet = new PocketSerialTelnetCodec(observeIncomingBreak);
        CrFilter = new PocketSerialCrFilter(stripNullAfterCr, stripLfAfterCr);
    }

    /// <summary>
    /// Gets the connected TCP client.
    /// </summary>
    public TcpClient Client { get; }

    /// <summary>
    /// Gets the client network stream.
    /// </summary>
    public NetworkStream Stream { get; }

    /// <summary>
    /// Gets the session cancellation source.
    /// </summary>
    public CancellationTokenSource Cancellation { get; }

    /// <summary>
    /// Gets the session cancellation token.
    /// </summary>
    public CancellationToken Token { get; }

    /// <summary>
    /// Gets decoded guest bytes waiting to post to the card.
    /// </summary>
    public Queue<byte> PendingGuestBytes { get; } = new();

    /// <summary>
    /// Gets encoded bytes waiting to write to the socket.
    /// </summary>
    public Queue<byte> TransmitQueue { get; } = new();

    /// <summary>
    /// Gets or sets the read worker.
    /// </summary>
    public Thread? ReadThread { get; set; }

    /// <summary>
    /// Gets or sets the write worker.
    /// </summary>
    public Thread? WriteThread { get; set; }

    /// <summary>
    /// Gets the telnet codec for this session.
    /// </summary>
    public PocketSerialTelnetCodec Telnet { get; }

    /// <summary>
    /// Gets the inbound CR filter for this session.
    /// </summary>
    public PocketSerialCrFilter CrFilter { get; }

    /// <summary>
    /// Gets or sets the test signal raised when the read loop is about to call <c>PeerClosed</c>.
    /// </summary>
    internal ManualResetEventSlim? TestReachedBeforePeerClosed { get; set; }

    /// <summary>
    /// Gets or sets the test hold released after the reader has reached the <c>PeerClosed</c> seam.
    /// </summary>
    internal ManualResetEventSlim? TestHoldBeforePeerClosed { get; set; }

    /// <summary>
    /// Reads the socket until the session ends.
    /// </summary>
    public void ReadLoop()
    {
        try
        {
            byte[] buffer = new byte[ReadBufferBytes];
            CancellationToken token = Token;
            while (!token.IsCancellationRequested)
            {
                if (!WaitUntilReadable(token))
                {
                    return;
                }

                if (!manager.IsCurrentSession(this))
                {
                    return;
                }

                int read;
                try
                {
                    read = Stream.Read(buffer, 0, buffer.Length);
                }
                catch (IOException)
                {
                    manager.CloseSession(this, manager.SessionInitiatedNotifyDisconnect, "read-failed");
                    return;
                }
                catch (ObjectDisposedException)
                {
                    manager.CloseSession(this, manager.SessionInitiatedNotifyDisconnect, "read-failed");
                    return;
                }
                catch (SocketException)
                {
                    manager.CloseSession(this, manager.SessionInitiatedNotifyDisconnect, "read-failed");
                    return;
                }

                if (read <= 0)
                {
                    manager.CloseSession(this, manager.SessionInitiatedNotifyDisconnect, "peer-closed");
                    return;
                }

                ProcessInbound(buffer.AsSpan(0, read));
            }
        }
        catch (Exception)
        {
            // A background read fault must close the session instead of tearing down the process.
            manager.CloseSession(this, manager.SessionInitiatedNotifyDisconnect, "read-loop-fault");
        }
    }

    /// <summary>
    /// Writes queued bytes to the socket until the session ends.
    /// </summary>
    public void WriteLoop()
    {
        CancellationToken token = Token;
        byte[] chunk = new byte[ReadBufferBytes];
        while (!token.IsCancellationRequested)
        {
            int count = 0;
            lock (manager.Gate)
            {
                if (!manager.IsCurrentSessionUnlocked(this))
                {
                    return;
                }

                while (count < chunk.Length && TransmitQueue.Count > 0)
                {
                    if (manager.TelnetMode
                        && count == chunk.Length - 1
                        && TransmitQueue.Peek() == PocketSerialTelnetCodec.Iac)
                    {
                        break;
                    }

                    chunk[count++] = TransmitQueue.Dequeue();
                }
            }

            if (count == 0)
            {
                manager.WaitForSignal(token);
                continue;
            }

            try
            {
                lock (writeGate)
                {
                    Stream.Write(chunk, 0, count);
                }
            }
            catch (IOException)
            {
                manager.CloseSession(this, manager.SessionInitiatedNotifyDisconnect, "write-failed");
                return;
            }
            catch (ObjectDisposedException)
            {
                manager.CloseSession(this, manager.SessionInitiatedNotifyDisconnect, "write-failed");
                return;
            }
            catch (SocketException)
            {
                manager.CloseSession(this, manager.SessionInitiatedNotifyDisconnect, "write-failed");
                return;
            }
        }
    }

    /// <summary>
    /// Offers telnet binary mode when the transport is in telnet mode.
    /// </summary>
    public void OfferTelnetBinary()
    {
        if (!manager.TelnetMode)
        {
            return;
        }

        List<byte> offer = [];
        Telnet.OfferBinary(offer);
        EnqueueReplies(offer);
    }

    /// <summary>
    /// Enqueues telnet replies, closing the session when the transmit queue would overflow.
    /// </summary>
    /// <param name="replies">The reply bytes.</param>
    public void EnqueueReplies(List<byte> replies)
    {
        bool overflow = false;
        lock (manager.Gate)
        {
            if (!manager.IsCurrentSessionUnlocked(this))
            {
                return;
            }

            if (TransmitQueue.Count + replies.Count > TcpSerialSessionManager.TransmitQueueLimit)
            {
                overflow = true;
            }
            else
            {
                foreach (byte value in replies)
                {
                    TransmitQueue.Enqueue(value);
                }
            }
        }

        if (overflow)
        {
            manager.CloseSession(this, manager.SessionInitiatedNotifyDisconnect, "reply-queue-full");
            return;
        }

        manager.SignalResume();
    }

    /// <summary>
    /// Posts one queued guest byte when RTS and the card accept it.
    /// </summary>
    /// <param name="currentHost">The card host.</param>
    /// <returns><see langword="true"/> when a byte was posted.</returns>
    public bool TryPostNextGuestByte(ISerialTransportHost currentHost)
    {
        if (!manager.AllowsReceive())
        {
            return false;
        }

        byte value;
        lock (manager.Gate)
        {
            if (!manager.IsCurrentSessionUnlocked(this) || PendingGuestBytes.Count == 0)
            {
                return false;
            }

            if (!currentHost.ReceiveCanAccept)
            {
                return false;
            }

            value = PendingGuestBytes.Peek();
        }

        bool accepted;
        try
        {
            accepted = currentHost.PostReceive(value);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        if (!accepted)
        {
            return false;
        }

        lock (manager.Gate)
        {
            if (manager.IsCurrentSessionUnlocked(this) && PendingGuestBytes.Count > 0)
            {
                PendingGuestBytes.Dequeue();
            }
        }

        return true;
    }

    /// <summary>
    /// Returns whether a concurrent flush should retry for this session.
    /// </summary>
    /// <param name="currentHost">The card host.</param>
    /// <returns><see langword="true"/> when another flush pass should run.</returns>
    public bool ShouldRetryGuestFlush(ISerialTransportHost currentHost)
    {
        lock (manager.Gate)
        {
            return manager.IsCurrentSessionUnlocked(this)
                && PendingGuestBytes.Count > 0
                && currentHost.ReceiveCanAccept;
        }
    }

    private void ProcessInbound(ReadOnlySpan<byte> buffer)
    {
        if (!manager.IsCurrentSession(this))
        {
            return;
        }

        List<byte> replies = [];
        List<byte> guest = [];
        bool incomingBreak = false;
        foreach (byte value in buffer)
        {
            guest.Clear();
            if (manager.TelnetMode)
            {
                Telnet.Decode(value, guest, replies, ref incomingBreak);
                CrFilter.SetInboundBinary(Telnet.InboundBinaryActive);
            }
            else
            {
                guest.Add(value);
            }

            foreach (byte guestByte in guest)
            {
                FilterAndQueue(guestByte);
            }
        }

        if (replies.Count > 0)
        {
            EnqueueReplies(replies);
        }

        if (incomingBreak)
        {
            PostBreakToHost();
        }

        manager.FlushPendingGuestBytes(this);
    }

    private void FilterAndQueue(byte value)
    {
        lock (manager.Gate)
        {
            if (!manager.IsCurrentSessionUnlocked(this) || !CrFilter.Accept(value))
            {
                return;
            }

            PendingGuestBytes.Enqueue(value);
        }
    }

    private bool WaitUntilReadable(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (!manager.IsCurrentSession(this))
            {
                return false;
            }

            TestReachedBeforePeerClosed?.Set();
            TestHoldBeforePeerClosed?.Wait();

            if (TcpSerialSessionHelpers.PeerClosed(Client))
            {
                manager.CloseSession(this, manager.SessionInitiatedNotifyDisconnect, "peer-closed");
                return false;
            }

            manager.FlushPendingGuestBytes(this);
            if (CanReadSocket())
            {
                return true;
            }

            manager.RecordReadPause();
            manager.WaitForSignal(token);
        }

        return false;
    }

    private bool CanReadSocket()
    {
        ISerialTransportHost? currentHost = manager.Host;
        if (currentHost is null || !manager.IsCurrentSession(this))
        {
            return false;
        }

        if (!manager.AllowsReceive())
        {
            return false;
        }

        lock (manager.Gate)
        {
            if (!manager.IsCurrentSessionUnlocked(this) || PendingGuestBytes.Count > 0)
            {
                return false;
            }
        }

        return currentHost.ReceiveCanAccept;
    }

    private void PostBreakToHost()
    {
        try
        {
            manager.Host?.PostReceive(0x00, parityError: false, framingError: false, breakCondition: true);
        }
        catch (ObjectDisposedException)
        {
            // Teardown raced with inbound break.
        }
    }
}