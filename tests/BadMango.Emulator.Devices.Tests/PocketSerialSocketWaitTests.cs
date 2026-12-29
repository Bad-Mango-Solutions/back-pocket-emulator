// <copyright file="PocketSerialSocketWaitTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net;
using System.Net.Sockets;

/// <summary>
/// Coverage for the shared PocketSerial socket wait.
/// </summary>
[TestFixture]
public sealed class PocketSerialSocketWaitTests
{
    /// <summary>
    /// Verifies <c>ReadPeerBytes</c> collects a payload that arrives in two parts.
    /// </summary>
    [Test]
    public void ReadPeerBytes_SplitPayload_ReturnsBothParts()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var writer = new TcpClient();
        writer.Connect(IPAddress.Loopback, port);
        using TcpClient readerClient = listener.AcceptTcpClient();
        listener.Stop();

        var context = new PocketSerialTestContext();
        NetworkStream reader = readerClient.GetStream();
        NetworkStream writerStream = writer.GetStream();
        using var waitingAgain = new ManualResetEventSlim(false);
        byte[]? received = null;
        var readerThread = new Thread(() =>
        {
            byte[] first = PocketSerialTestHelpers.ReadPeerBytes(context, reader, 1);
            waitingAgain.Set();
            byte[] second = PocketSerialTestHelpers.ReadPeerBytes(context, reader, 1);
            received = [first[0], second[0]];
        })
        {
            IsBackground = true,
            Name = "pocketserial-split-read",
        };
        readerThread.Start();
        writerStream.WriteByte(0x31);
        writerStream.Flush();
        Assert.That(waitingAgain.Wait(TimeSpan.FromSeconds(5)), Is.True);

        writerStream.WriteByte(0x32);
        writerStream.Flush();
        Assert.That(readerThread.Join(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(received, Is.EqualTo(new byte[] { 0x31, 0x32 }));
    }
}