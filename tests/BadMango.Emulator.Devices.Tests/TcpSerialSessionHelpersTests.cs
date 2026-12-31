// <copyright file="TcpSerialSessionHelpersTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net;
using System.Net.Sockets;

using Serilog.Core;

/// <summary>
/// Unit coverage for disposed-client TCP session helpers and read-loop survival.
/// </summary>
[TestFixture]
public sealed class TcpSerialSessionHelpersTests
{
    /// <summary>
    /// Verifies <see cref="TcpSerialSessionHelpers.PeerClosed"/> treats a disposed client as closed.
    /// </summary>
    [Test]
    public void PeerClosed_DisposedClient_ReturnsTrue()
    {
        var client = new TcpClient();
        client.Dispose();
        Assert.That(client.Client, Is.Null);
        Assert.That(TcpSerialSessionHelpers.PeerClosed(client), Is.True);
    }

    /// <summary>
    /// Verifies closing a session from another thread while the read loop waits does not crash.
    /// </summary>
    [Test]
    public void CloseSession_WhileReadLoopWaits_ClosesSessionWithoutCrashing()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var peer = new TcpClient();
        peer.Connect(IPAddress.Loopback, port);
        using TcpClient accepted = listener.AcceptTcpClient();
        listener.Stop();

        var gate = new Lock();
        var owner = new PassiveOwner();
        using var lifetime = new CancellationTokenSource();
        var manager = new TcpSerialSessionManager(
            gate,
            owner,
            Logger.None,
            telnetMode: false,
            honorRts: false,
            observeIncomingBreak: false,
            stripNullAfterCr: false,
            stripLfAfterCr: false,
            "pocketserial-test-read",
            "pocketserial-test-write",
            sessionInitiatedNotifyDisconnect: true);
        manager.Lifetime = lifetime;
        using var reached = new ManualResetEventSlim(false);
        using var hold = new ManualResetEventSlim(false);
        manager.TestReachedBeforePeerClosed = reached;
        manager.TestHoldBeforePeerClosed = hold;
        manager.BeginSession(accepted);

        TcpSerialSession session = manager.Session
            ?? throw new InvalidOperationException("The session did not start.");
        Assert.That(reached.Wait(TimeSpan.FromSeconds(5)), Is.True);

        try
        {
            var closer = new Thread(() => manager.CloseSession(session, notifyDisconnect: true, reason: "test-close"))
            {
                IsBackground = true,
                Name = "pocketserial-test-close",
            };
            closer.Start();
            Assert.That(closer.Join(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(accepted.Client, Is.Null);
        }
        finally
        {
            hold.Set();
        }

        Assert.That(session.ReadThread, Is.Not.Null);
        Assert.That(session.ReadThread!.Join(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(manager.Session, Is.Null);

        manager.Dispose();
    }

    private sealed class PassiveOwner : ITcpSerialSessionOwner
    {
        public bool CanBeginSession() => true;

        public void OnSessionBeginning()
        {
        }

        public void OnSessionBegan()
        {
        }

        public void OnSessionClosed()
        {
        }

        public void AnnounceSessionUp()
        {
        }

        public void AnnounceDisconnect()
        {
        }

        public bool ShouldAnnounceDisconnect(bool notifyDisconnect) => notifyDisconnect;
    }
}