// <copyright file="XmodemTestTransferTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Collections.Concurrent;

/// <summary>
/// In-memory checksum XMODEM coverage for <see cref="XmodemTestTransfer"/>.
/// </summary>
[TestFixture]
public sealed class XmodemTestTransferTests
{
    private static readonly TimeSpan LoopbackCeiling = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Verifies a multi-block payload round-trips through the sender and receiver.
    /// </summary>
    [Test]
    public void Transfer_MultiBlock_RoundTrips()
    {
        byte[] payload = CreatePayload(300);
        byte[] received = Loopback(payload);
        Assert.That(received.AsSpan(0, payload.Length).ToArray(), Is.EqualTo(payload));
        Assert.That(received, Has.Length.EqualTo(384));
        Assert.That(received.AsSpan(payload.Length).ToArray(), Is.All.EqualTo(XmodemTestTransfer.Pad));
    }

    /// <summary>
    /// Verifies a short last block is padded with <c>$1A</c>.
    /// </summary>
    [Test]
    public void Transfer_PaddedLastBlock_UsesPadByte()
    {
        byte[] payload = [0x10, 0x0D, 0x00, 0xFF];
        var sent = new List<byte>();
        var replies = new Queue<byte>([XmodemTestTransfer.Nak, XmodemTestTransfer.Ack, XmodemTestTransfer.Ack]);
        var transfer = new XmodemTestTransfer(bytes => sent.AddRange(bytes), _ => Dequeue(replies));
        transfer.Send(payload);

        Assert.That(sent[0], Is.EqualTo(XmodemTestTransfer.Soh));
        Assert.That(sent.Skip(3).Take(payload.Length), Is.EqualTo(payload));
        Assert.That(sent.Skip(3 + payload.Length).Take(128 - payload.Length), Is.All.EqualTo(XmodemTestTransfer.Pad));

        byte[] received = ReceiveScript(sent);
        Assert.That(received, Has.Length.EqualTo(128));
        Assert.That(received.AsSpan(0, payload.Length).ToArray(), Is.EqualTo(payload));
        Assert.That(received.AsSpan(payload.Length).ToArray(), Is.All.EqualTo(XmodemTestTransfer.Pad));
    }

    /// <summary>
    /// Verifies the sender skips bytes before the first NAK and the receiver skips bytes before SOH.
    /// </summary>
    [Test]
    public void Transfer_SkippedBytesBeforeNakAndSoh_Succeeds()
    {
        byte[] payload = CreatePayload(128);
        var senderReplies = new Queue<byte>([0x00, 0x7F, XmodemTestTransfer.Nak, XmodemTestTransfer.Ack, XmodemTestTransfer.Ack]);
        var sent = new List<byte>();
        new XmodemTestTransfer(bytes => sent.AddRange(bytes), _ => Dequeue(senderReplies)).Send(payload);

        var receiverInbound = new Queue<byte>([0x11, 0x22]);
        receiverInbound.Enqueue(XmodemTestTransfer.Soh);
        foreach (byte value in sent.Skip(1).Take(131))
        {
            receiverInbound.Enqueue(value);
        }

        receiverInbound.Enqueue(XmodemTestTransfer.Eot);
        var replies = new List<byte>();
        byte[] received = new XmodemTestTransfer(bytes => replies.AddRange(bytes), _ => Dequeue(receiverInbound)).Receive();
        Assert.That(received, Is.EqualTo(payload));
        Assert.That(replies[0], Is.EqualTo(XmodemTestTransfer.Nak));
        Assert.That(replies[^1], Is.EqualTo(XmodemTestTransfer.Ack));
    }

    /// <summary>
    /// Verifies the sender retransmits a block after NAK.
    /// </summary>
    [Test]
    public void Send_ResentBlock_RetriesAfterNak()
    {
        byte[] payload = CreatePayload(10);
        var replies = new Queue<byte>(
        [
            XmodemTestTransfer.Nak,
            XmodemTestTransfer.Nak,
            XmodemTestTransfer.Ack,
            XmodemTestTransfer.Ack,
        ]);
        var sent = new List<byte[]>();
        new XmodemTestTransfer(bytes => sent.Add(bytes), _ => Dequeue(replies)).Send(payload);
        Assert.That(sent, Has.Count.EqualTo(3));
        Assert.That(sent[0], Is.EqualTo(sent[1]));
        Assert.That(sent[2], Is.EqualTo(new byte[] { XmodemTestTransfer.Eot }));
    }

    /// <summary>
    /// Verifies the receiver ACKs and drops a repeat of the previous block.
    /// </summary>
    [Test]
    public void Receive_DroppedRepeat_KeepsFirstCopy()
    {
        byte[] first = CreatePayload(128);
        byte[] packet = BuildPacket(first, 1);
        var inbound = new Queue<byte>();
        inbound.Enqueue(XmodemTestTransfer.Soh);
        foreach (byte value in packet)
        {
            inbound.Enqueue(value);
        }

        inbound.Enqueue(XmodemTestTransfer.Soh);
        foreach (byte value in packet)
        {
            inbound.Enqueue(value);
        }

        inbound.Enqueue(XmodemTestTransfer.Eot);
        var replies = new List<byte>();
        byte[] received = new XmodemTestTransfer(bytes => replies.AddRange(bytes), _ => Dequeue(inbound)).Receive();
        Assert.That(received, Is.EqualTo(first));
        Assert.That(replies.FindAll(value => value == XmodemTestTransfer.Ack), Has.Count.EqualTo(3));
    }

    /// <summary>
    /// Verifies CAN fails both the sender and the receiver.
    /// </summary>
    [Test]
    public void Transfer_Can_Fails()
    {
        var senderReplies = new Queue<byte>([XmodemTestTransfer.Can]);
        InvalidOperationException sender = Assert.Throws<InvalidOperationException>(
            () => new XmodemTestTransfer(_ => { }, _ => Dequeue(senderReplies)).Send([0x41]))!;
        Assert.That(sender.Message, Does.Contain("CAN").Or.Contain("$18"));

        var receiverInbound = new Queue<byte>([XmodemTestTransfer.Can]);
        InvalidOperationException receiver = Assert.Throws<InvalidOperationException>(
            () => new XmodemTestTransfer(_ => { }, _ => Dequeue(receiverInbound)).Receive())!;
        Assert.That(receiver.Message, Does.Contain("CAN"));
    }

    /// <summary>
    /// Verifies the sender cancels after ten NAKs in a row.
    /// </summary>
    [Test]
    public void Send_TenNaks_CancelsAndFails()
    {
        var replies = new Queue<byte>();
        replies.Enqueue(XmodemTestTransfer.Nak);
        for (int i = 0; i < 10; i++)
        {
            replies.Enqueue(XmodemTestTransfer.Nak);
        }

        var sent = new List<byte>();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => new XmodemTestTransfer(bytes => sent.AddRange(bytes), _ => Dequeue(replies)).Send([0x41]))!;
        Assert.That(error.Message, Does.Contain("ten NAKs"));
        Assert.That(sent.TakeLast(2), Is.EqualTo(new byte[] { XmodemTestTransfer.Can, XmodemTestTransfer.Can }));
    }

    private static byte[] Loopback(byte[] payload)
    {
        var toReceiver = new ConcurrentQueue<byte>();
        var toSender = new ConcurrentQueue<byte>();
        DateTime sharedDeadline = DateTime.UtcNow + LoopbackCeiling;
        using var stop = new CancellationTokenSource();
        var sender = new XmodemTestTransfer(
            bytes =>
            {
                foreach (byte value in bytes)
                {
                    toReceiver.Enqueue(value);
                }
            },
            timeout => WaitDequeue(toSender, timeout, sharedDeadline, stop.Token));
        var receiver = new XmodemTestTransfer(
            bytes =>
            {
                foreach (byte value in bytes)
                {
                    toSender.Enqueue(value);
                }
            },
            timeout => WaitDequeue(toReceiver, timeout, sharedDeadline, stop.Token));

        byte[]? received = null;
        Exception? receiverError = null;
        Exception? senderError = null;
        var receiverThread = new Thread(() =>
        {
            try
            {
                received = receiver.Receive();
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or OperationCanceledException)
            {
                receiverError = ex;
                stop.Cancel();
            }
        });
        receiverThread.Start();
        try
        {
            try
            {
                sender.Send(payload);
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or OperationCanceledException)
            {
                senderError = ex;
                stop.Cancel();
            }

            Assert.That(receiverThread.Join(LoopbackCeiling), Is.True, "The XMODEM receiver worker did not finish.");
            Assert.That(receiverError, Is.Null, receiverError?.Message);
            Assert.That(senderError, Is.Null, senderError?.Message);
            Assert.That(received, Is.Not.Null);
            return received!;
        }
        finally
        {
            stop.Cancel();
            receiverThread.Join(LoopbackCeiling);
        }
    }

    private static byte? WaitDequeue(
        ConcurrentQueue<byte> queue,
        TimeSpan timeout,
        DateTime sharedDeadline,
        CancellationToken cancellation)
    {
        DateTime readDeadline = DateTime.UtcNow + timeout;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (DateTime.UtcNow >= sharedDeadline)
            {
                throw new TimeoutException("The XMODEM loopback exceeded its shared deadline.");
            }

            if (queue.TryDequeue(out byte value))
            {
                return value;
            }

            if (DateTime.UtcNow >= readDeadline)
            {
                return null;
            }

            Thread.Yield();
        }
    }

    private static byte[] ReceiveScript(List<byte> sent)
    {
        var inbound = new Queue<byte>();
        foreach (byte value in sent)
        {
            inbound.Enqueue(value);
        }

        if (sent.Count == 0 || sent[^1] != XmodemTestTransfer.Eot)
        {
            inbound.Enqueue(XmodemTestTransfer.Eot);
        }

        return new XmodemTestTransfer(_ => { }, _ => Dequeue(inbound)).Receive();
    }

    private static byte[] BuildPacket(byte[] payload, byte blockNumber)
    {
        byte[] packet = new byte[131];
        packet[0] = blockNumber;
        packet[1] = (byte)~blockNumber;
        payload.CopyTo(packet.AsSpan(2));
        int sum = 0;
        for (int i = 0; i < 128; i++)
        {
            sum += packet[2 + i];
        }

        packet[130] = (byte)sum;
        return packet;
    }

    private static byte[] CreatePayload(int length)
    {
        byte[] payload = new byte[length];
        for (int i = 0; i < length; i++)
        {
            payload[i] = (byte)i;
        }

        return payload;
    }

    private static byte Dequeue(Queue<byte> queue)
        => queue.Count == 0
            ? throw new InvalidOperationException("The in-memory XMODEM queue is empty.")
            : queue.Dequeue();
}