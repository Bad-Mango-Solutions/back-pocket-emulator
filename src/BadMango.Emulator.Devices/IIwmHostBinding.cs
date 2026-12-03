// <copyright file="IIwmHostBinding.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Devices;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// What a later driveport card or motherboard device calls to attach an
/// <see cref="IwmRegisterBlock"/> and to hand it drives and a clock.
/// </summary>
/// <remarks>
/// The register block has no slot number and does not install itself. The host maps
/// the handlers from <see cref="AttachToIoPage"/> onto a slot page or, later, a fixed
/// motherboard range such as <c>$C0E0</c>. This interface does not perform that mapping,
/// and it does not register a profile type or a <see cref="DeviceFactoryRegistry"/> entry.
/// </remarks>
public interface IIwmHostBinding
{
    /// <summary>
    /// Copies the 16 soft-switch handlers into <paramref name="handlers"/>.
    /// </summary>
    /// <param name="handlers">The host's 16-byte I/O page fragment. The host installs it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="handlers"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// The handlers decode the low four bits of the page offset the dispatcher passes, so
    /// the same block can sit at <c>$C0n0</c> or <c>$C0E0</c> without knowing which.
    /// </remarks>
    void AttachToIoPage(SlotIOHandlers handlers);

    /// <summary>
    /// Supplies the 5.25" mechanisms this block drives. At most <see cref="IwmRegisterBlock.DriveCountValue"/>.
    /// </summary>
    /// <param name="drives">
    /// Drive 1, then an optional drive 2. An empty list detaches every mechanism.
    /// A third drive is rejected. The two entries must be distinct instances.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="drives"/> is <see langword="null"/>, or an entry is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="drives"/> contains more than two mechanisms.
    /// </exception>
    /// <exception cref="ArgumentException">The same instance is supplied twice.</exception>
    /// <remarks>
    /// There is no daisy-chain tail and no SmartPort unit behind these two drives.
    /// Replacing the set flushes the previous mechanisms and releases their enable lines.
    /// When the motor output is still asserted, enable is applied to whichever of the new
    /// mechanisms is selected.
    /// </remarks>
    void SupplyDrives(IReadOnlyList<Drive525> drives);

    /// <summary>
    /// Binds the scheduler that times the Disk II motor-off hold and the settle windows.
    /// </summary>
    /// <param name="context">
    /// The host event context, or <see langword="null"/> to drop the clock. With no clock
    /// the motor stops on the motor-off access, matching <see cref="DiskIIController"/>
    /// before <c>Initialize</c>.
    /// </param>
    /// <remarks>
    /// A pending motor-off hold belongs to the previous scheduler. Rebinding cancels that
    /// hold and stops the platter on this call. The host should bind once from its own
    /// initialize path and call <see cref="Reset"/> or pass <see langword="null"/> before
    /// the scheduler goes away.
    /// </remarks>
    void BindClock(IEventContext? context);

    /// <summary>
    /// Power-on reset. Forces Disk II-compatible mode and mechanically resets every supplied drive.
    /// </summary>
    /// <remarks>
    /// The mode register is cleared even when it was written. Drive 1 is selected, the motor
    /// and Q6/Q7 are off, the data latch and the write latch are cleared, and each mechanism
    /// returns to quarter-track 0. The one-second motor-off hold is cancelled rather than allowed to expire.
    /// <see cref="IResetReceiver.OnResetAsserted"/> is the RESET' line and keeps the head
    /// position and the data latch.
    /// </remarks>
    void Reset();
}