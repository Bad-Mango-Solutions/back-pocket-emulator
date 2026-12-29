// <copyright file="PocketSerialIrqBinding.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;
using BadMango.Emulator.Core;
using BadMango.Emulator.Core.Interfaces.Signaling;
using BadMango.Emulator.Core.Signaling;

/// <summary>
/// Drives the PocketSerial bus IRQ source from ACIA IRQ state and SW2-6.
/// </summary>
internal sealed class PocketSerialIrqBinding
{
    private readonly Func<bool> disposed;
    private readonly Func<bool> interruptsEnabled;
    private readonly Func<bool> aciaIrqPending;
    private readonly Func<IMachine?> machine;
    private readonly Func<int> slotNumber;
    private readonly Func<string> deviceType;
    private readonly Func<ISignalBus?> signals;
    private readonly Func<Cycle> currentCycle;
    private int? irqDeviceId;
    private bool irqSourceAsserted;

    /// <summary>
    /// Initializes a new instance of the <see cref="PocketSerialIrqBinding"/> class.
    /// </summary>
    /// <param name="disposed">Returns whether the card is disposed.</param>
    /// <param name="interruptsEnabled">Returns whether SW2-6 connects IRQ to the bus.</param>
    /// <param name="aciaIrqPending">Returns whether the ACIA IRQ flag is set.</param>
    /// <param name="machine">Returns the attached machine, if any.</param>
    /// <param name="slotNumber">Returns the card slot.</param>
    /// <param name="deviceType">Returns the device type name.</param>
    /// <param name="signals">Returns the signal bus, if any.</param>
    /// <param name="currentCycle">Returns the current cycle.</param>
    public PocketSerialIrqBinding(
        Func<bool> disposed,
        Func<bool> interruptsEnabled,
        Func<bool> aciaIrqPending,
        Func<IMachine?> machine,
        Func<int> slotNumber,
        Func<string> deviceType,
        Func<ISignalBus?> signals,
        Func<Cycle> currentCycle)
    {
        this.disposed = disposed;
        this.interruptsEnabled = interruptsEnabled;
        this.aciaIrqPending = aciaIrqPending;
        this.machine = machine;
        this.slotNumber = slotNumber;
        this.deviceType = deviceType;
        this.signals = signals;
        this.currentCycle = currentCycle;
    }

    /// <summary>
    /// Gets a value indicating whether this card's IRQ source is asserted.
    /// </summary>
    public bool SourceAsserted => irqSourceAsserted;

    /// <summary>
    /// Clears the cached device-registry id after a slot change.
    /// </summary>
    public void ClearDeviceId() => irqDeviceId = null;

    /// <summary>
    /// Drops the machine and signal-bus references.
    /// </summary>
    public void Detach()
    {
        irqDeviceId = null;
    }

    /// <summary>
    /// Releases the bus IRQ source.
    /// </summary>
    public void ReleaseSource() => Release();

    /// <summary>
    /// Asserts or releases the bus IRQ source to match the current ACIA and DIP state.
    /// </summary>
    public void Sync()
    {
        bool shouldAssert = !disposed() && interruptsEnabled() && aciaIrqPending();
        if (shouldAssert)
        {
            Assert();
            return;
        }

        Release();
    }

    private void Assert()
    {
        ISignalBus? bus = signals();
        if (irqSourceAsserted || !TryResolveDeviceId(out int deviceId) || bus is null)
        {
            return;
        }

        // Bookkeeping is updated before Assert so a synchronous SignalChanged
        // subscriber that clears status bit 7 can deassert this source.
        irqSourceAsserted = true;
        bus.Assert(SignalLine.IRQ, deviceId, currentCycle());
        Sync();
    }

    private void Release()
    {
        ISignalBus? bus = signals();
        if (!irqSourceAsserted || bus is null || irqDeviceId is not int deviceId)
        {
            irqSourceAsserted = false;
            return;
        }

        // Bookkeeping is updated before Deassert so a nested interrupt raised
        // during SignalChanged can assert this source again.
        irqSourceAsserted = false;
        bus.Deassert(SignalLine.IRQ, deviceId, currentCycle());
        Sync();
    }

    private bool TryResolveDeviceId(out int deviceId)
    {
        if (irqDeviceId is int cached)
        {
            deviceId = cached;
            return true;
        }

        IDeviceRegistry? registry = machine()?.Devices;
        int slot = slotNumber();
        if (registry is null || slot is < 1 or > 7)
        {
            deviceId = 0;
            return false;
        }

        string wiringPath = $"Slot/{slot}/{deviceType()}";
        foreach (DeviceInfo info in registry.GetAll())
        {
            if (string.Equals(info.WiringPath, wiringPath, StringComparison.Ordinal))
            {
                irqDeviceId = info.Id;
                deviceId = info.Id;
                return true;
            }
        }

        deviceId = 0;
        return false;
    }
}