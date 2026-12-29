// <copyright file="TcpSerialSessionManagerTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Net;
using System.Net.Sockets;

using Serilog.Core;

/// <summary>
/// Unit coverage for TCP session worker startup.
/// </summary>
[TestFixture]
public sealed class TcpSerialSessionManagerTests
{
    /// <summary>
    /// Verifies a close during session-up announce does not start workers.
    /// </summary>
    /// <param name="notifyDisconnect">Whether the close requests a disconnect announcement.</param>
    [TestCase(false)]
    [TestCase(true)]
    public void BeginSession_CloseDuringAnnounce_DoesNotStartWorkers(bool notifyDisconnect)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, port);
        using TcpClient accepted = listener.AcceptTcpClient();
        listener.Stop();

        var gate = new Lock();
        var owner = new ClosingOwner(notifyDisconnect);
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
        owner.Manager = manager;
        manager.Lifetime = lifetime;

        manager.BeginSession(accepted);

        Assert.That(owner.ClosedSession, Is.Not.Null);
        Assert.That(owner.ClosedSession!.ReadThread, Is.Null);
        Assert.That(owner.ClosedSession.WriteThread, Is.Null);
        if (notifyDisconnect)
        {
            Assert.That(owner.Announcements, Is.EqualTo(new[] { "up", "disconnect" }));
        }

        manager.Dispose();
    }

    private sealed class ClosingOwner : ITcpSerialSessionOwner
    {
        private readonly bool closeNotifiesDisconnect;

        public ClosingOwner(bool closeNotifiesDisconnect)
        {
            this.closeNotifiesDisconnect = closeNotifiesDisconnect;
        }

        public TcpSerialSessionManager? Manager { get; set; }

        public TcpSerialSession? ClosedSession { get; private set; }

        public List<string> Announcements { get; } = [];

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
            Announcements.Add("up");
            ClosedSession = Manager!.Session;
            Manager.CloseSession(ClosedSession!, closeNotifiesDisconnect, reason: "announce-close");
        }

        public void AnnounceDisconnect() => Announcements.Add("disconnect");

        public bool ShouldAnnounceDisconnect(bool notifyDisconnect) => notifyDisconnect;
    }
}