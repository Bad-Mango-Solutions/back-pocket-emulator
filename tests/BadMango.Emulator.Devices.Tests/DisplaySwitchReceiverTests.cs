// <copyright file="DisplaySwitchReceiverTests.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices.Tests;

using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Systems;

/// <summary>
/// PAGE2 and HIRES stay aligned when the auxiliary memory controller owns $C054-$C057.
/// </summary>
[TestFixture]
public sealed class DisplaySwitchReceiverTests
{
    private const byte Page1Marker = 0x11;
    private const byte Page2Marker = 0x22;

    /// <summary>
    /// Verifies a read or write of $C055/$C054 updates both devices and the next floating-bus byte.
    /// </summary>
    [Test]
    public void PageSwitches_UpdateVideoAndFloatingBus()
    {
        using IMachine machine = CreateMachine(out VideoDevice video, out AuxiliaryMemoryController aux);
        ushort page1 = ScannerAddress.Compute(0, 0, DisplaySwitchState.Default);
        ushort page2 = ScannerAddress.Compute(0, 0, DisplaySwitchState.Default.With(DisplaySwitch.Page2, true));
        Paint(machine, page1, Page1Marker);
        Paint(machine, page2, Page2Marker);

        byte selected = Read(machine, 0xC055);
        Assert.Multiple(() =>
        {
            Assert.That(selected, Is.EqualTo(Page2Marker));
            Assert.That(Read(machine, 0xC020), Is.EqualTo(Page2Marker));
            Assert.That(video.IsPage2, Is.True);
            Assert.That(aux.IsPage2Selected, Is.True);
            Assert.That(Logged(video), Does.Contain(new DisplaySwitchEvent(PowerOnCycle(), DisplaySwitch.Page2, true)));
        });

        byte restored = Read(machine, 0xC054);
        Assert.Multiple(() =>
        {
            Assert.That(restored, Is.EqualTo(Page1Marker));
            Assert.That(Read(machine, 0xC020), Is.EqualTo(Page1Marker));
            Assert.That(video.IsPage2, Is.False);
            Assert.That(aux.IsPage2Selected, Is.False);
        });

        Write(machine, 0xC055);
        Assert.Multiple(() =>
        {
            Assert.That(Read(machine, 0xC020), Is.EqualTo(Page2Marker));
            Assert.That(video.IsPage2, Is.True);
            Assert.That(aux.IsPage2Selected, Is.True);
        });

        Write(machine, 0xC054);
        Assert.Multiple(() =>
        {
            Assert.That(Read(machine, 0xC020), Is.EqualTo(Page1Marker));
            Assert.That(video.IsPage2, Is.False);
            Assert.That(aux.IsPage2Selected, Is.False);
        });
    }

    /// <summary>
    /// Verifies $C057/$C056 update both devices and the floating bus uses the new hi-res page.
    /// </summary>
    [Test]
    public void HiresSwitches_UpdateVideoAndFloatingBus()
    {
        using IMachine machine = CreateMachine(out VideoDevice video, out AuxiliaryMemoryController aux);
        _ = Read(machine, 0xC050);

        DisplaySwitchState hires = DisplaySwitchState.Default
            .With(DisplaySwitch.Text, false)
            .With(DisplaySwitch.HiRes, true);
        ushort page1 = ScannerAddress.Compute(0, 0, hires);
        ushort page2 = ScannerAddress.Compute(0, 0, hires.With(DisplaySwitch.Page2, true));
        Paint(machine, page1, Page1Marker);
        Paint(machine, page2, Page2Marker);

        byte hiresByte = Read(machine, 0xC057);
        Assert.Multiple(() =>
        {
            Assert.That(hiresByte, Is.EqualTo(Page1Marker));
            Assert.That(Read(machine, 0xC020), Is.EqualTo(Page1Marker));
            Assert.That(video.IsHiRes, Is.True);
            Assert.That(aux.IsHiResSelected, Is.True);
            Assert.That(Logged(video), Does.Contain(new DisplaySwitchEvent(PowerOnCycle(), DisplaySwitch.HiRes, true)));
        });

        _ = Read(machine, 0xC055);
        Assert.That(Read(machine, 0xC020), Is.EqualTo(Page2Marker));

        _ = Read(machine, 0xC056);
        DisplaySwitchState textPage2 = DisplaySwitchState.Default.With(DisplaySwitch.Page2, true);
        ushort textAddress = ScannerAddress.Compute(0, 0, textPage2);
        Paint(machine, textAddress, 0x33);
        Assert.Multiple(() =>
        {
            Assert.That(video.IsHiRes, Is.False);
            Assert.That(aux.IsHiResSelected, Is.False);
            Assert.That(Read(machine, 0xC020), Is.EqualTo(0x33));
        });
    }

    /// <summary>
    /// Verifies a side-effect-free PAGE2 or HIRES read leaves both devices and the floating bus alone.
    /// </summary>
    [Test]
    public void SideEffectFreeReads_LeavePageAndHiresUnchanged()
    {
        using IMachine machine = CreateMachine(out VideoDevice video, out AuxiliaryMemoryController aux);
        ushort page1 = ScannerAddress.Compute(0, 0, DisplaySwitchState.Default);
        Paint(machine, page1, Page1Marker);
        int before = video.GetBackSwitchLogSlot().Count;

        _ = Read(machine, 0xC055, AccessFlags.NoSideEffects);
        _ = Read(machine, 0xC057, AccessFlags.NoSideEffects);

        Assert.Multiple(() =>
        {
            Assert.That(video.IsPage2, Is.False);
            Assert.That(aux.IsPage2Selected, Is.False);
            Assert.That(video.IsHiRes, Is.False);
            Assert.That(aux.IsHiResSelected, Is.False);
            Assert.That(Read(machine, 0xC020), Is.EqualTo(Page1Marker));
            Assert.That(video.GetBackSwitchLogSlot().Count, Is.EqualTo(before));
        });
    }

    private static uint PowerOnCycle() => (uint)VideoDevice.VBlankDurationCycles;

    private static DisplaySwitchEvent[] Logged(VideoDevice video)
    {
        DisplaySwitchLogSlot slot = video.GetBackSwitchLogSlot();
        var events = new DisplaySwitchEvent[slot.Count];
        slot.Events.AsSpan(0, slot.Count).CopyTo(events);
        return events;
    }

    private static void Paint(IMachine machine, ushort address, byte value)
    {
        var ram = machine.GetComponent<Pocket2eMachineBuilderExtensions.MainRamComponent>();
        Assert.That(ram, Is.Not.Null);
        ram!.Memory.AsSpan()[address] = value;
    }

    private static byte Read(IMachine machine, ushort address, AccessFlags flags = AccessFlags.None)
    {
        var access = Access(machine, address, flags);
        return machine.Bus.Read8(access);
    }

    private static void Write(IMachine machine, ushort address)
    {
        var access = Access(machine, address, AccessFlags.None);
        machine.Bus.Write8(access, 0);
    }

    private static BusAccess Access(IMachine machine, ushort address, AccessFlags flags)
    {
        return new(
            Address: address,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Atomic,
            EmulationFlag: true,
            Intent: AccessIntent.DataRead,
            SourceId: 1,
            Cycle: (ulong)machine.Scheduler.Now,
            Flags: flags);
    }

    private static IMachine CreateMachine(out VideoDevice video, out AuxiliaryMemoryController aux)
    {
        video = new VideoDevice();
        IMachine machine = new MachineBuilder()
            .AsPocket2e()
            .AddMotherboardDevice(video)
            .WithStubRom()
            .Build();
        aux = machine.GetComponent<AuxiliaryMemoryController>()
            ?? throw new InvalidOperationException("Auxiliary memory controller should be installed.");
        return machine;
    }
}