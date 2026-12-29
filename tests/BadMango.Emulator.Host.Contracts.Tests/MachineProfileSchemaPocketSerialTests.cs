// <copyright file="MachineProfileSchemaPocketSerialTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Host.Contracts.Tests;

using BadMango.Emulator.Host;

/// <summary>
/// Schema coverage for the closed <c>pocketserial</c> card <c>config</c> shape.
/// </summary>
[TestFixture]
public class MachineProfileSchemaPocketSerialTests
{
    /// <summary>
    /// The serial-port specification §11 examples and the matching guide cards validate.
    /// </summary>
    [Test]
    public void Section11Examples_AreValid()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => MachineProfileSchema.Validate(Profile(DefaultCard())), Throws.Nothing);
            Assert.That(() => MachineProfileSchema.Validate(Profile(TcpListenerCard())), Throws.Nothing);
            Assert.That(() => MachineProfileSchema.Validate(Profile(HayesCard())), Throws.Nothing);
            Assert.That(() => MachineProfileSchema.Validate(Profile("""{ "slot": 2, "type": "pocketserial" }""")), Throws.Nothing);
            Assert.That(
                () => MachineProfileSchema.Validate(Profile(TcpListenerCard(), inSet: true)),
                Throws.Nothing);
        });
    }

    /// <summary>
    /// Every documented transport kind is accepted when its required fields are present.
    /// </summary>
    /// <param name="config">The pocketserial config object.</param>
    [TestCase("""{ "transport": { "kind": "null" } }""")]
    [TestCase("""{ "transport": { "kind": "local-ready" } }""")]
    [TestCase("""{ "transport": { "kind": "loopback" }, "loopback": { "crossLines": false } }""")]
    [TestCase("""{ "transport": { "kind": "tcp-listener", "port": 6502 } }""")]
    [TestCase("""{ "transport": { "kind": "tcp-client", "host": "127.0.0.1", "port": 6502 } }""")]
    [TestCase("""{ "transport": { "kind": "hayes", "listenPort": 6502, "dialTargets": { "lab": "127.0.0.1:6502" } } }""")]
    [TestCase("""{ "transport": { "kind": "host-serial", "path": "/tmp/pocketserial" } }""")]
    [TestCase("""{ "transport": { "kind": "host-serial", "path": "auto" } }""")]
    [TestCase("""{ "transport": { "kind": "host-serial", "path": "COM3", "hostBaud": 9600 } }""")]
    [TestCase("""{ "transport": { "kind": "printer-sink" } }""")]
    [TestCase("""{ "firmware": "user-rom", "rom": "user-slot", "expansionRom": "user-exp" }""")]
    [TestCase("""{ "firmware": "traps", "jumper": "terminal", "cable": "null-modem", "linePolicy": "hold-carrier", "ringPulseMs": 250 }""")]
    [TestCase("""{ "dip": { "sw1": { "baud": 109 } } }""")]
    [TestCase("""{ "dip": { "sw1": { "baud": 134 } } }""")]
    [TestCase("""{ "dip": { "sw1": { "baud": 110 } } }""")]
    [TestCase("""{ "dip": { "sw1": { "baud": 135 } } }""")]
    public void DocumentedConfigs_AreValid(string config)
    {
        Assert.That(
            () => MachineProfileSchema.Validate(Card(config)),
            Throws.Nothing);
    }

    /// <summary>
    /// Unknown keys, unknown enum values, user-rom without rom, and transports missing required fields are rejected.
    /// </summary>
    [Test]
    public void InvalidConfigs_NameTheLocation()
    {
        AssertInvalid(Card("""{ "unknown": true }"""), "$.devices.slots.cards[0].config.unknown");
        AssertInvalid(Card("""{ "firmware": "pascal" }"""), "$.devices.slots.cards[0].config.firmware");
        AssertInvalid(Card("""{ "jumper": "printer" }"""), "$.devices.slots.cards[0].config.jumper");
        AssertInvalid(Card("""{ "cable": "straight" }"""), "$.devices.slots.cards[0].config.cable");
        AssertInvalid(Card("""{ "linePolicy": "always-on" }"""), "$.devices.slots.cards[0].config.linePolicy");
        AssertInvalid(Card("""{ "firmware": "user-rom" }"""), "$.devices.slots.cards[0].config.rom");
        AssertInvalid(Card("""{ "dip": { "sw1": { "mode": "terminal" } } }"""), "$.devices.slots.cards[0].config.dip.sw1.mode");
        AssertInvalid(Card("""{ "dip": { "sw1": { "baud": 115200 } } }"""), "$.devices.slots.cards[0].config.dip.sw1.baud");
        AssertInvalid(Card("""{ "externalBaud": 2147483648 }"""), "$.devices.slots.cards[0].config.externalBaud");
        AssertInvalid(Card("""{ "receiveBufferBytes": 2147483648 }"""), "$.devices.slots.cards[0].config.receiveBufferBytes");
        AssertInvalid(Card("""{ "ringPulseMs": 2147483648 }"""), "$.devices.slots.cards[0].config.ringPulseMs");
        AssertInvalid(Card("""{ "transport": { "kind": "tcp-listener", "port": 6502, "maxClients": 2147483648 } }"""), "$.devices.slots.cards[0].config.transport.maxClients");
        AssertInvalid(Card("""{ "dip": { "sw2": { "stopBits": 3 } } }"""), "$.devices.slots.cards[0].config.dip.sw2.stopBits");
        AssertInvalid(Card("""{ "loopback": { "crossLines": true, "delay": 1 } }"""), "$.devices.slots.cards[0].config.loopback.delay");
        AssertInvalid(Card("""{ "transport": { "kind": "carrier-pigeon" } }"""), "$.devices.slots.cards[0].config.transport.kind");
        AssertInvalid(Card("""{ "transport": { "kind": "tcp-listener", "bind": "127.0.0.1" } }"""), "$.devices.slots.cards[0].config.transport.port");
        AssertInvalid(Card("""{ "transport": { "kind": "tcp-client", "port": 6502 } }"""), "$.devices.slots.cards[0].config.transport.host");
        AssertInvalid(Card("""{ "transport": { "kind": "tcp-client", "host": "127.0.0.1" } }"""), "$.devices.slots.cards[0].config.transport.port");
        AssertInvalid(Card("""{ "transport": { "kind": "hayes", "mode": "telnet" } }"""), "$.devices.slots.cards[0].config.transport.listenPort");
        AssertInvalid(Card("""{ "transport": { "kind": "host-serial" } }"""), "$.devices.slots.cards[0].config.transport.path");
        AssertInvalid(Card("""{ "transport": { "kind": "host-serial", "path": "auto", "hostBaud": 0 } }"""), "$.devices.slots.cards[0].config.transport.hostBaud");
        AssertInvalid(Card("""{ "transport": { "kind": "local-ready", "baud": 9600 } }"""), "$.devices.slots.cards[0].config.transport.baud");
        AssertInvalid(Card("""{ "transport": { "kind": "tcp-listener", "port": 6502, "mode": "binary" } }"""), "$.devices.slots.cards[0].config.transport.mode");
        AssertInvalid(
            Profile("""{ "slot": 2, "type": "pocketserial", "config": { "unknown": true } }""", inSet: true),
            "$.devices.slots.sets.work.cards[0].config.unknown");
    }

    private static void AssertInvalid(string json, string location)
    {
        InvalidOperationException? error = Assert.Throws<InvalidOperationException>(() => MachineProfileSchema.Validate(json));
        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("schemas/machine-profile.schema.json"));
            Assert.That(error.Message, Does.Contain(location));
        });
    }

    private static string Card(string config)
        => Profile("{ \"slot\": 2, \"type\": \"pocketserial\", \"config\": " + config + " }");

    private static string DefaultCard()
        => """
            {
                "slot": 2,
                "type": "pocketserial",
                "config": {
                    "firmware": "stub",
                    "jumper": "modem",
                    "cable": "straight-modem",
                    "externalBaud": 9600,
                    "receiveBufferBytes": 2048,
                    "linePolicy": "transport-default",
                    "ringPulseMs": 250,
                    "dip": {
                        "sw1": { "baud": 9600, "mode": "communications", "dcdSource": "dcd" },
                        "sw2": { "stopBits": 1, "delayAfterCr": false, "lineWidth": 80, "lfAfterCr": false, "interrupts": true, "sctsForDcd": false }
                    },
                    "transport": {
                        "kind": "local-ready"
                    }
                }
            }
            """;

    private static string TcpListenerCard()
        => """
            {
                "slot": 2,
                "type": "pocketserial",
                "config": {
                    "jumper": "modem",
                    "cable": "proline-ssc",
                    "transport": {
                        "kind": "tcp-listener",
                        "bind": "127.0.0.1",
                        "port": 6502,
                        "mode": "telnet",
                        "stripNullAfterCr": true,
                        "stripLfAfterCr": false,
                        "maxClients": 1,
                        "dtrHangup": true,
                        "honorRts": true
                    }
                }
            }
            """;

    private static string HayesCard()
        => """
            {
                "slot": 2,
                "type": "pocketserial",
                "config": {
                    "jumper": "modem",
                    "cable": "proline-ssc",
                    "linePolicy": "follow-session",
                    "transport": {
                        "kind": "hayes",
                        "listenPort": 6502,
                        "mode": "telnet"
                    }
                }
            }
            """;

    private static string Profile(string card, bool inSet = false)
    {
        string slots = inSet
            ? "{ \"enabled\": true, \"cards\": [], \"sets\": { \"work\": { \"cards\": [ " + card + " ] } } }"
            : "{ \"enabled\": true, \"cards\": [ " + card + " ] }";
        return "{"
            + "\"name\": \"schema-pocketserial\","
            + "\"cpu\": { \"type\": \"65C02\" },"
            + "\"memory\": { \"regions\": [ { \"name\": \"ram\", \"type\": \"ram\", \"start\": \"0x0000\", \"size\": \"0x1000\", \"permissions\": \"rwx\" } ] },"
            + "\"devices\": { \"slots\": " + slots + " },"
            + "\"boot\": { \"startupSlot\": 2 }"
            + "}";
    }
}