// <copyright file="LanguageCardDeviceTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// Unit tests for the <see cref="LanguageCardDevice"/> class.
/// </summary>
[TestFixture]
public class LanguageCardDeviceTests
{
    private const int PageSize = 4096;

    /// <summary>
    /// Verifies that the Language Card has correct initial state.
    /// </summary>
    [Test]
    public void Constructor_InitialState_IsCorrect()
    {
        var device = new LanguageCardDevice();

        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamReadEnabled, Is.False, "RAM read should be disabled initially");
            Assert.That(device.IsRamWriteEnabled, Is.False, "RAM write should be disabled initially");
            Assert.That(device.SelectedBank, Is.EqualTo(1), "Bank 1 should be selected initially");
            Assert.That(device.TotalRamSize, Is.EqualTo(16 * 1024u), "Total RAM should be 16KB");
        });
    }

    /// <summary>
    /// Verifies that the Language Card implements the expected interfaces.
    /// </summary>
    [Test]
    public void Device_ImplementsExpectedInterfaces()
    {
        var device = new LanguageCardDevice();

        Assert.Multiple(() =>
        {
            Assert.That(device, Is.InstanceOf<IMotherboardDevice>());
            Assert.That(device, Is.InstanceOf<ISoftSwitchProvider>());
            Assert.That(device, Is.InstanceOf<IScheduledDevice>());
            Assert.That(device, Is.InstanceOf<IPeripheral>());
        });
    }

    /// <summary>
    /// Verifies peripheral properties are set correctly.
    /// </summary>
    [Test]
    public void PeripheralProperties_AreCorrect()
    {
        var device = new LanguageCardDevice();

        Assert.Multiple(() =>
        {
            Assert.That(device.Name, Is.EqualTo("Language Card"));
            Assert.That(device.DeviceType, Is.EqualTo("LanguageCard"));
            Assert.That(device.Kind, Is.EqualTo(PeripheralKind.Motherboard));
            Assert.That(device.ProviderName, Is.EqualTo("Language Card"));
        });
    }

    /// <summary>
    /// Verifies that soft switch states are reported correctly.
    /// </summary>
    [Test]
    public void GetSoftSwitchStates_ReturnsExpectedStates()
    {
        var device = new LanguageCardDevice();

        var states = device.GetSoftSwitchStates();

        // Should return all 8 Language Card soft switches from the truth table
        Assert.That(states, Has.Count.EqualTo(8));
        Assert.Multiple(() =>
        {
            // Bank 2 switches
            Assert.That(states[0].Name, Is.EqualTo("LCBANK2RD"));
            Assert.That(states[0].Address, Is.EqualTo(0xC080));
            Assert.That(states[0].Description, Is.EqualTo("Bank 2 RAM read, write-protected"));
            Assert.That(states[1].Name, Is.EqualTo("LCBANK2WR"));
            Assert.That(states[1].Address, Is.EqualTo(0xC081));
            Assert.That(states[1].Description, Is.EqualTo("ROM read, Bank 2 RAM write (R�2)"));
            Assert.That(states[2].Name, Is.EqualTo("LCBANK2ROM"));
            Assert.That(states[2].Address, Is.EqualTo(0xC082));
            Assert.That(states[2].Description, Is.EqualTo("ROM read, RAM write-protected"));
            Assert.That(states[3].Name, Is.EqualTo("LCBANK2RW"));
            Assert.That(states[3].Address, Is.EqualTo(0xC083));
            Assert.That(states[3].Description, Is.EqualTo("Bank 2 RAM read/write (R�2)"));

            // Bank 1 switches
            Assert.That(states[4].Name, Is.EqualTo("LCBANK1RD"));
            Assert.That(states[4].Address, Is.EqualTo(0xC088));
            Assert.That(states[4].Description, Is.EqualTo("Bank 1 RAM read, write-protected"));
            Assert.That(states[5].Name, Is.EqualTo("LCBANK1WR"));
            Assert.That(states[5].Address, Is.EqualTo(0xC089));
            Assert.That(states[5].Description, Is.EqualTo("ROM read, Bank 1 RAM write (R�2)"));
            Assert.That(states[6].Name, Is.EqualTo("LCBANK1ROM"));
            Assert.That(states[6].Address, Is.EqualTo(0xC08A));
            Assert.That(states[6].Description, Is.EqualTo("ROM read, RAM write-protected"));
            Assert.That(states[7].Name, Is.EqualTo("LCBANK1RW"));
            Assert.That(states[7].Address, Is.EqualTo(0xC08B));
            Assert.That(states[7].Description, Is.EqualTo("Bank 1 RAM read/write (R�2)"));
        });
    }

    /// <summary>
    /// Verifies that initial state shows LCBANK1ROM ($C08A) as active.
    /// </summary>
    /// <remarks>
    /// On power-up/reset: Bank 1 selected, RAM read disabled, RAM write disabled.
    /// This matches the $C08A state in the truth table.
    /// </remarks>
    [Test]
    public void GetSoftSwitchStates_InitialState_ShowsBank1RomActive()
    {
        var device = new LanguageCardDevice();

        var states = device.GetSoftSwitchStates();

        Assert.Multiple(() =>
        {
            // Only LCBANK1ROM ($C08A) should be active in initial state
            Assert.That(states[0].Value, Is.False, "LCBANK2RD should not be active");
            Assert.That(states[1].Value, Is.False, "LCBANK2WR should not be active");
            Assert.That(states[2].Value, Is.False, "LCBANK2ROM should not be active");
            Assert.That(states[3].Value, Is.False, "LCBANK2RW should not be active");
            Assert.That(states[4].Value, Is.False, "LCBANK1RD should not be active");
            Assert.That(states[5].Value, Is.False, "LCBANK1WR should not be active");
            Assert.That(states[6].Value, Is.True, "LCBANK1ROM should be active (Bank 1, ROM, no write)");
            Assert.That(states[7].Value, Is.False, "LCBANK1RW should not be active");
        });
    }

    /// <summary>
    /// Verifies soft switch state after reading $C080 (Bank 2 RAM read, write-protected).
    /// </summary>
    [Test]
    public void GetSoftSwitchStates_AfterC080_ShowsBank2RdActive()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        dispatcher.Read(0x80, in context);

        var states = device.GetSoftSwitchStates();

        Assert.Multiple(() =>
        {
            Assert.That(states[0].Value, Is.True, "LCBANK2RD should be active");
            Assert.That(states[1].Value, Is.False, "LCBANK2WR should not be active");
            Assert.That(states[2].Value, Is.False, "LCBANK2ROM should not be active");
            Assert.That(states[3].Value, Is.False, "LCBANK2RW should not be active");
            Assert.That(states[4].Value, Is.False, "LCBANK1RD should not be active");
            Assert.That(states[5].Value, Is.False, "LCBANK1WR should not be active");
            Assert.That(states[6].Value, Is.False, "LCBANK1ROM should not be active");
            Assert.That(states[7].Value, Is.False, "LCBANK1RW should not be active");
        });
    }

    /// <summary>
    /// Verifies soft switch state after reading $C083 twice (Bank 2 RAM read/write).
    /// </summary>
    [Test]
    public void GetSoftSwitchStates_AfterC083Twice_ShowsBank2RwActive()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        dispatcher.Read(0x83, in context);
        dispatcher.Read(0x83, in context); // R�2 to enable write

        var states = device.GetSoftSwitchStates();

        Assert.Multiple(() =>
        {
            Assert.That(states[0].Value, Is.False, "LCBANK2RD should not be active");
            Assert.That(states[1].Value, Is.False, "LCBANK2WR should not be active");
            Assert.That(states[2].Value, Is.False, "LCBANK2ROM should not be active");
            Assert.That(states[3].Value, Is.True, "LCBANK2RW should be active");
            Assert.That(states[4].Value, Is.False, "LCBANK1RD should not be active");
            Assert.That(states[5].Value, Is.False, "LCBANK1WR should not be active");
            Assert.That(states[6].Value, Is.False, "LCBANK1ROM should not be active");
            Assert.That(states[7].Value, Is.False, "LCBANK1RW should not be active");
        });
    }

    /// <summary>
    /// Verifies that I/O handlers are registered at slot 0.
    /// </summary>
    [Test]
    public void RegisterHandlers_RegistersAtSlot0()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();

        device.RegisterHandlers(dispatcher);

        // Verify by reading from slot 0's offset ($80)
        var context = CreateTestContext(isSideEffectFree: true);
        var result = dispatcher.Read(0x80, in context);

        // Should return floating bus value (0xFF) rather than default/error
        Assert.That(result, Is.EqualTo(0xFF));
    }

    /// <summary>
    /// Verifies that RegisterHandlers throws on null dispatcher.
    /// </summary>
    [Test]
    public void RegisterHandlers_NullDispatcher_ThrowsArgumentNullException()
    {
        var device = new LanguageCardDevice();

        Assert.Throws<ArgumentNullException>(() => device.RegisterHandlers(null!));
    }

    /// <summary>
    /// Verifies that soft switch $C080 enables RAM read with Bank 2.
    /// </summary>
    [Test]
    public void SoftSwitch_C080_EnablesRamReadBank2()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        // Read $C080 (offset 0 from $C080)
        var context = CreateTestContext();
        dispatcher.Read(0x80, in context);

        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamReadEnabled, Is.True, "RAM read should be enabled");
            Assert.That(device.SelectedBank, Is.EqualTo(2), "Bank 2 should be selected");
            Assert.That(device.IsRamWriteEnabled, Is.False, "Write should remain disabled");
        });
    }

    /// <summary>
    /// Verifies that soft switch $C081 disables RAM read.
    /// </summary>
    [Test]
    public void SoftSwitch_C081_DisablesRamRead()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        // First enable RAM read
        var context = CreateTestContext();
        dispatcher.Read(0x80, in context);

        // Then read $C081 (offset 1)
        dispatcher.Read(0x81, in context);

        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamReadEnabled, Is.False, "RAM read should be disabled");
            Assert.That(device.SelectedBank, Is.EqualTo(2), "Bank 2 should still be selected");
        });
    }

    /// <summary>
    /// Verifies that soft switch $C088 enables RAM read with Bank 1.
    /// </summary>
    [Test]
    public void SoftSwitch_C088_EnablesRamReadBank1()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        // Read $C088 (offset 8 from $C080)
        var context = CreateTestContext();
        dispatcher.Read(0x88, in context);

        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamReadEnabled, Is.True, "RAM read should be enabled");
            Assert.That(device.SelectedBank, Is.EqualTo(1), "Bank 1 should be selected");
        });
    }

    /// <summary>
    /// Verifies that two odd reads enable writes.
    /// </summary>
    [Test]
    public void RxProtocol_TwoReadsOfSameOddAddress_EnablesWrite()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();

        // First read of $C083 (offset 3)
        dispatcher.Read(0x83, in context);
        Assert.That(device.IsRamWriteEnabled, Is.False, "Write should not be enabled after first read");

        // Second consecutive read of same address
        dispatcher.Read(0x83, in context);
        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamWriteEnabled, Is.True, "Write should be enabled after second read");
            Assert.That(device.IsRamReadEnabled, Is.True, "RAM read should also be enabled");
        });
    }

    /// <summary>
    /// Verifies that the second odd read enables writes even when the address differs.
    /// </summary>
    /// <remarks>
    /// Pre-write is a flag, not a remembered address. MAME's <c>lc_update</c> enables
    /// writing on any second odd read.
    /// </remarks>
    /// <param name="first">The first odd soft-switch offset from $C000.</param>
    /// <param name="second">The second odd soft-switch offset from $C000.</param>
    [TestCase(0x81, 0x89)]
    [TestCase(0x8B, 0x83)]
    public void RxProtocol_DifferentOddAddresses_EnablesWrite(byte first, byte second)
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        dispatcher.Read(first, in context);
        Assert.That(device.IsRamWriteEnabled, Is.False, "the first odd read only arms pre-write");

        dispatcher.Read(second, in context);
        Assert.That(device.IsRamWriteEnabled, Is.True, "the next odd read enables writes");
    }

    /// <summary>
    /// Verifies that reading an even address clears R�2 state and disables write.
    /// </summary>
    [Test]
    public void EvenAddressRead_ClearsRxAndDisablesWrite()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();

        // Enable write via R�2
        dispatcher.Read(0x83, in context);
        dispatcher.Read(0x83, in context);
        Assert.That(device.IsRamWriteEnabled, Is.True, "Write should be enabled");

        // Read even address $C080
        dispatcher.Read(0x80, in context);
        Assert.That(device.IsRamWriteEnabled, Is.False, "Write should be disabled after even address read");
    }

    /// <summary>
    /// Verifies that a write to $C082 selects ROM, the same as a read.
    /// </summary>
    /// <remarks>
    /// ProDOS returns from the MLI with <c>STA $C082</c>. The IIe MMU strobes the
    /// switch on that write.
    /// </remarks>
    [Test]
    public void Write_C082_SelectsRom()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        dispatcher.Read(0x83, in context);
        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamReadEnabled, Is.True, "precondition: one read of $C083 makes RAM readable");
            Assert.That(device.IsRamWriteEnabled, Is.False, "precondition: one read does not enable writes");
        });

        dispatcher.Write(0x82, 0x00, in context);

        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamReadEnabled, Is.False, "STA $C082 selects ROM");
            Assert.That(device.IsRamWriteEnabled, Is.False, "STA $C082 write-protects RAM");
            Assert.That(device.SelectedBank, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Verifies that two writes to $C083 select RAM reads but do not enable writes.
    /// </summary>
    /// <remarks>
    /// The enhanced self-test at <c>$C63B</c> and <c>$C63E</c> is <c>STA $C083</c>, not
    /// <c>LDA</c>. A write still selects bank 2 and RAM read, and it resets pre-write,
    /// so the pair leaves RAM write-protected.
    /// </remarks>
    [Test]
    public void Write_TwoAccessesOfC083_LeavesRamWriteDisabled()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        dispatcher.Write(0x83, 0x00, in context);
        dispatcher.Write(0x83, 0x00, in context);

        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamWriteEnabled, Is.False, "two STA $C083 do not enable writes");
            Assert.That(device.IsRamReadEnabled, Is.True, "STA $C083 still selects RAM for reads");
            Assert.That(device.SelectedBank, Is.EqualTo(2));
        });
    }

    /// <summary>
    /// Verifies that an odd write clears pre-write and leaves an enabled write enabled.
    /// </summary>
    [Test]
    public void Write_OddWrite_ClearsPrewriteAndKeepsEnabledWrite()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        dispatcher.Read(0x83, in context);
        dispatcher.Write(0x83, 0x00, in context);
        dispatcher.Read(0x83, in context);
        Assert.That(device.IsRamWriteEnabled, Is.False, "STA $C083 between two reads clears pre-write");

        dispatcher.Read(0x83, in context);
        dispatcher.Read(0x83, in context);
        Assert.That(device.IsRamWriteEnabled, Is.True);
        dispatcher.Write(0x83, 0x00, in context);
        Assert.That(device.IsRamWriteEnabled, Is.True, "an odd write does not write-protect RAM that is already enabled");
    }

    /// <summary>
    /// Verifies that a write to a different switch clears write-enable priming.
    /// </summary>
    [Test]
    public void Write_ToDifferentSwitch_BreaksWriteEnablePriming()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        dispatcher.Read(0x83, in context);
        dispatcher.Write(0x80, 0x00, in context);
        dispatcher.Read(0x83, in context);

        Assert.That(device.IsRamWriteEnabled, Is.False, "STA $C080 is a real access and clears priming");
    }

    /// <summary>
    /// Verifies that a side-effect-free write does not change the bank.
    /// </summary>
    [Test]
    public void SideEffectFreeWrite_DoesNotChangeState()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        dispatcher.Read(0x80, in context);
        Assert.That(device.IsRamReadEnabled, Is.True);

        var peek = CreateTestContext(isSideEffectFree: true);
        dispatcher.Write(0x82, 0x00, in peek);

        Assert.That(device.IsRamReadEnabled, Is.True, "a no-side-effect write must not select ROM");
    }

    /// <summary>
    /// Verifies that side-effect-free reads don't change state.
    /// </summary>
    [Test]
    public void SideEffectFreeRead_DoesNotChangeState()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        // Create side-effect-free context (used by debugger)
        var context = CreateTestContext(isSideEffectFree: true);

        // Read $C080 with side effects disabled
        dispatcher.Read(0x80, in context);

        Assert.That(device.IsRamReadEnabled, Is.False, "State should not change with side-effect-free read");
    }

    /// <summary>
    /// Verifies that Reset returns device to power-on state.
    /// </summary>
    [Test]
    public void Reset_ReturnsToPowerOnState()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();

        // Change state
        dispatcher.Read(0x83, in context);
        dispatcher.Read(0x83, in context);
        dispatcher.Read(0x88, in context);
        dispatcher.Read(0x8B, in context);
        dispatcher.Read(0x8B, in context);

        // Reset
        device.Reset();

        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamReadEnabled, Is.False, "RAM read should be disabled after reset");
            Assert.That(device.IsRamWriteEnabled, Is.False, "RAM write should be disabled after reset");
            Assert.That(device.SelectedBank, Is.EqualTo(1), "Bank 1 should be selected after reset");
        });
    }

    /// <summary>
    /// Verifies that RAM targets are created and accessible.
    /// </summary>
    [Test]
    public void RamTargets_AreCreated()
    {
        var device = new LanguageCardDevice();

        Assert.Multiple(() =>
        {
            Assert.That(device.Bank1Target, Is.Not.Null, "Bank1Target should be created");
            Assert.That(device.Bank2Target, Is.Not.Null, "Bank2Target should be created");
            Assert.That(device.HighTarget, Is.Not.Null, "HighTarget should be created");
        });
    }

    /// <summary>
    /// Verifies that I/O handlers span all 16 soft switch addresses.
    /// </summary>
    [Test]
    public void IOHandlers_CoverAll16Addresses()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext(isSideEffectFree: true);

        // Verify all 16 offsets (0x80-0x8F) are handled
        for (byte offset = 0x80; offset <= 0x8F; offset++)
        {
            var result = dispatcher.Read(offset, in context);
            Assert.That(result, Is.EqualTo(0xFF), $"Offset ${offset:X2} should return floating bus");
        }
    }

    /// <summary>
    /// Verifies that language-card switch reads return the configured floating-bus byte.
    /// </summary>
    [Test]
    public void IOHandlers_WithFloatingBusSource_ReturnConfiguredByte()
    {
        var source = new StubFloatingBusSource(0xC7);
        var device = new LanguageCardDevice(source);
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        byte result = dispatcher.Read(0x80, in context);

        Assert.That(result, Is.EqualTo(0xC7));
    }

    /// <summary>
    /// Verifies soft switch bit 3 bank selection logic.
    /// </summary>
    /// <param name="offset">The soft switch offset.</param>
    /// <param name="expectedBank">The expected bank selection.</param>
    [TestCase(0x00, 2)] // $C080: bit 3 = 0 -> Bank 2
    [TestCase(0x01, 2)] // $C081: bit 3 = 0 -> Bank 2
    [TestCase(0x07, 2)] // $C087: bit 3 = 0 -> Bank 2
    [TestCase(0x08, 1)] // $C088: bit 3 = 1 -> Bank 1
    [TestCase(0x09, 1)] // $C089: bit 3 = 1 -> Bank 1
    [TestCase(0x0F, 1)] // $C08F: bit 3 = 1 -> Bank 1
    public void BankSelection_BasedOnBit3(byte offset, int expectedBank)
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        dispatcher.Read((byte)(0x80 + offset), in context);

        Assert.That(device.SelectedBank, Is.EqualTo(expectedBank));
    }

    /// <summary>
    /// Verifies RAM read enable based on bits 0 and 1.
    /// </summary>
    /// <param name="offset">The soft switch offset.</param>
    /// <param name="expectedRamRead">Whether RAM read should be enabled.</param>
    [TestCase(0x00, true)] // $C080: bits 0,1 = 00 -> RAM
    [TestCase(0x01, false)] // $C081: bits 0,1 = 01 -> ROM
    [TestCase(0x02, false)] // $C082: bits 0,1 = 10 -> ROM
    [TestCase(0x03, true)] // $C083: bits 0,1 = 11 -> RAM
    [TestCase(0x08, true)] // $C088: bits 0,1 = 00 -> RAM
    [TestCase(0x09, false)] // $C089: bits 0,1 = 01 -> ROM
    [TestCase(0x0A, false)] // $C08A: bits 0,1 = 10 -> ROM
    [TestCase(0x0B, true)] // $C08B: bits 0,1 = 11 -> RAM
    public void RamReadEnable_BasedOnBits0And1(byte offset, bool expectedRamRead)
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);

        var context = CreateTestContext();
        dispatcher.Read((byte)(0x80 + offset), in context);

        Assert.That(device.IsRamReadEnabled, Is.EqualTo(expectedRamRead));
    }

    /// <summary>
    /// Verifies that $C011 and $C012 return $00 on construction.
    /// </summary>
    [Test]
    public void StatusReads_OnConstruction_ReturnZero()
    {
        var (_, dispatcher) = CreateRegisteredCard();

        var context = CreateTestContext();
        Assert.Multiple(() =>
        {
            Assert.That(dispatcher.Read(0x11, in context), Is.EqualTo(0x00), "$C011 should report Bank 1");
            Assert.That(dispatcher.Read(0x12, in context), Is.EqualTo(0x00), "$C012 should report ROM reads");
        });
    }

    /// <summary>
    /// Verifies that a single Language Card switch read sets $C011 and $C012.
    /// </summary>
    /// <param name="switchOffset">The Language Card switch offset from $C000.</param>
    /// <param name="expectedBank2">The expected $C011 status byte.</param>
    /// <param name="expectedRam">The expected $C012 status byte.</param>
    [TestCase(0x80, 0x80, 0x80)]
    [TestCase(0x81, 0x80, 0x00)]
    [TestCase(0x88, 0x00, 0x80)]
    [TestCase(0x89, 0x00, 0x00)]
    public void StatusReads_AfterSingleSwitchRead_ReturnBankAndRamState(
        byte switchOffset,
        byte expectedBank2,
        byte expectedRam)
    {
        var (_, dispatcher) = CreateRegisteredCard();
        var context = CreateTestContext();
        dispatcher.Read(switchOffset, in context);

        Assert.Multiple(() =>
        {
            Assert.That(dispatcher.Read(0x11, in context), Is.EqualTo(expectedBank2));
            Assert.That(dispatcher.Read(0x12, in context), Is.EqualTo(expectedRam));
        });
    }

    /// <summary>
    /// Verifies that Reset restores $C011 and $C012 to $00 and leaves the handlers registered.
    /// </summary>
    [Test]
    public void StatusReads_AfterReset_ReturnZero()
    {
        var (device, dispatcher) = CreateRegisteredCard();
        var context = CreateTestContext();
        dispatcher.Read(0x80, in context);

        device.Reset();

        Assert.Multiple(() =>
        {
            Assert.That(dispatcher.Read(0x11, in context), Is.EqualTo(0x00), "$C011 should report Bank 1 after Reset");
            Assert.That(dispatcher.Read(0x12, in context), Is.EqualTo(0x00), "$C012 should report ROM reads after Reset");
        });
    }

    /// <summary>
    /// Verifies that OnResetReleased restores $C011 and $C012 to $00 and leaves the handlers registered.
    /// </summary>
    [Test]
    public void StatusReads_AfterOnResetReleased_ReturnZero()
    {
        var (device, dispatcher) = CreateRegisteredCard();
        var context = CreateTestContext();
        dispatcher.Read(0x80, in context);

        device.OnResetReleased(0);

        Assert.Multiple(() =>
        {
            Assert.That(dispatcher.Read(0x11, in context), Is.EqualTo(0x00), "$C011 should report Bank 1 after OnResetReleased");
            Assert.That(dispatcher.Read(0x12, in context), Is.EqualTo(0x00), "$C012 should report ROM reads after OnResetReleased");
        });
    }

    /// <summary>
    /// Verifies that status reads do not change Language Card write-enable, bank, or read source.
    /// </summary>
    /// <param name="oddSwitch">The odd Language Card switch offset from $C000.</param>
    /// <param name="statusSideEffectFree">Whether status reads use a side-effect-free context.</param>
    [TestCase(0x81, false)]
    [TestCase(0x81, true)]
    [TestCase(0x83, false)]
    [TestCase(0x83, true)]
    public void StatusReads_HaveNoSideEffects(byte oddSwitch, bool statusSideEffectFree)
    {
        var (device, dispatcher) = CreateRegisteredCard();
        var context = CreateTestContext();
        var statusContext = CreateTestContext(isSideEffectFree: statusSideEffectFree);

        dispatcher.Read(0x82, in context);

        ReadStatus(dispatcher, in statusContext);
        Assert.That(device.IsRamWriteEnabled, Is.False, "status reads must not enable writes");

        dispatcher.Read(oddSwitch, in context);
        Assert.That(device.IsRamWriteEnabled, Is.False, "the first odd read only arms pre-write");

        int bankAfterArm = device.SelectedBank;
        bool ramReadAfterArm = device.IsRamReadEnabled;
        ReadStatus(dispatcher, in statusContext);
        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamWriteEnabled, Is.False, "status reads must not complete pre-write");
            Assert.That(device.SelectedBank, Is.EqualTo(bankAfterArm), "status reads must not change the selected bank");
            Assert.That(device.IsRamReadEnabled, Is.EqualTo(ramReadAfterArm), "status reads must not change the read source");
        });

        dispatcher.Read(oddSwitch, in context);
        Assert.That(device.IsRamWriteEnabled, Is.True, "the second odd read enables writes");

        int bankAfterEnable = device.SelectedBank;
        bool ramReadAfterEnable = device.IsRamReadEnabled;
        ReadStatus(dispatcher, in statusContext);
        Assert.Multiple(() =>
        {
            Assert.That(device.IsRamWriteEnabled, Is.True, "status reads must not write-protect RAM");
            Assert.That(device.SelectedBank, Is.EqualTo(bankAfterEnable), "status reads must not change the selected bank");
            Assert.That(device.IsRamReadEnabled, Is.EqualTo(ramReadAfterEnable), "status reads must not change the read source");
        });
    }

    /// <summary>
    /// Verifies that Language Card status reads and keyboard strobe writes coexist in either registration order.
    /// </summary>
    /// <param name="keyboardFirst">Whether the keyboard registers before the Language Card.</param>
    [TestCase(true)]
    [TestCase(false)]
    public void StatusReads_PreserveKeyboardStrobeWrites(bool keyboardFirst)
    {
        var device = new LanguageCardDevice();
        var keyboard = new AppleIIeKeyboard();
        var dispatcher = new IOPageDispatcher();

        if (keyboardFirst)
        {
            keyboard.RegisterHandlers(dispatcher);
            device.RegisterHandlers(dispatcher);
        }
        else
        {
            device.RegisterHandlers(dispatcher);
            keyboard.RegisterHandlers(dispatcher);
        }

        var context = CreateTestContext();
        dispatcher.Read(0x80, in context);

        for (byte offset = 0x11; offset <= 0x1F; offset++)
        {
            keyboard.KeyDown(0x41);
            Assert.Multiple(() =>
            {
                Assert.That(dispatcher.Read(0x11, in context), Is.EqualTo(0x80), $"$C011 should stay $80 while reading status at ${offset:X2}");
                Assert.That(dispatcher.Read(0x12, in context), Is.EqualTo(0x80), $"$C012 should stay $80 while reading status at ${offset:X2}");
                Assert.That(keyboard.KeyData, Is.EqualTo(0xC1), $"status reads must not clear the strobe before write ${offset:X2}");
            });

            dispatcher.Write(offset, 0x00, in context);
            Assert.Multiple(() =>
            {
                Assert.That(keyboard.KeyData, Is.EqualTo(0x41), $"write to ${offset:X2} should clear the strobe");
                Assert.That(dispatcher.Read(0x11, in context), Is.EqualTo(0x80), $"$C011 should stay $80 after write ${offset:X2}");
                Assert.That(dispatcher.Read(0x12, in context), Is.EqualTo(0x80), $"$C012 should stay $80 after write ${offset:X2}");
            });
        }
    }

    private static (LanguageCardDevice Device, IOPageDispatcher Dispatcher) CreateRegisteredCard()
    {
        var device = new LanguageCardDevice();
        var dispatcher = new IOPageDispatcher();
        device.RegisterHandlers(dispatcher);
        return (device, dispatcher);
    }

    private static void ReadStatus(IOPageDispatcher dispatcher, in BusAccess context)
    {
        _ = dispatcher.Read(0x11, in context);
        _ = dispatcher.Read(0x12, in context);
    }

    private static BusAccess CreateTestContext(bool isSideEffectFree = false)
    {
        var flags = isSideEffectFree ? AccessFlags.NoSideEffects : AccessFlags.None;

        return new(
            Address: 0xC080,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 0,
            Cycle: 0,
            Flags: flags);
    }

    private sealed class StubFloatingBusSource(byte value) : IFloatingBusSource
    {
        public byte ReadFloatingBus(ulong cycle) => value;
    }
}