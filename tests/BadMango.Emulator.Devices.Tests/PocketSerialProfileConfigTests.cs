// <copyright file="PocketSerialProfileConfigTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using System.Text.Json;

using BadMango.Emulator.Core.Configuration;

using Serilog;
using Serilog.Core;
using Serilog.Events;

/// <summary>
/// Agreement tests between schema-valid PocketSerial profile configs and <see cref="PocketSerialCard.FromProfileConfig(JsonElement?, ILogger?)"/>.
/// </summary>
[TestFixture]
public sealed class PocketSerialProfileConfigTests
{
    /// <summary>
    /// The §11 default card applies every documented default.
    /// </summary>
    [Test]
    public void FromProfileConfig_Section11DefaultCard_AppliesDefaults()
    {
        using var document = JsonDocument.Parse(
            """
            {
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
              "transport": { "kind": "local-ready" }
            }
            """);
        using var card = PocketSerialCard.FromProfileConfig(document.RootElement);
        using var omitted = PocketSerialCard.FromProfileConfig(null);

        Assert.Multiple(() =>
        {
            Assert.That(card.Config.Firmware, Is.EqualTo("stub"));
            Assert.That(card.Config.Jumper, Is.EqualTo("modem"));
            Assert.That(card.Config.Cable, Is.EqualTo("straight-modem"));
            Assert.That(card.Config.ExternalBaud, Is.EqualTo(PocketSerialConfig.DefaultExternalBaud));
            Assert.That(card.Config.ReceiveBufferBytes, Is.EqualTo(PocketSerialConfig.DefaultReceiveBufferBytes));
            Assert.That(card.Config.LinePolicy, Is.EqualTo("transport-default"));
            Assert.That(card.Config.RingPulseMs, Is.EqualTo(PocketSerialConfig.DefaultRingPulseMs));
            Assert.That(card.Config.Transport.Kind, Is.EqualTo("local-ready"));
            Assert.That(card.FirmwareMode, Is.EqualTo("stub"));
            Assert.That(omitted.Config.Firmware, Is.EqualTo("stub"));
            Assert.That(omitted.Config.Cable, Is.EqualTo("straight-modem"));
            Assert.That(omitted.Config.Transport.Kind, Is.EqualTo("local-ready"));
            Assert.That(omitted.Config.RingPulseMs, Is.EqualTo(PocketSerialConfig.DefaultRingPulseMs));
        });
    }

    /// <summary>
    /// The §11 TCP listener example keeps every listen field.
    /// </summary>
    [Test]
    public void FromProfileConfig_Section11TcpListener_AppliesListenFields()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "jumper": "modem",
              "cable": "proline-ssc",
              "transport": {
                "kind": "tcp-listener",
                "bind": "127.0.0.1",
                "port": 6502,
                "mode": "telnet",
                "stripNullAfterCr": true,
                "stripLfAfterCr": true,
                "maxClients": 1,
                "dtrHangup": true,
                "honorRts": true
              }
            }
            """);
        using var card = PocketSerialCard.FromProfileConfig(document.RootElement);

        Assert.Multiple(() =>
        {
            Assert.That(card.Config.Cable, Is.EqualTo("proline-ssc"));
            Assert.That(card.Config.Transport.Kind, Is.EqualTo("tcp-listener"));
            Assert.That(card.Config.Transport.Bind, Is.EqualTo("127.0.0.1"));
            Assert.That(card.Config.Transport.Port, Is.EqualTo(6502));
            Assert.That(card.Config.Transport.Mode, Is.EqualTo("telnet"));
            Assert.That(card.Config.Transport.StripNullAfterCr, Is.True);
            Assert.That(card.Config.Transport.StripLfAfterCr, Is.True);
            Assert.That(card.Config.Transport.MaxClients, Is.EqualTo(1));
            Assert.That(card.Config.Transport.DtrHangup, Is.True);
            Assert.That(card.Config.Transport.HonorRts, Is.True);
            Assert.That(card.ResolvedLinePolicy, Is.EqualTo("pulse-carrier"));
        });
    }

    /// <summary>
    /// The §11 Hayes example keeps listenPort, mode, cable, and line policy.
    /// </summary>
    [Test]
    public void FromProfileConfig_Section11Hayes_AppliesDialAndListenFields()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "jumper": "modem",
              "cable": "proline-ssc",
              "linePolicy": "follow-session",
              "transport": {
                "kind": "hayes",
                "listenPort": 6502,
                "mode": "telnet",
                "dialTargets": { "lab": "127.0.0.1:6502" }
              }
            }
            """);
        using var card = PocketSerialCard.FromProfileConfig(document.RootElement);

        Assert.Multiple(() =>
        {
            Assert.That(card.Config.Cable, Is.EqualTo("proline-ssc"));
            Assert.That(card.Config.LinePolicy, Is.EqualTo("follow-session"));
            Assert.That(card.Config.Transport.Kind, Is.EqualTo("hayes"));
            Assert.That(card.Config.Transport.ListenPort, Is.EqualTo(6502));
            Assert.That(card.Config.Transport.Mode, Is.EqualTo("telnet"));
            Assert.That(card.Config.Transport.DialTargets, Is.Not.Null);
            Assert.That(card.Config.Transport.DialTargets!["lab"], Is.EqualTo("127.0.0.1:6502"));
            Assert.That(card.ResolvedLinePolicy, Is.EqualTo("follow-session"));
        });
    }

    /// <summary>
    /// Remaining schema-valid transport kinds deserialize, including required device fields.
    /// </summary>
    [Test]
    public void FromProfileConfig_OtherSchemaValidKinds_AreAccepted()
    {
        using var clientDoc = JsonDocument.Parse("""{"transport":{"kind":"tcp-client","host":"example.test","port":6502,"mode":"raw"}}""");
        using var serialDoc = JsonDocument.Parse("""{"transport":{"kind":"host-serial","path":"/tmp/pocketserial"}}""");
        using var printerDoc = JsonDocument.Parse("""{"transport":{"kind":"printer-sink"}}""");
        using var romDoc = JsonDocument.Parse("""{"firmware":"user-rom","rom":"user-slot","expansionRom":"user-exp"}""");
        using var loopbackDoc = JsonDocument.Parse("""{"transport":{"kind":"loopback"},"loopback":{"crossLines":false}}""");
        using var client = PocketSerialCard.FromProfileConfig(clientDoc.RootElement);
        using var serial = PocketSerialCard.FromProfileConfig(serialDoc.RootElement);
        using var printer = PocketSerialCard.FromProfileConfig(printerDoc.RootElement);
        using var rom = PocketSerialCard.FromProfileConfig(romDoc.RootElement);
        using var loopback = PocketSerialCard.FromProfileConfig(loopbackDoc.RootElement);

        Assert.Multiple(() =>
        {
            Assert.That(client.Config.Transport.Kind, Is.EqualTo("tcp-client"));
            Assert.That(client.Config.Transport.Host, Is.EqualTo("example.test"));
            Assert.That(client.Config.Transport.Port, Is.EqualTo(6502));
            Assert.That(client.Config.Cable, Is.EqualTo("proline-ssc"));
            Assert.That(serial.Config.Transport.Path, Is.EqualTo("/tmp/pocketserial"));
            Assert.That(serial.Transport.Kind, Is.EqualTo("host-serial"));
            Assert.That(serial.Cable, Is.EqualTo("straight-modem"));
            Assert.That(serial.ResolvedLinePolicy, Is.EqualTo("follow-session"));
            Assert.That(printer.Config.Transport.Kind, Is.EqualTo("printer-sink"));
            Assert.That(rom.Config.Firmware, Is.EqualTo("user-rom"));
            Assert.That(rom.Config.Rom, Is.EqualTo("user-slot"));
            Assert.That(rom.Config.ExpansionRom, Is.EqualTo("user-exp"));
            Assert.That(loopback.Config.Loopback.CrossLines, Is.False);
            Assert.That(loopback.Config.Cable, Is.EqualTo("straight-modem"));
        });
    }

    /// <summary>
    /// Invalid values log a warning and fall back to the §11 defaults.
    /// </summary>
    [Test]
    public void FromProfileConfig_InvalidValues_WarnAndFallBack()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "firmware": "pascal",
              "jumper": "printer",
              "cable": "straight",
              "externalBaud": 0,
              "receiveBufferBytes": -1,
              "linePolicy": "always-on",
              "ringPulseMs": 0,
              "dip": { "sw1": { "baud": 115200, "mode": "terminal", "dcdSource": "ri" }, "sw2": { "stopBits": 3, "lineWidth": 64 } },
              "transport": { "kind": "tcp-listener", "mode": "binary", "port": 70000, "maxClients": 0 }
            }
            """);
        var events = new List<LogEvent>();
        var logger = new LoggerConfiguration().WriteTo.Sink(new ListSink(events)).CreateLogger();
        using var card = PocketSerialCard.FromProfileConfig(document.RootElement, logger);

        Assert.Multiple(() =>
        {
            Assert.That(card.Config.Firmware, Is.EqualTo("stub"));
            Assert.That(card.Config.Jumper, Is.EqualTo("modem"));
            Assert.That(card.Config.Cable, Is.EqualTo("proline-ssc"));
            Assert.That(card.Config.ExternalBaud, Is.EqualTo(PocketSerialConfig.DefaultExternalBaud));
            Assert.That(card.Config.ReceiveBufferBytes, Is.EqualTo(PocketSerialConfig.DefaultReceiveBufferBytes));
            Assert.That(card.Config.LinePolicy, Is.EqualTo("transport-default"));
            Assert.That(card.Config.RingPulseMs, Is.EqualTo(PocketSerialConfig.DefaultRingPulseMs));
            Assert.That(card.Config.Dip.Sw1.Baud, Is.EqualTo(PocketSerialConfig.DefaultExternalBaud));
            Assert.That(card.Config.Dip.Sw1.Mode, Is.EqualTo("communications"));
            Assert.That(card.Config.Dip.Sw1.DcdSource, Is.EqualTo("dcd"));
            Assert.That(card.Config.Dip.Sw2.StopBits, Is.EqualTo(1));
            Assert.That(card.Config.Dip.Sw2.LineWidth, Is.EqualTo(80));
            Assert.That(card.Config.Transport.Mode, Is.Null);
            Assert.That(card.Config.Transport.Port, Is.EqualTo(PocketSerialConfig.DefaultTcpPort));
            Assert.That(card.Config.Transport.MaxClients, Is.EqualTo(PocketSerialConfig.DefaultMaxClients));
            Assert.That(card.Config.Transport.Bind, Is.EqualTo(PocketSerialConfig.DefaultBind));
            Assert.That(events.Count(entry => entry.Level == LogEventLevel.Warning), Is.GreaterThanOrEqualTo(10));
            Assert.That(events.TrueForAll(entry => entry.Level is LogEventLevel.Warning or LogEventLevel.Information), Is.True);
        });
    }

    /// <summary>
    /// An unsupported DIP baud logs a warning and normalizes to 9600.
    /// </summary>
    [Test]
    public void FromProfileConfig_UnsupportedDipBaud_WarnsAndFallsBack()
    {
        using var document = JsonDocument.Parse("""{"dip":{"sw1":{"baud":115200}}}""");
        var events = new List<LogEvent>();
        var logger = new LoggerConfiguration().WriteTo.Sink(new ListSink(events)).CreateLogger();
        using var card = PocketSerialCard.FromProfileConfig(document.RootElement, logger);

        Assert.Multiple(() =>
        {
            Assert.That(card.Config.Dip.Sw1.Baud, Is.EqualTo(PocketSerialConfig.DefaultExternalBaud));
            Assert.That(events, Has.Count.EqualTo(1));
            Assert.That(events[0].Level, Is.EqualTo(LogEventLevel.Warning));
        });
    }

    /// <summary>
    /// Raw tcp-listener mode leaves CR filters off unless the profile turns them on.
    /// Telnet mode, including an omitted mode, defaults LF stripping on.
    /// </summary>
    [Test]
    public void FromProfileConfig_TcpListenerRawMode_LeavesCrFiltersOff()
    {
        using var rawDoc = JsonDocument.Parse("""{"transport":{"kind":"tcp-listener","port":6502,"mode":"raw"}}""");
        using var telnetDoc = JsonDocument.Parse("""{"transport":{"kind":"tcp-listener","port":6502,"mode":"telnet"}}""");
        using var omittedModeDoc = JsonDocument.Parse("""{"transport":{"kind":"tcp-listener","port":6502}}""");
        using var rawOverrideDoc = JsonDocument.Parse("""{"transport":{"kind":"tcp-listener","port":6502,"mode":"raw","stripNullAfterCr":true}}""");
        using var telnetOverrideDoc = JsonDocument.Parse("""{"transport":{"kind":"tcp-listener","port":6502,"mode":"telnet","stripNullAfterCr":false}}""");
        using var telnetLfOnDoc = JsonDocument.Parse("""{"transport":{"kind":"tcp-listener","port":6502,"mode":"telnet","stripLfAfterCr":true}}""");
        using var telnetLfOffDoc = JsonDocument.Parse("""{"transport":{"kind":"tcp-listener","port":6502,"mode":"telnet","stripLfAfterCr":false}}""");
        using var raw = PocketSerialCard.FromProfileConfig(rawDoc.RootElement);
        using var telnet = PocketSerialCard.FromProfileConfig(telnetDoc.RootElement);
        using var omittedMode = PocketSerialCard.FromProfileConfig(omittedModeDoc.RootElement);
        using var rawOverride = PocketSerialCard.FromProfileConfig(rawOverrideDoc.RootElement);
        using var telnetOverride = PocketSerialCard.FromProfileConfig(telnetOverrideDoc.RootElement);
        using var telnetLfOn = PocketSerialCard.FromProfileConfig(telnetLfOnDoc.RootElement);
        using var telnetLfOff = PocketSerialCard.FromProfileConfig(telnetLfOffDoc.RootElement);

        Assert.Multiple(() =>
        {
            Assert.That(raw.Config.Transport.StripNullAfterCr, Is.False);
            Assert.That(raw.Config.Transport.StripLfAfterCr, Is.False);
            Assert.That(telnet.Config.Transport.StripNullAfterCr, Is.True);
            Assert.That(telnet.Config.Transport.StripLfAfterCr, Is.True);
            Assert.That(omittedMode.Config.Transport.StripLfAfterCr, Is.True);
            Assert.That(rawOverride.Config.Transport.StripNullAfterCr, Is.True);
            Assert.That(telnetOverride.Config.Transport.StripNullAfterCr, Is.False);
            Assert.That(telnetLfOn.Config.Transport.StripLfAfterCr, Is.True);
            Assert.That(telnetLfOff.Config.Transport.StripLfAfterCr, Is.False);
        });
    }

    /// <summary>
    /// user-rom without rom falls back to the generated stub and logs a warning.
    /// </summary>
    [Test]
    public void FromProfileConfig_UserRomWithoutRom_FallsBackToStub()
    {
        using var document = JsonDocument.Parse("""{"firmware":"user-rom"}""");
        var events = new List<LogEvent>();
        var logger = new LoggerConfiguration().WriteTo.Sink(new ListSink(events)).CreateLogger();
        using var card = PocketSerialCard.FromProfileConfig(document.RootElement, logger);

        Assert.Multiple(() =>
        {
            Assert.That(card.Config.Firmware, Is.EqualTo("stub"));
            Assert.That(card.FirmwareMode, Is.EqualTo("stub"));
            Assert.That(events, Has.Count.EqualTo(1));
            Assert.That(events[0].Level, Is.EqualTo(LogEventLevel.Warning));
        });
    }

    private sealed class ListSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => events.Add(logEvent);
    }
}