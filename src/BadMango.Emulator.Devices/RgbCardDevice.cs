// <copyright file="RgbCardDevice.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

using Interfaces;

/// <summary>
/// Optional RGB motherboard device. It owns the Video-7 mode register and watches AN3 and 80COL.
/// </summary>
/// <remarks>
/// <para>
/// The card is modeled as a motherboard device, not a slot card. It does not own AN3 or 80COL.
/// It wraps the existing <c>$C05E</c> and <c>$C05F</c> handlers and samples the AN3 level
/// <see cref="IVideoDevice"/> holds, including after that device clears AN3 on reset.
/// </para>
/// <para>
/// AN3 changing from clear to set clocks the inverse of 80COL into the 2-bit register.
/// Reads and writes both operate AN3. Side-effect-free peeks do not clock, because they do
/// not change AN3. Power-on sets the register to 3. A warm machine reset leaves it unchanged.
/// The reset line itself does not clock. After reset has cleared AN3, the Autostart firmware
/// <c>$C05F</c> access is a clear-to-set edge and clocks the register. Emulator-thread
/// clocking and logging allocate nothing and take no lock.
/// </para>
/// </remarks>
[DeviceType("rgb-card")]
public sealed class RgbCardDevice : IRgbCardDevice, IResetReceiver, IMachineBuiltCallback
{
    private const byte An3OffOffset = 0x5E;
    private const byte An3OnOffset = 0x5F;

    private readonly RgbModeRegister modeRegister = new();
    private IVideoDevice? videoDevice;
    private IExtended80ColumnDevice? extended80ColumnDevice;
    private IDisplaySwitchLog? displaySwitchLog;
    private IOPageDispatcher? dispatcher;
    private SoftSwitchReadHandler? innerAn3OffRead;
    private SoftSwitchWriteHandler? innerAn3OffWrite;
    private SoftSwitchReadHandler? innerAn3OnRead;
    private SoftSwitchWriteHandler? innerAn3OnWrite;
    private bool attached;

    /// <inheritdoc />
    public string Name => "RGB Card";

    /// <inheritdoc />
    public string DeviceType => "RgbCard";

    /// <inheritdoc />
    public PeripheralKind Kind => PeripheralKind.Motherboard;

    /// <inheritdoc />
    public bool Flag1 => modeRegister.Flag1;

    /// <inheritdoc />
    public bool Flag2 => modeRegister.Flag2;

    /// <inheritdoc />
    public int ModeRegister => modeRegister.Value;

    /// <inheritdoc />
    public void Initialize(IEventContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        videoDevice = context.GetComponent<IVideoDevice>();
        extended80ColumnDevice = context.GetComponent<IExtended80ColumnDevice>();
        displaySwitchLog = context.GetComponent<IDisplaySwitchLog>();
        dispatcher = context.GetComponent<IOPageDispatcher>();
    }

    /// <inheritdoc />
    public void RegisterHandlers(IOPageDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        this.dispatcher = dispatcher;
        AttachAnnunciator3Observer();
    }

    /// <inheritdoc />
    public void OnMachineBuilt(IMachine machine)
    {
        ArgumentNullException.ThrowIfNull(machine);
        dispatcher ??= machine.GetComponent<IOPageDispatcher>();
        videoDevice ??= machine.GetComponent<IVideoDevice>();
        extended80ColumnDevice ??= machine.GetComponent<IExtended80ColumnDevice>();
        displaySwitchLog ??= machine.GetComponent<IDisplaySwitchLog>();
        AttachAnnunciator3Observer();
    }

    /// <inheritdoc />
    public void Reset()
    {
        bool flag1Changed = !modeRegister.Flag1;
        bool flag2Changed = !modeRegister.Flag2;
        modeRegister.PowerOn();
        if (flag1Changed)
        {
            displaySwitchLog?.Record(DisplaySwitch.RgbMode0, true);
        }

        if (flag2Changed)
        {
            displaySwitchLog?.Record(DisplaySwitch.RgbMode1, true);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// A warm machine reset leaves F1 and F2 unchanged and does not clock the register.
    /// AN3 itself is owned by the video device; this card samples whatever level that
    /// device holds after reset, so a later firmware <c>$C05F</c> access can clock.
    /// </remarks>
    public void OnResetAsserted(Core.Cycle cycle)
    {
    }

    /// <inheritdoc />
    public void OnResetReleased(Core.Cycle cycle)
    {
    }

    private void AttachAnnunciator3Observer()
    {
        if (attached || dispatcher is null)
        {
            return;
        }

        innerAn3OffRead = dispatcher.GetReadHandler(An3OffOffset);
        innerAn3OffWrite = dispatcher.GetWriteHandler(An3OffOffset);
        innerAn3OnRead = dispatcher.GetReadHandler(An3OnOffset);
        innerAn3OnWrite = dispatcher.GetWriteHandler(An3OnOffset);
        if (innerAn3OffRead is null
            && innerAn3OffWrite is null
            && innerAn3OnRead is null
            && innerAn3OnWrite is null)
        {
            return;
        }

        dispatcher.Register(An3OffOffset, ReadAn3Off, WriteAn3Off);
        dispatcher.Register(An3OnOffset, ReadAn3On, WriteAn3On);
        attached = true;
    }

    private byte ReadAn3Off(byte offset, in BusAccess context)
    {
        bool wasOn = Annunciator3On();
        byte value = innerAn3OffRead is not null ? innerAn3OffRead(offset, in context) : (byte)0xFF;
        ObserveAnnunciator3(wasOn);
        return value;
    }

    private void WriteAn3Off(byte offset, byte value, in BusAccess context)
    {
        bool wasOn = Annunciator3On();
        innerAn3OffWrite?.Invoke(offset, value, in context);
        ObserveAnnunciator3(wasOn);
    }

    private byte ReadAn3On(byte offset, in BusAccess context)
    {
        bool wasOn = Annunciator3On();
        byte value = innerAn3OnRead is not null ? innerAn3OnRead(offset, in context) : (byte)0xFF;
        ObserveAnnunciator3(wasOn);
        return value;
    }

    private void WriteAn3On(byte offset, byte value, in BusAccess context)
    {
        bool wasOn = Annunciator3On();
        innerAn3OnWrite?.Invoke(offset, value, in context);
        ObserveAnnunciator3(wasOn);
    }

    private void ObserveAnnunciator3(bool wasOn)
    {
        if (!wasOn && Annunciator3On())
        {
            ClockModeRegister();
        }
    }

    private void ClockModeRegister()
    {
        bool col80 = extended80ColumnDevice?.Is80ColumnEnabled ?? false;
        if (!modeRegister.Clock(col80, out bool flag1Changed, out bool flag2Changed))
        {
            return;
        }

        if (flag1Changed)
        {
            displaySwitchLog?.Record(DisplaySwitch.RgbMode0, modeRegister.Flag1);
        }

        if (flag2Changed)
        {
            displaySwitchLog?.Record(DisplaySwitch.RgbMode1, modeRegister.Flag2);
        }
    }

    private bool Annunciator3On() => videoDevice?.Annunciators[3] ?? false;
}