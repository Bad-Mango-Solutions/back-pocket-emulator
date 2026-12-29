// <copyright file="PocketSerialSocketWaitTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net;
using System.Net.Sockets;

using BadMango.Emulator.Core.Configuration;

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
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var writer = new TcpClient();
        writer.Connect(IPAddress.Loopback, port);
        using TcpClient readerClient = listener.AcceptTcpClient();
        listener.Stop();

        using PocketSerialLiveCard live = PocketSerialLiveCard.Start(new PocketSerialConfig());
        NetworkStream reader = readerClient.GetStream();
        NetworkStream writerStream = writer.GetStream();
        writerStream.WriteByte(0x31);
        writerStream.Flush();

        byte[]? received = null;
        var readerThread = new Thread(() => received = PocketSerialTestHelpers.ReadPeerBytes(live, reader, 2))
        {
            IsBackground = true,
            Name = "pocketserial-split-read",
        };
        readerThread.Start();
        DateTime consumedDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (reader.DataAvailable && DateTime.UtcNow < consumedDeadline)
        {
            // Wait until the helper has consumed the first part.
        }

        Assert.That(reader.DataAvailable, Is.False);

        writerStream.WriteByte(0x32);
        writerStream.Flush();
        Assert.That(readerThread.Join(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(received, Is.EqualTo(new byte[] { 0x31, 0x32 }));
    }
}