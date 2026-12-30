// <copyright file="XmodemTestTransfer.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

/// <summary>
/// Checksum XMODEM sender and receiver used by the ProLine acceptance fixture.
/// </summary>
internal sealed class XmodemTestTransfer
{
    /// <summary>
    /// Start of a 128-byte data block.
    /// </summary>
    public const byte Soh = 0x01;

    /// <summary>
    /// End of transmission.
    /// </summary>
    public const byte Eot = 0x04;

    /// <summary>
    /// Positive acknowledgement.
    /// </summary>
    public const byte Ack = 0x06;

    /// <summary>
    /// Negative acknowledgement.
    /// </summary>
    public const byte Nak = 0x15;

    /// <summary>
    /// Cancel the transfer.
    /// </summary>
    public const byte Can = 0x18;

    /// <summary>
    /// Padding byte for a short last block.
    /// </summary>
    public const byte Pad = 0x1A;

    /// <summary>
    /// CRC-mode start request. Checksum XMODEM rejects this byte.
    /// </summary>
    public const byte CrcRequest = 0x43;

    private const int BlockSize = 128;
    private const int PacketBodySize = 131;
    private const int MaxConsecutiveErrors = 10;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(3);

    private readonly Action<byte[]> write;
    private readonly Func<TimeSpan, byte?> read;

    /// <summary>
    /// Initializes a new instance of the <see cref="XmodemTestTransfer"/> class.
    /// </summary>
    /// <param name="write">Writes payload bytes to the peer.</param>
    /// <param name="read">
    /// Returns the next payload byte, or <see langword="null"/> when none arrived
    /// within the given time.
    /// </param>
    public XmodemTestTransfer(Action<byte[]> write, Func<TimeSpan, byte?> read)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(read);
        this.write = write;
        this.read = read;
    }

    /// <summary>
    /// Sends <paramref name="payload"/> with checksum XMODEM.
    /// </summary>
    /// <param name="payload">The bytes to send.</param>
    public void Send(ReadOnlySpan<byte> payload)
    {
        WaitForStartNak();
        int offset = 0;
        byte blockNumber = 1;
        while (offset < payload.Length)
        {
            TransmitUntilAck(BuildPacket(payload, offset, blockNumber));
            offset += BlockSize;
            blockNumber = NextBlockNumber(blockNumber);
        }

        TransmitUntilAck([Eot]);
    }

    /// <summary>
    /// Receives a checksum XMODEM transfer, including pad bytes on the last block.
    /// </summary>
    /// <returns>The received bytes, padded to a multiple of 128.</returns>
    public byte[] Receive()
    {
        write([Nak]);
        WaitForStartSoh();
        var received = new List<byte>();
        byte expected = 1;
        byte? previous = null;
        int consecutiveErrors = 0;
        while (true)
        {
            byte[] body = ReadPacketBody();
            byte blockNumber = body[0];
            byte complement = body[1];
            ReadOnlySpan<byte> data = body.AsSpan(2, BlockSize);
            byte checksum = body[2 + BlockSize];
            bool valid = complement == (byte)~blockNumber && Checksum(data) == checksum;
            if (valid && blockNumber == expected)
            {
                received.AddRange(data.ToArray());
                write([Ack]);
                previous = expected;
                expected = NextBlockNumber(expected);
                consecutiveErrors = 0;
                WaitForBlockStart(ref consecutiveErrors, out bool finished);
                if (finished)
                {
                    return [.. received];
                }

                continue;
            }

            if (valid && previous is byte prior && blockNumber == prior)
            {
                write([Ack]);
                consecutiveErrors = 0;
                WaitForBlockStart(ref consecutiveErrors, out bool finished);
                if (finished)
                {
                    return [.. received];
                }

                continue;
            }

            consecutiveErrors = FailAfterErrors(consecutiveErrors);
            write([Nak]);
            WaitForBlockStart(ref consecutiveErrors, out bool aborted);
            if (aborted)
            {
                return [.. received];
            }
        }
    }

    private static byte[] BuildPacket(ReadOnlySpan<byte> payload, int offset, byte blockNumber)
    {
        byte[] packet = new byte[4 + BlockSize];
        packet[0] = Soh;
        packet[1] = blockNumber;
        packet[2] = (byte)~blockNumber;
        int remaining = payload.Length - offset;
        int copy = remaining < BlockSize ? remaining : BlockSize;
        payload.Slice(offset, copy).CopyTo(packet.AsSpan(3));
        for (int i = copy; i < BlockSize; i++)
        {
            packet[3 + i] = Pad;
        }

        packet[^1] = Checksum(packet.AsSpan(3, BlockSize));
        return packet;
    }

    private static byte Checksum(ReadOnlySpan<byte> data)
    {
        int sum = 0;
        foreach (byte value in data)
        {
            sum += value;
        }

        return (byte)sum;
    }

    private static byte NextBlockNumber(byte blockNumber)
        => blockNumber == 255 ? (byte)0 : (byte)(blockNumber + 1);

    private void WaitForStartNak()
    {
        while (true)
        {
            byte? value = read(ReadTimeout);
            if (value is null)
            {
                continue;
            }

            if (value == Can || value == CrcRequest)
            {
                throw new InvalidOperationException($"XMODEM sender failed on start byte ${value:X2}.");
            }

            if (value == Nak)
            {
                return;
            }
        }
    }

    private void TransmitUntilAck(byte[] packet)
    {
        int consecutiveNaks = 0;
        write(packet);
        while (true)
        {
            byte? value = read(ReadTimeout);
            if (value is null)
            {
                continue;
            }

            if (value == Ack)
            {
                return;
            }

            if (value == Can)
            {
                throw new InvalidOperationException("XMODEM sender received CAN.");
            }

            if (value != Nak)
            {
                continue;
            }

            consecutiveNaks++;
            if (consecutiveNaks >= MaxConsecutiveErrors)
            {
                write([Can, Can]);
                throw new InvalidOperationException("XMODEM sender failed after ten NAKs.");
            }

            write(packet);
        }
    }

    private void WaitForStartSoh()
    {
        while (true)
        {
            byte? value = read(ReadTimeout);
            if (value is null)
            {
                write([Nak]);
                continue;
            }

            if (value == Can)
            {
                throw new InvalidOperationException("XMODEM receiver received CAN.");
            }

            if (value == Soh)
            {
                return;
            }
        }
    }

    private byte[] ReadPacketBody()
    {
        byte[] body = new byte[PacketBodySize];
        for (int i = 0; i < PacketBodySize; i++)
        {
            body[i] = ReadRequired();
        }

        return body;
    }

    private byte ReadRequired()
    {
        while (true)
        {
            byte? value = read(ReadTimeout);
            if (value is byte next)
            {
                return next;
            }
        }
    }

    private void WaitForBlockStart(ref int consecutiveErrors, out bool finished)
    {
        finished = false;
        while (true)
        {
            byte next = ReadRequired();
            if (next == Soh)
            {
                return;
            }

            if (next == Eot)
            {
                write([Ack]);
                finished = true;
                return;
            }

            if (next == Can)
            {
                throw new InvalidOperationException("XMODEM receiver received CAN.");
            }

            consecutiveErrors = FailAfterErrors(consecutiveErrors);
            write([Nak]);
        }
    }

    private int FailAfterErrors(int consecutiveErrors)
    {
        consecutiveErrors++;
        if (consecutiveErrors >= MaxConsecutiveErrors)
        {
            write([Can, Can]);
            throw new InvalidOperationException("XMODEM receiver failed after ten errors.");
        }

        return consecutiveErrors;
    }
}