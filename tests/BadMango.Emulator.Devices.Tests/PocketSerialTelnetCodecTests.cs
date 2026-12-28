// <copyright file="PocketSerialTelnetCodecTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

/// <summary>
/// Unit tests for shared PocketSerial telnet BINARY negotiation and CR-filter bypass.
/// </summary>
[TestFixture]
public sealed class PocketSerialTelnetCodecTests
{
    private const byte Iac = PocketSerialTelnetCodec.Iac;
    private const byte Will = 251;
    private const byte Wont = 252;
    private const byte Do = 253;
    private const byte Dont = 254;

    /// <summary>
    /// Verifies a new codec offers WILL BINARY and DO BINARY once.
    /// </summary>
    [Test]
    public void OfferBinary_SendsWillAndDoOnce()
    {
        var codec = new PocketSerialTelnetCodec();
        List<byte> replies = [];
        codec.OfferBinary(replies);
        codec.OfferBinary(replies);

        Assert.Multiple(() =>
        {
            Assert.That(replies, Is.EqualTo(new byte[] { Iac, Will, 0, Iac, Do, 0 }));
            Assert.That(codec.InboundBinaryActive, Is.False);
            Assert.That(codec.OutboundBinaryActive, Is.False);
        });
    }

    /// <summary>
    /// Verifies peer acknowledgements of our BINARY offer enable both directions without extra replies.
    /// </summary>
    [Test]
    public void OfferBinary_PeerAcks_EnableWithoutFurtherReplies()
    {
        var codec = new PocketSerialTelnetCodec();
        List<byte> replies = [];
        codec.OfferBinary(replies);
        replies.Clear();

        DecodeAll(codec, [Iac, Do, 0, Iac, Will, 0], replies);

        Assert.Multiple(() =>
        {
            Assert.That(replies, Is.Empty);
            Assert.That(codec.OutboundBinaryActive, Is.True);
            Assert.That(codec.InboundBinaryActive, Is.True);
        });
    }

    /// <summary>
    /// Verifies peer refusals of our BINARY offer leave NVT mode and do not loop.
    /// </summary>
    [Test]
    public void OfferBinary_PeerRefuses_StaysNvtWithoutLoop()
    {
        var codec = new PocketSerialTelnetCodec();
        List<byte> replies = [];
        codec.OfferBinary(replies);
        replies.Clear();

        DecodeAll(codec, [Iac, Dont, 0, Iac, Wont, 0, Iac, Dont, 0, Iac, Wont, 0], replies);

        Assert.Multiple(() =>
        {
            Assert.That(replies, Is.Empty);
            Assert.That(codec.OutboundBinaryActive, Is.False);
            Assert.That(codec.InboundBinaryActive, Is.False);
        });
    }

    /// <summary>
    /// Verifies unsolicited DO BINARY and WILL BINARY are accepted with matching replies.
    /// </summary>
    [Test]
    public void PeerInitiatedBinary_IsAccepted()
    {
        var codec = new PocketSerialTelnetCodec();
        List<byte> replies = [];
        DecodeAll(codec, [Iac, Do, 0, Iac, Will, 0], replies);

        Assert.Multiple(() =>
        {
            Assert.That(replies, Is.EqualTo(new byte[] { Iac, Will, 0, Iac, Do, 0 }));
            Assert.That(codec.OutboundBinaryActive, Is.True);
            Assert.That(codec.InboundBinaryActive, Is.True);
        });
    }

    /// <summary>
    /// Verifies DONT BINARY and WONT BINARY disable a matching enabled direction once.
    /// </summary>
    [Test]
    public void DisableBinary_RepliesOnlyOnStateChange()
    {
        var codec = new PocketSerialTelnetCodec();
        List<byte> replies = [];
        DecodeAll(codec, [Iac, Do, 0, Iac, Will, 0], replies);
        replies.Clear();

        DecodeAll(codec, [Iac, Dont, 0, Iac, Wont, 0, Iac, Dont, 0, Iac, Wont, 0], replies);

        Assert.Multiple(() =>
        {
            Assert.That(replies, Is.EqualTo(new byte[] { Iac, Wont, 0, Iac, Dont, 0 }));
            Assert.That(codec.OutboundBinaryActive, Is.False);
            Assert.That(codec.InboundBinaryActive, Is.False);
        });
    }

    /// <summary>
    /// Verifies repeated BINARY requests after enable produce no extra replies.
    /// </summary>
    [Test]
    public void RepeatedBinaryRequests_DoNotLoop()
    {
        var codec = new PocketSerialTelnetCodec();
        List<byte> replies = [];
        DecodeAll(codec, [Iac, Do, 0, Iac, Will, 0, Iac, Do, 0, Iac, Will, 0], replies);

        Assert.That(replies, Is.EqualTo(new byte[] { Iac, Will, 0, Iac, Do, 0 }));
    }

    /// <summary>
    /// Verifies ECHO and SUPPRESS-GO-AHEAD stay refused.
    /// </summary>
    [Test]
    public void OtherOptions_StayRefused()
    {
        var codec = new PocketSerialTelnetCodec();
        List<byte> replies = [];
        DecodeAll(codec, [Iac, Do, 1, Iac, Will, 3, Iac, Dont, 1, Iac, Wont, 3], replies);

        Assert.That(replies, Is.EqualTo(new byte[] { Iac, Wont, 1, Iac, Dont, 3 }));
    }

    /// <summary>
    /// Verifies IAC IAC still becomes one guest <c>$FF</c> after BINARY is enabled.
    /// </summary>
    [Test]
    public void BinaryMode_EscapesIacBothWays()
    {
        var codec = new PocketSerialTelnetCodec();
        List<byte> replies = [];
        List<byte> guest = [];
        DecodeAll(codec, [Iac, Do, 0, Iac, Will, 0, Iac, Iac], replies, guest);

        var queue = new Queue<byte>();
        PocketSerialTelnetCodec.EnqueueTransmit(queue, Iac, telnetMode: true);

        Assert.Multiple(() =>
        {
            Assert.That(guest, Is.EqualTo(new byte[] { Iac }));
            Assert.That(queue, Is.EqualTo(new byte[] { Iac, Iac }));
        });
    }

    /// <summary>
    /// Verifies BINARY negotiation split across decode calls still completes.
    /// </summary>
    [Test]
    public void SplitNegotiation_CompletesAcrossBytes()
    {
        var codec = new PocketSerialTelnetCodec();
        List<byte> replies = [];
        DecodeAll(codec, [Iac], replies);
        DecodeAll(codec, [Do], replies);
        DecodeAll(codec, [0], replies);

        Assert.Multiple(() =>
        {
            Assert.That(replies, Is.EqualTo(new byte[] { Iac, Will, 0 }));
            Assert.That(codec.OutboundBinaryActive, Is.True);
        });
    }

    /// <summary>
    /// Verifies Reset returns BINARY negotiation to NVT mode.
    /// </summary>
    [Test]
    public void Reset_ClearsBinaryState()
    {
        var codec = new PocketSerialTelnetCodec();
        List<byte> replies = [];
        DecodeAll(codec, [Iac, Do, 0, Iac, Will, 0], replies);
        codec.Reset();

        Assert.Multiple(() =>
        {
            Assert.That(codec.InboundBinaryActive, Is.False);
            Assert.That(codec.OutboundBinaryActive, Is.False);
        });
    }

    /// <summary>
    /// Verifies inbound BINARY bypasses CR filters, including a pending NVT CR.
    /// </summary>
    [Test]
    public void CrFilter_InboundBinary_BypassesAndClearsPendingCr()
    {
        var filter = new PocketSerialCrFilter(stripNullAfterCr: true, stripLfAfterCr: true);
        Assert.That(filter.Accept(0x0D), Is.True);
        filter.SetInboundBinary(true);

        Assert.Multiple(() =>
        {
            Assert.That(filter.Accept(0x00), Is.True);
            Assert.That(filter.Accept(0x0D), Is.True);
            Assert.That(filter.Accept(0x0A), Is.True);
        });

        filter.SetInboundBinary(false);
        Assert.That(filter.Accept(0x0D), Is.True);
        Assert.That(filter.Accept(0x00), Is.False);
    }

    /// <summary>
    /// Verifies Reset restores NVT CR filtering for a new connection.
    /// </summary>
    [Test]
    public void CrFilter_Reset_RestoresNvtFiltering()
    {
        var filter = new PocketSerialCrFilter(stripNullAfterCr: true, stripLfAfterCr: false);
        filter.SetInboundBinary(true);
        filter.Reset();
        Assert.That(filter.Accept(0x0D), Is.True);
        Assert.That(filter.Accept(0x00), Is.False);
    }

    private static void DecodeAll(
        PocketSerialTelnetCodec codec,
        byte[] bytes,
        List<byte> replies,
        List<byte>? guest = null)
    {
        guest ??= [];
        bool incomingBreak = false;
        foreach (byte value in bytes)
        {
            codec.Decode(value, guest, replies, ref incomingBreak);
        }
    }
}