// <copyright file="IDriveLines.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Core;

/// <summary>
/// Cable between a disk controller and one mechanism: stepper phases, drive enable,
/// write request, write data, read data, and the sense (write-protect) line.
/// </summary>
/// <remarks>
/// <para>
/// The host owns the soft switches, the Q6/Q7 latches, the motor timer, and which
/// mechanism is selected. Selecting a unit is not a line on this interface: the host
/// asserts <see cref="SetDriveEnable"/> on the selected mechanism and releases it on
/// the others. The mechanism owns the stepper, the head, the mounted media, the
/// write-protect sense, and the nibble stream.
/// </para>
/// <para>
/// <see cref="Drive525"/> is the 5.25" implementation. A Disk II card
/// (<see cref="DiskIIController"/>) is the first host; an IWM core can drive the same
/// contract. Settle deadlines and the spin-clock anchor are not cable lines. The host
/// writes them onto the mechanism; this interface does not expose them.
/// </para>
/// </remarks>
public interface IDriveLines
{
    /// <summary>
    /// Gets the stepper phase lines. Bit <c>i</c> is set when phase <c>i</c> is energized.
    /// </summary>
    /// <value>The latched four-bit phase mask.</value>
    int PhaseLines { get; }

    /// <summary>
    /// Gets a value indicating whether this mechanism's enable line is asserted.
    /// </summary>
    /// <value><see langword="true"/> when the host is enabling this mechanism.</value>
    bool DriveEnable { get; }

    /// <summary>
    /// Gets a value indicating whether the write-request line is asserted.
    /// </summary>
    /// <value><see langword="true"/> when the host is requesting write mode.</value>
    bool WriteRequest { get; }

    /// <summary>
    /// Gets the sense line: <see langword="true"/> when the mounted medium is write-protected.
    /// An empty mechanism senses as not protected.
    /// </summary>
    /// <value><see langword="true"/> when the mounted <see cref="BadMango.Emulator.Storage.Media.I525Media"/> is read-only.</value>
    bool Sense { get; }

    /// <summary>
    /// Sets the phase lines. A newly energized phase steps the head; releasing a phase does not.
    /// </summary>
    /// <param name="phaseMask">
    /// Bit <c>i</c> energizes phase <c>i</c>. Only the low four bits are stored.
    /// A Disk II or IWM access changes one phase. A mask that energizes more than one new
    /// phase steps the lowest-numbered new phase.
    /// </param>
    /// <returns>What the stepper did with the head.</returns>
    DriveStepResult SetPhaseLines(int phaseMask);

    /// <summary>
    /// Asserts or releases the enable line. Does not spin the platter by itself;
    /// <see cref="ReadData"/> samples only while enable is asserted.
    /// </summary>
    /// <param name="enabled"><see langword="true"/> to assert enable.</param>
    void SetDriveEnable(bool enabled);

    /// <summary>
    /// Asserts or releases the write-request line.
    /// <see cref="WriteData"/> stores a nibble only while the line is asserted.
    /// </summary>
    /// <param name="asserted"><see langword="true"/> to request write mode.</param>
    void SetWriteRequest(bool asserted);

    /// <summary>
    /// Clocks one nibble onto the write-data line.
    /// </summary>
    /// <param name="data">The nibble to store under the head.</param>
    /// <param name="now">
    /// Scheduler time for the strobe, or <see langword="null"/> when no clock is wired.
    /// A null clock stores at the current spin position and does not apply settle or self-sync carry.
    /// </param>
    /// <returns>
    /// Whether the nibble was stored and whether the track cache was loaded for this strobe.
    /// A clear write-request line, an empty or write-protected mechanism, or a strobe inside
    /// the settle window leaves the track unchanged.
    /// </returns>
    /// <remarks>
    /// Enable is not consulted. The Disk II strobe is issued by the host only while its
    /// write latch (Q7) is high, including when the motor flag is clear, and this method
    /// preserves that rule.
    /// </remarks>
    DriveWriteResult WriteData(byte data, Cycle? now);

    /// <summary>
    /// Samples the read-data line.
    /// </summary>
    /// <param name="now">
    /// Scheduler time used to advance the platter, or <see langword="null"/> when no clock is wired.
    /// A null clock returns the nibble under the head without spinning and without applying settle.
    /// </param>
    /// <returns>
    /// <see cref="DriveReadKind.Disabled"/> when enable is clear;
    /// <see cref="DriveReadKind.NoMedia"/> when the mechanism is empty;
    /// <see cref="DriveReadKind.Settling"/> when <paramref name="now"/> is still inside the host-armed settle window;
    /// otherwise the nibble under the head.
    /// </returns>
    DriveReadSample ReadData(Cycle? now);
}