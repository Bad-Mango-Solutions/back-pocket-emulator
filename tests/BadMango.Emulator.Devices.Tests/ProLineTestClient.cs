// <copyright file="ProLineTestClient.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net.Sockets;
using System.Text;

/// <summary>
/// Telnet or raw Hayes client that owns unread ProLine payload bytes.
/// </summary>
internal sealed class ProLineTestClient : IDisposable
{
    private readonly TcpClient socket;
    private readonly TelnetTestClient? telnet;
    private readonly List<byte> unread = [];
    private readonly List<byte> captured = [];
    private int telnetConsumed;
    private bool binary;
    private bool disposed;

    private ProLineTestClient(TcpClient socket, TelnetTestClient? telnet)
    {
        this.socket = socket;
        this.telnet = telnet;
    }

    /// <summary>
    /// Gets the unread payload bytes.
    /// </summary>
    public IReadOnlyList<byte> Unread => unread;

    /// <summary>
    /// Gets every payload byte received so far.
    /// </summary>
    public IReadOnlyList<byte> Captured => captured;

    /// <summary>
    /// Gets the recorded telnet binary offer, or an empty list in raw mode.
    /// </summary>
    public IReadOnlyList<byte> BinaryOffer => telnet is null ? [] : telnet.BinaryOffer;

    /// <summary>
    /// Gets a value indicating whether this client speaks telnet.
    /// </summary>
    public bool IsTelnet => telnet is not null;

    /// <summary>
    /// Connects a telnet client that ignores the binary offer.
    /// </summary>
    /// <param name="port">The Hayes listen port.</param>
    /// <returns>The connected client.</returns>
    public static ProLineTestClient ConnectTelnet(int port)
    {
        TelnetTestClient client = TelnetTestClient.Connect(port, answerBinary: false);
        return new ProLineTestClient(client.Client, client);
    }

    /// <summary>
    /// Connects a raw client. Every byte is payload.
    /// </summary>
    /// <param name="port">The Hayes listen port.</param>
    /// <returns>The connected client.</returns>
    public static ProLineTestClient ConnectRaw(int port)
        => new(PocketSerialTestHelpers.ConnectLoopback(port), telnet: null);

    /// <summary>
    /// Marks telnet binary mode as enabled so later lines end with CR only.
    /// </summary>
    public void EnableBinary() => binary = true;

    /// <summary>
    /// Reads available payload bytes into the unread buffer.
    /// </summary>
    public void Pump()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (telnet is not null)
        {
            telnet.Pump();
            while (telnetConsumed < telnet.Data.Count)
            {
                Append(telnet.Data[telnetConsumed]);
                telnetConsumed++;
            }

            return;
        }

        PocketSerialTestHelpers.ReadAvailable(socket, Append);
    }

    /// <summary>
    /// Writes payload bytes, encoding telnet IAC when needed.
    /// </summary>
    /// <param name="payload">The payload to send.</param>
    public void Write(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ObjectDisposedException.ThrowIf(disposed, this);
        if (telnet is not null)
        {
            telnet.Write(payload);
            return;
        }

        PocketSerialTestHelpers.WriteAll(socket.GetStream(), payload);
    }

    /// <summary>
    /// Writes raw bytes without telnet payload encoding.
    /// </summary>
    /// <param name="bytes">The bytes to send.</param>
    public void WriteRaw(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ObjectDisposedException.ThrowIf(disposed, this);
        if (telnet is not null)
        {
            telnet.WriteRaw(bytes);
            return;
        }

        PocketSerialTestHelpers.WriteAll(socket.GetStream(), bytes);
    }

    /// <summary>
    /// Writes <paramref name="text"/> followed by the current line ending.
    /// </summary>
    /// <param name="text">The line to send.</param>
    public void WriteLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Write(Encoding.ASCII.GetBytes(text));
        Write(telnet is not null && !binary ? [0x0D, 0x00] : [0x0D]);
    }

    /// <summary>
    /// Writes ASCII text with no line ending.
    /// </summary>
    /// <param name="text">The text to send.</param>
    public void WriteText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Write(Encoding.ASCII.GetBytes(text));
    }

    /// <summary>
    /// Returns whether the peer has closed and no unread socket bytes remain.
    /// </summary>
    /// <returns><see langword="true"/> when the connection is closed.</returns>
    public bool IsPeerClosed()
        => PocketSerialTestHelpers.IsPeerClosed(socket);

    /// <summary>
    /// Returns the next unread payload byte, or <see langword="null"/> when empty.
    /// </summary>
    /// <returns>The next unread byte.</returns>
    public byte? TryDequeueUnread()
    {
        if (unread.Count == 0)
        {
            return null;
        }

        byte value = unread[0];
        unread.RemoveAt(0);
        return value;
    }

    /// <summary>
    /// Drops unread bytes through <paramref name="count"/> bytes.
    /// </summary>
    /// <param name="count">The number of leading unread bytes to consume.</param>
    public void Consume(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, unread.Count);
        unread.RemoveRange(0, count);
    }

    /// <summary>
    /// Decodes unread bytes as ASCII.
    /// </summary>
    /// <returns>The unread ASCII text.</returns>
    public string UnreadAscii()
        => Encoding.ASCII.GetString([.. unread]);

    /// <summary>
    /// Returns the unread payload after the last CR or LF, decoded as ASCII.
    /// </summary>
    /// <returns>The remote prompt text.</returns>
    public string RemotePrompt()
    {
        int start = 0;
        for (int i = 0; i < unread.Count; i++)
        {
            if (unread[i] is 0x0D or 0x0A)
            {
                start = i + 1;
            }
        }

        return Encoding.ASCII.GetString([.. unread.Skip(start)]);
    }

    /// <summary>
    /// Returns captured payload bytes as hex.
    /// </summary>
    /// <returns>The hex dump.</returns>
    public string CapturedHex()
        => Convert.ToHexString([.. captured]);

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (telnet is not null)
        {
            telnet.Dispose();
            return;
        }

        socket.Dispose();
    }

    private void Append(byte value)
    {
        unread.Add(value);
        captured.Add(value);
    }
}