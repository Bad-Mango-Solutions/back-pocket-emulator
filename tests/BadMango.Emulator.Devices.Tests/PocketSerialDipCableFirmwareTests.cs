// <copyright file="PocketSerialDipCableFirmwareTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Cpu;
using BadMango.Emulator.Core.Interfaces.Cpu;
using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// Synthetic tests for PocketSerial DIP reads, jumper and cable mapping, and firmware modes.
/// </summary>
[TestFixture]
public sealed class PocketSerialDipCableFirmwareTests
{
    /// <summary>
    /// Verifies default SW1 and SW2 reads match Communications, 9600 baud, and asserted CTS.
    /// </summary>
    [Test]
    public void DipReads_Defaults_MatchCommunications9600AndCts()
    {
        using var card = new PocketSerialCard();

        Assert.Multiple(() =>
        {
            Assert.That(ReadRomOrIo(card, 0x01), Is.EqualTo(0xE0));
            Assert.That(ReadRomOrIo(card, 0x02), Is.EqualTo(0x2A));
            Assert.That(card.InterruptsEnabled, Is.True);
            Assert.That(card.UsesSecondaryCtsForDcd, Is.False);
        });
    }

    /// <summary>
    /// Verifies SW1 baud and firmware-mode encodings, including unread bits 2 and 3.
    /// </summary>
    [Test]
    public void Sw1_BaudAndModeBits_MatchSpecification()
    {
        using var printer = CardWithDip(baud: 1200, mode: "printer");
        using var p8 = CardWithDip(baud: 300, mode: "sic-p8");
        using var p8a = CardWithDip(baud: 19200, mode: "sic-p8a");

        Assert.Multiple(() =>
        {
            Assert.That(ReadRomOrIo(printer, 0x01), Is.EqualTo(0x82));
            Assert.That(ReadRomOrIo(printer, 0x01) & 0x0C, Is.EqualTo(0));
            Assert.That(ReadRomOrIo(p8, 0x01), Is.EqualTo(0x61));
            Assert.That(ReadRomOrIo(p8a, 0x01), Is.EqualTo(0xF3));
        });
    }

    /// <summary>
    /// Verifies SW2 stop bits, delay, line width, LF, and live CTS bit 0.
    /// </summary>
    [Test]
    public void Sw2_LayoutAndCtsBit_MatchSpecification()
    {
        var config = new PocketSerialConfig();
        config.Dip.Sw2.StopBits = 2;
        config.Dip.Sw2.DelayAfterCr = true;
        config.Dip.Sw2.LineWidth = 40;
        config.Dip.Sw2.LfAfterCr = true;
        config.Dip.Sw2.Interrupts = false;
        using var card = new PocketSerialCard(config);

        Assert.That(ReadRomOrIo(card, 0x02), Is.EqualTo(0x80));
        Assert.That(card.InterruptsEnabled, Is.False);

        card.SetModemLines(dsr: true, dcd: true, cts: false);
        Assert.That(ReadRomOrIo(card, 0x02) & 0x01, Is.EqualTo(0x01));
    }

    /// <summary>
    /// Verifies <c>straight-modem</c> maps modem DCD onto card DCD and 6551 <c>/DCD</c>.
    /// </summary>
    [Test]
    public void StraightModem_DroppingCts_DoesNotStopReceiver()
    {
        using var card = EnabledCard("straight-modem");
        card.SetModemLines(dsr: true, dcd: true, cts: false);

        Assert.Multiple(() =>
        {
            Assert.That(card.CardCtsAsserted, Is.False);
            Assert.That(card.CardDcdAsserted, Is.True);
            Assert.That(card.DcdAsserted, Is.True);
            Assert.That(card.InjectReceivedByte(0x41), Is.True);
            Assert.That(ReadRomOrIo(card, 0x02) & 0x01, Is.EqualTo(0x01));
        });
    }

    /// <summary>
    /// Verifies <c>proline-ssc</c> bridges modem CTS to card CTS and DCD, and routes modem DCD to card DSR.
    /// </summary>
    [Test]
    public void ProlineSsc_ModemCtsAndDcd_MapToCardDcdAndDsr()
    {
        using var card = EnabledCard("proline-ssc");
        card.SetModemLines(dsr: false, dcd: false, cts: true);

        byte status = card.Acia.PeekStatus();
        Assert.Multiple(() =>
        {
            Assert.That(card.CardCtsAsserted, Is.True);
            Assert.That(card.CardDcdAsserted, Is.True);
            Assert.That(card.CardDsrAsserted, Is.False);
            Assert.That(card.DcdAsserted, Is.True);
            Assert.That(card.InjectReceivedByte(0x42), Is.True);
            Assert.That(status & Acia6551.StatusDcd, Is.EqualTo(0));
            Assert.That(status & Acia6551.StatusDsr, Is.EqualTo(Acia6551.StatusDsr));
        });
    }

    /// <summary>
    /// Verifies dropping modem CTS on <c>proline-ssc</c> drops card DCD and stops the receiver.
    /// </summary>
    [Test]
    public void ProlineSsc_DroppingModemCts_DropsCardDcdAndStopsReceiver()
    {
        using var card = EnabledCard("proline-ssc");
        card.SetModemLines(dsr: true, dcd: true, cts: false);

        Assert.Multiple(() =>
        {
            Assert.That(card.CardCtsAsserted, Is.False);
            Assert.That(card.CardDcdAsserted, Is.False);
            Assert.That(card.DcdAsserted, Is.False);
            Assert.That(card.InjectReceivedByte(0x43), Is.False);
            Assert.That(card.Acia.PeekStatus() & Acia6551.StatusDcd, Is.EqualTo(Acia6551.StatusDcd));
        });
    }

    /// <summary>
    /// Verifies <c>null-modem</c> takes card CTS, DSR, and DCD from the far-end RTS/DTR stand-in.
    /// </summary>
    [Test]
    public void NullModem_FarEndDtrAndRts_DriveCardControlLines()
    {
        using var card = EnabledCard("null-modem");
        card.SetModemLines(
            dsr: true,
            dcd: true,
            cts: true,
            farEndDtr: false,
            farEndRts: true);

        Assert.Multiple(() =>
        {
            Assert.That(card.CardCtsAsserted, Is.True);
            Assert.That(card.CardDsrAsserted, Is.False);
            Assert.That(card.CardDcdAsserted, Is.False);
            Assert.That(card.InjectReceivedByte(0x44), Is.False);
        });

        card.SetModemLines(
            dsr: false,
            dcd: false,
            cts: false,
            farEndDtr: true,
            farEndRts: false);

        Assert.Multiple(() =>
        {
            Assert.That(card.CardCtsAsserted, Is.False);
            Assert.That(card.CardDsrAsserted, Is.True);
            Assert.That(card.CardDcdAsserted, Is.True);
            Assert.That(card.InjectReceivedByte(0x45), Is.True);
        });
    }

    /// <summary>
    /// Verifies omitted cable follows the transport default and an explicit cable overrides it.
    /// </summary>
    [Test]
    public void CableDefault_FollowsTransportUnlessProfileOverrides()
    {
        using var listenerDoc = System.Text.Json.JsonDocument.Parse("""{"transport":{"kind":"tcp-listener","port":0}}""");
        using var loopbackDoc = System.Text.Json.JsonDocument.Parse("""{"transport":{"kind":"loopback"}}""");
        using var overriddenDoc = System.Text.Json.JsonDocument.Parse(
            """{"cable":"straight-modem","transport":{"kind":"hayes"}}""");
        using var listener = PocketSerialCard.FromProfileConfig(listenerDoc.RootElement);
        using var loopback = PocketSerialCard.FromProfileConfig(loopbackDoc.RootElement);
        using var overridden = PocketSerialCard.FromProfileConfig(overriddenDoc.RootElement);

        Assert.Multiple(() =>
        {
            Assert.That(listener.Cable, Is.EqualTo("proline-ssc"));
            Assert.That(loopback.Cable, Is.EqualTo("null-modem"));
            Assert.That(overridden.Cable, Is.EqualTo("straight-modem"));
        });
    }

    /// <summary>
    /// Verifies TERMINAL swaps TXD/RXD pins and remaps CTS, DSR, and <c>/DCD</c>.
    /// </summary>
    [Test]
    public void TerminalJumper_SwapsDataAndControlLines()
    {
        var config = new PocketSerialConfig { Jumper = "terminal", Cable = "straight-modem" };
        using var card = new PocketSerialCard(config);
        card.Acia.WriteCommand(0x09, sideEffectFree: false);
        card.SetModemLines(
            dsr: true,
            dcd: false,
            cts: true,
            farEndDtr: true,
            farEndRts: false);

        Assert.Multiple(() =>
        {
            Assert.That(card.TransmitPin, Is.EqualTo(3));
            Assert.That(card.ReceivePin, Is.EqualTo(2));
            Assert.That(card.CtsAsserted, Is.False);
            Assert.That(card.DsrAsserted, Is.True);
            Assert.That(card.DcdAsserted, Is.False);
            Assert.That(card.InjectModemByte(0x46), Is.False);
            Assert.That(ReadRomOrIo(card, 0x02) & 0x01, Is.EqualTo(0x01));
        });
    }

    /// <summary>
    /// Verifies SW1-7 / SW2-7 feed secondary CTS onto 6551 <c>/DCD</c>.
    /// </summary>
    [Test]
    public void SecondaryCts_SelectsSctsForAciaDcd()
    {
        var config = new PocketSerialConfig { Cable = "straight-modem" };
        config.Dip.Sw1.DcdSource = "scts";
        config.Dip.Sw2.SctsForDcd = true;
        using var card = new PocketSerialCard(config);
        card.Acia.WriteCommand(0x09, sideEffectFree: false);
        card.SetModemLines(dsr: true, dcd: false, cts: true, scts: true);

        Assert.Multiple(() =>
        {
            Assert.That(card.UsesSecondaryCtsForDcd, Is.True);
            Assert.That(card.DcdAsserted, Is.True);
            Assert.That(card.InjectReceivedByte(0x47), Is.True);
        });

        card.SetModemLines(dsr: true, dcd: true, cts: true, scts: false);
        Assert.That(card.InjectReceivedByte(0x48), Is.False);

        card.SetModemLines(dsr: true, dcd: true, cts: true, scts: true);
        card.SetModemLines(dsr: true, dcd: true, cts: false);
        Assert.That(card.DcdAsserted, Is.True);
        Assert.That(card.InjectReceivedByte(0x49), Is.True);
    }

    /// <summary>
    /// Verifies the generated stub ROM carries Pascal 1.1 identification bytes and expansion RTS.
    /// </summary>
    [Test]
    public void StubRom_PascalIdentificationAndExpansion_MatchSpecification()
    {
        using var card = new PocketSerialCard();
        IBusTarget rom = card.ROMRegion!;
        IBusTarget expansion = card.ExpansionROMRegion!;
        var access = default(BusAccess);

        Assert.Multiple(() =>
        {
            Assert.That(card.FirmwareMode, Is.EqualTo("stub"));
            Assert.That(rom.Read8(0x00, in access), Is.EqualTo(0x80));
            Assert.That(rom.Read8(0x01, in access), Is.EqualTo(0x10));
            Assert.That(rom.Read8(0x05, in access), Is.EqualTo(0x38));
            Assert.That(rom.Read8(0x07, in access), Is.EqualTo(0x18));
            Assert.That(rom.Read8(0x0B, in access), Is.EqualTo(0x01));
            Assert.That(rom.Read8(0x0C, in access), Is.EqualTo(0x31));
            Assert.That(rom.Read8(0x11, in access), Is.EqualTo(0x85));
            Assert.That(rom.Read8(0x0D, in access), Is.EqualTo(PocketSerialRom.InitEntryOffset));
            Assert.That(rom.Read8(rom.Read8(0x0D, in access), in access), Is.EqualTo(0x60));
            Assert.That(rom.Read8(0xFF, in access), Is.EqualTo(0x60));
            Assert.That(expansion.Read8(0x00, in access), Is.EqualTo(0x00));
            Assert.That(expansion.Read8(0x7FF, in access), Is.EqualTo(0x60));
        });
    }

    /// <summary>
    /// Verifies <c>user-rom</c> loads a synthetic host-path slot image and optional expansion image.
    /// </summary>
    [Test]
    public void UserRom_HostPath_LoadsSyntheticImages()
    {
        string slotPath = Path.Join(Path.GetTempPath(), $"pocketserial-slot-{Guid.NewGuid():N}.rom");
        string expansionPath = Path.Join(Path.GetTempPath(), $"pocketserial-exp-{Guid.NewGuid():N}.rom");
        byte[] slot = new byte[256];
        byte[] expansion = new byte[2048];
        slot[0] = 0xA9;
        slot[1] = 0x60;
        expansion[0] = 0xEA;
        expansion[2047] = 0x60;
        File.WriteAllBytes(slotPath, slot);
        File.WriteAllBytes(expansionPath, expansion);

        try
        {
            using var card = new PocketSerialCard(new PocketSerialConfig
            {
                Firmware = "user-rom",
                Rom = slotPath,
                ExpansionRom = expansionPath,
            });
            var access = default(BusAccess);

            Assert.Multiple(() =>
            {
                Assert.That(card.FirmwareMode, Is.EqualTo("user-rom"));
                Assert.That(card.ROMRegion!.Read8(0x00, in access), Is.EqualTo(0xA9));
                Assert.That(card.ROMRegion.Read8(0x01, in access), Is.EqualTo(0x60));
                Assert.That(card.ExpansionROMRegion!.Read8(0x00, in access), Is.EqualTo(0xEA));
            });
        }
        finally
        {
            File.Delete(slotPath);
            File.Delete(expansionPath);
        }
    }

    /// <summary>
    /// Verifies a missing user ROM fails instead of falling back to a generated image.
    /// </summary>
    [Test]
    public void UserRom_MissingFile_FailsWithClearError()
    {
        var config = new PocketSerialConfig
        {
            Firmware = "user-rom",
            Rom = Path.Join(Path.GetTempPath(), $"missing-pocketserial-{Guid.NewGuid():N}.rom"),
        };

        InvalidOperationException? ex = Assert.Throws<InvalidOperationException>(() => new PocketSerialCard(config));
        Assert.That(ex!.Message, Does.Contain("user ROM"));
    }

    /// <summary>
    /// Verifies <c>user-rom</c> accepts bytes pushed through <see cref="PocketSerialCard.LoadBootRom"/>.
    /// </summary>
    [Test]
    public void UserRom_LoadBootRom_ReplacesStubImage()
    {
        using var card = new PocketSerialCard(new PocketSerialConfig
        {
            Firmware = "user-rom",
            Rom = "named-slot-rom",
        });
        byte[] image = new byte[256];
        image[0x20] = 0x11;
        card.LoadBootRom(image);

        Assert.That(card.ROMRegion!.Read8(0x20, default), Is.EqualTo(0x11));
    }

    /// <summary>
    /// Optional external user ROM. Unmet preconditions are inconclusive.
    /// </summary>
    [Test]
    [Explicit("Requires POCKETSERIAL_USER_ROM to point at a 256-byte host image.")]
    public void UserRom_ExternalFile_LoadsWhenPresent()
    {
        string? path = Environment.GetEnvironmentVariable("POCKETSERIAL_USER_ROM");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            Assert.Inconclusive("POCKETSERIAL_USER_ROM is not set to an existing 256-byte image.");
        }

        using var card = new PocketSerialCard(new PocketSerialConfig
        {
            Firmware = "user-rom",
            Rom = path,
        });
        Assert.That(card.ROMRegion, Is.Not.Null);
    }

    /// <summary>
    /// Verifies <c>traps</c> registers slot-dependent Pascal 1.1 entries and can move a byte.
    /// </summary>
    [Test]
    public void Traps_RegisterPascalEntries_AndTransferBytes()
    {
        using IMachine machine = BuildSerialMachine("traps");
        var card = (PocketSerialCard)machine.GetComponent<ISlotManager>()!.Slots[2];
        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;
        ICpu cpu = machine.Cpu;

        Assert.Multiple(() =>
        {
            Assert.That(registry.HasTrap(0xC280), Is.True);
            Assert.That(registry.HasTrap(0xC282), Is.True);
            Assert.That(registry.HasTrap(0xC284), Is.True);
            Assert.That(registry.HasTrap(0xC286), Is.True);
            Assert.That(registry.GetTrapInfo(0xC280)?.Name, Is.EqualTo("POCKETSERIAL_INIT"));
        });

        registry.TryExecute(0xC280, cpu, machine.Bus, machine);
        cpu.Registers.A.SetByte(0x5A);
        registry.TryExecute(0xC284, cpu, machine.Bus, machine);
        Assert.That(card.InjectReceivedByte(0x33), Is.True);
        registry.TryExecute(0xC282, cpu, machine.Bus, machine);

        Assert.Multiple(() =>
        {
            Assert.That(cpu.Registers.A.GetByte(), Is.EqualTo(0x33));
            Assert.That(cpu.Registers.X.GetByte(), Is.EqualTo(0));
        });

        TrapResult emptyRead = registry.TryExecute(0xC282, cpu, machine.Bus, machine);
        Assert.That(emptyRead.ReturnAddress, Is.EqualTo(0xC282u));

        card.SetModemLines(dsr: true, dcd: true, cts: false);
        cpu.Registers.A.SetByte(0x11);
        registry.TryExecute(0xC284, cpu, machine.Bus, machine);
        cpu.Registers.A.SetByte(0x22);
        TrapResult blockedWrite = registry.TryExecute(0xC284, cpu, machine.Bus, machine);
        Assert.That(blockedWrite.ReturnAddress, Is.EqualTo(0xC284u));
    }

    /// <summary>
    /// Verifies stub firmware does not register Pascal traps.
    /// </summary>
    [Test]
    public void StubFirmware_DoesNotRegisterPascalTraps()
    {
        using IMachine machine = BuildSerialMachine("stub");
        ITrapRegistry registry = machine.GetComponent<ITrapRegistry>()!;

        Assert.That(registry.HasTrap(0xC280), Is.False);
    }

    private static PocketSerialCard CardWithDip(int baud, string mode)
    {
        var config = new PocketSerialConfig();
        config.Dip.Sw1.Baud = baud;
        config.Dip.Sw1.Mode = mode;
        return new PocketSerialCard(config);
    }

    private static PocketSerialCard EnabledCard(string cable)
    {
        var card = new PocketSerialCard(new PocketSerialConfig { Cable = cable });
        card.Acia.WriteCommand(0x09, sideEffectFree: false);
        return card;
    }

    private static byte ReadRomOrIo(PocketSerialCard card, byte offset)
    {
        var dispatcher = new IOPageDispatcher();
        var slots = new SlotManager(dispatcher);
        slots.Install(2, card);
        return dispatcher.Read((byte)(0xA0 + offset), DataRead(0xC0A0u + offset));
    }

    private static BusAccess DataRead(Addr address)
        => new(
            Address: address,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.None);

    private static IMachine BuildSerialMachine(string firmware)
    {
        var dispatcher = new IOPageDispatcher();
        var slotManager = new SlotManager(dispatcher);
        MachineProfile profile = new MachineProfileSerializer().Deserialize(
            $$"""
            {
              "name": "pocketserial-firmware",
              "displayName": "PocketSerial Firmware",
              "addressSpace": 16,
              "cpu": { "type": "65C02", "clockSpeed": 1000000 },
              "memory": {
                "regions": [
                  {
                    "name": "main-ram",
                    "type": "composite",
                    "start": "0x0000",
                    "size": "0x10000",
                    "permissions": "rwx"
                  }
                ]
              },
              "devices": {
                "slots": {
                  "enabled": true,
                  "cards": [
                    { "slot": 2, "type": "pocketserial", "config": { "firmware": "{{firmware}}" } }
                  ]
                }
              }
            }
            """);

        return new MachineBuilder()
            .WithCpuFactory(context => new Cpu65C02(context))
            .AddComponent(slotManager)
            .RegisterStandardDeviceFactories()
            .FromProfile(profile)
            .Build();
    }
}