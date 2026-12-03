// <copyright file="IwmMode.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

/// <summary>
/// Bits of the IWM mode register. The reset value is <see cref="None"/>, which is
/// Disk II-compatible mode.
/// </summary>
/// <remarks>
/// <para>
/// The 1982 IWM specification clears all eight bits when <c>/RESET</c> is low and
/// describes that state as compatible with the Disk II interface. Any set bit leaves
/// Disk II-compatible mode. Bit 7 is reserved and has no named flag; a value with
/// bit 7 set is still stored, and it is not <see cref="None"/>.
/// </para>
/// <para>
/// <see cref="LatchMode"/>, <see cref="Asynchronous"/>, <see cref="FastBitCell"/>, and
/// <see cref="Clock8MHz"/> are stored so a later slice can honor them. This register
/// block does not implement latch mode, the asynchronous handshake, 2 µs bit cells,
/// or the 8 MHz divisor. An IWM 3.5" drive is out of scope. <see cref="TimerDisabled"/>
/// and <see cref="TestMode"/> do affect the motor-off hold and whether a mode write is
/// accepted, because those are what keep the block in Disk II-compatible mode.
/// <see cref="MarkZeroReset"/> is stored and never treated as a daisy-chain tail.
/// </para>
/// </remarks>
[Flags]
public enum IwmMode : byte
{
    /// <summary>
    /// All bits clear. Synchronous handshake, 4 µs bit cells, 7 MHz descriptor,
    /// one-second motor-off timer, latch mode off, and test mode off.
    /// </summary>
    None = 0,

    /// <summary>
    /// Bit 0. Latch the read-data MSB. Stored only. The synchronous read path serves
    /// one fresh nibble per spin position, the same way a Disk II does.
    /// </summary>
    LatchMode = 1 << 0,

    /// <summary>
    /// Bit 1. Asynchronous handshake. Stored only; not implemented in this block.
    /// </summary>
    Asynchronous = 1 << 1,

    /// <summary>
    /// Bit 2. The one-second motor-off timer is disabled, so enable follows the motor
    /// command on the access. Clear is the Disk II-compatible hold.
    /// </summary>
    TimerDisabled = 1 << 2,

    /// <summary>
    /// Bit 3. Fast mode (2 µs bit cells). Stored only; not implemented in this block.
    /// </summary>
    FastBitCell = 1 << 3,

    /// <summary>
    /// Bit 4. Divide FCLK by 8 instead of 7. Stored only; settle counts are the host's.
    /// </summary>
    Clock8MHz = 1 << 4,

    /// <summary>
    /// Bit 5. Test mode. A mode-register write is accepted even while the motor-off
    /// timer is still holding enable. Other test-mode behavior is not implemented.
    /// </summary>
    TestMode = 1 << 5,

    /// <summary>
    /// Bit 6. Mark-zero reset on the original IWM. Stored and not interpreted.
    /// This block does not model a daisy-chain tail and does not forward SmartPort packets.
    /// </summary>
    MarkZeroReset = 1 << 6,
}