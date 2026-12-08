// <copyright file="IMachineIoSession.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

using BadMango.Emulator.Core.Configuration;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Devices;

/// <summary>
/// Defines machine I/O helpers for screen, keyboard, and removable-disk workflows.
/// </summary>
public interface IMachineIoSession
{
    /// <summary>
    /// Gets the current text-screen snapshot from the machine's video/text model.
    /// </summary>
    /// <returns>The current text-screen snapshot.</returns>
    ScreenTextSnapshot GetScreenText();

    /// <summary>
    /// Gets the current video soft-switch state.
    /// </summary>
    /// <returns>The current video state.</returns>
    VideoStateSnapshot GetVideoState();

    /// <summary>
    /// Queues keys for typed input.
    /// </summary>
    /// <param name="text">The text to queue.</param>
    /// <returns>A receipt describing accepted and skipped characters.</returns>
    TypeKeysReceipt TypeKeys(string text);

    /// <summary>
    /// Mounts a disk image into the selected removable drive.
    /// </summary>
    /// <param name="slot">The logical slot (1-7). Resolved through the disk-controller registry.</param>
    /// <param name="drive">The profile unit id (1-based).</param>
    /// <param name="path">The image path (literal or resolver-supported scheme).</param>
    /// <param name="writeProtect">Whether to open the image read-only.</param>
    void MountDisk(int slot, int drive, string path, bool writeProtect = false);

    /// <summary>
    /// Mounts a disk image into the selected removable drive.
    /// </summary>
    /// <param name="slot">The logical slot (1-7). Resolved through the disk-controller registry.</param>
    /// <param name="drive">The profile unit id (1-based).</param>
    /// <param name="path">The image path (literal or resolver-supported scheme).</param>
    /// <param name="writeProtect">Whether to open the image read-only.</param>
    /// <param name="force">Whether to override DrivePort busy-lock checks.</param>
    void MountDisk(int slot, int drive, string path, bool writeProtect, bool force);

    /// <summary>
    /// Mounts a disk image into the drive set bound to <paramref name="address"/>.
    /// </summary>
    /// <param name="address">A logical slot, a profile alias, or a later address form.</param>
    /// <param name="unit">The profile unit id (1-based).</param>
    /// <param name="path">The image path (literal or resolver-supported scheme).</param>
    /// <param name="writeProtect">Whether to open the image read-only.</param>
    void MountDisk(ControllerAddress address, int unit, string path, bool writeProtect = false);

    /// <summary>
    /// Mounts a disk image into the drive set bound to <paramref name="address"/>.
    /// </summary>
    /// <param name="address">A logical slot, a profile alias, or a later address form.</param>
    /// <param name="unit">The profile unit id (1-based).</param>
    /// <param name="path">The image path (literal or resolver-supported scheme).</param>
    /// <param name="writeProtect">Whether to open the image read-only.</param>
    /// <param name="force">Whether to override DrivePort busy-lock checks.</param>
    void MountDisk(ControllerAddress address, int unit, string path, bool writeProtect, bool force);

    /// <summary>
    /// Unmounts or ejects the disk image from the selected drive.
    /// </summary>
    /// <param name="slot">The logical slot (1-7). Resolved through the disk-controller registry.</param>
    /// <param name="drive">The profile unit id (1-based).</param>
    /// <param name="kind">
    /// How to eject. The two-argument call is <see cref="EjectKind.Unmount"/>.
    /// On Disk II every kind is the existing unmount. On a 3.5" or block-mode 5.25" unit,
    /// <see cref="EjectKind.Unmount"/> and <see cref="EjectKind.Soft"/> are the soft eject and
    /// <see cref="EjectKind.Force"/> is the paperclip. A non-removable unit throws for every kind.
    /// </param>
    /// <returns>
    /// A receipt for the successful eject. <see cref="DiskEjectReceipt.RecoveryMessage"/> is set
    /// when a block unit's image file was already closed and the drive was still marked empty.
    /// That case is success: the unit is empty and the registry entry is released.
    /// </returns>
    /// <remarks>
    /// Disk II unmount flushes pending writes, releases the image, and leaves the drive empty.
    /// A flush failure is reported and the image stays mounted. Soft eject of a busy block unit
    /// leaves the media mounted. Force eject of a block unit drops the media even when flush throws.
    /// While the machine is running, the mounted file stays open until the controller's deferred
    /// finish has flushed and dropped the media.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The drive is empty, the slot has no disk controller, the unit is not removable,
    /// or pending writes could not be flushed.
    /// </exception>
    DiskEjectReceipt EjectDisk(int slot, int drive, EjectKind kind = EjectKind.Unmount);

    /// <summary>
    /// Unmounts or ejects the disk image bound to <paramref name="address"/>.
    /// </summary>
    /// <param name="address">A logical slot, a profile alias, or a later address form.</param>
    /// <param name="unit">The profile unit id (1-based).</param>
    /// <param name="kind">How to eject. See <see cref="EjectDisk(int, int, EjectKind)"/>.</param>
    /// <returns>A receipt for the successful eject.</returns>
    DiskEjectReceipt EjectDisk(ControllerAddress address, int unit, EjectKind kind = EjectKind.Unmount);

    /// <summary>
    /// Flushes pending writes for a Disk II drive or a block unit. The medium stays mounted.
    /// </summary>
    /// <param name="slot">The logical slot (1-7). Resolved through the disk-controller registry.</param>
    /// <param name="drive">The profile unit id (1-based).</param>
    /// <exception cref="InvalidOperationException">
    /// The slot is empty, the card is not storage, the drive is empty, or the flush failed.
    /// </exception>
    void FlushDisk(int slot, int drive);

    /// <summary>
    /// Flushes pending writes for the drive set bound to <paramref name="address"/>. The medium stays mounted.
    /// </summary>
    /// <param name="address">A logical slot, a profile alias, or a later address form.</param>
    /// <param name="unit">The profile unit id (1-based).</param>
    void FlushDisk(ControllerAddress address, int unit);

    /// <summary>
    /// Lists registered disk controllers, plus slot cards that expose drives but have not registered.
    /// </summary>
    /// <returns>The live controller and drive list. A per-drive failure is a row with <see cref="DiskDriveSnapshot.Error"/> set.</returns>
    IReadOnlyList<DiskControllerSnapshot> ListDisks();

    /// <summary>
    /// Sets the runtime mode for a DrivePort <c>floppy525</c> profile unit.
    /// </summary>
    /// <param name="slot">The logical slot (1-7). Resolved through the disk-controller registry.</param>
    /// <param name="drive">The profile unit id (1-based).</param>
    /// <param name="mode">The requested runtime mode.</param>
    /// <param name="force">Whether to override DrivePort busy-lock checks.</param>
    /// <returns>The resolved active mode after the switch.</returns>
    Floppy525Mode SetDiskMode(int slot, int drive, Floppy525Mode mode, bool force = false);

    /// <summary>
    /// Sets the runtime mode for a DrivePort <c>floppy525</c> profile unit.
    /// </summary>
    /// <param name="address">A logical slot, a profile alias, or a later address form.</param>
    /// <param name="unit">The profile unit id (1-based).</param>
    /// <param name="mode">The requested runtime mode.</param>
    /// <param name="force">Whether to override DrivePort busy-lock checks.</param>
    /// <returns>The resolved active mode after the switch.</returns>
    Floppy525Mode SetDiskMode(ControllerAddress address, int unit, Floppy525Mode mode, bool force = false);

    /// <summary>
    /// Attempts to read the offered and active modes for a DrivePort floppy525 profile unit.
    /// </summary>
    /// <param name="slot">The slot number.</param>
    /// <param name="drive">The 1-based profile unit number.</param>
    /// <param name="offeredMode">The offered mount mode.</param>
    /// <param name="activeMode">The active runtime mode.</param>
    /// <returns><see langword="true"/> when the modes are available.</returns>
    bool TryGetDiskModes(int slot, int drive, out Floppy525Mode offeredMode, out Floppy525Mode activeMode);

    /// <summary>
    /// Attempts to read the offered and active modes for a DrivePort floppy525 profile unit.
    /// </summary>
    /// <param name="address">The controller address.</param>
    /// <param name="drive">The 1-based profile unit number.</param>
    /// <param name="offeredMode">The offered mount mode.</param>
    /// <param name="activeMode">The active runtime mode.</param>
    /// <returns><see langword="true"/> when the modes are available.</returns>
    bool TryGetDiskModes(ControllerAddress address, int drive, out Floppy525Mode offeredMode, out Floppy525Mode activeMode);

    /// <summary>
    /// Steps execution until the text screen matches a pattern, or the wait stops for another reason.
    /// </summary>
    /// <param name="regexPattern">The regular-expression pattern to match. The match has a timeout.</param>
    /// <param name="budget">The execution budget.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// A result whose <see cref="ScreenTextWaitResult.Reason"/> is <see cref="ScreenTextWaitReason.Matched"/>
    /// or the reason the wait stopped. Step failures are <see cref="ScreenTextWaitReason.Faulted"/>
    /// and keep the exception.
    /// </returns>
    /// <remarks>
    /// The screen is checked about once per frame (17,030 cycles), not after every instruction.
    /// </remarks>
    ScreenTextWaitResult WaitForScreenText(string regexPattern, RunBudget budget, CancellationToken cancellationToken = default);
}