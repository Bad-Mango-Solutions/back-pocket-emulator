// <copyright file="MountedDiskRegistry.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Core.Drives;
using BadMango.Emulator.Storage.Formats;
using BadMango.Emulator.Storage.Media;

/// <summary>
/// Tracks the <see cref="DiskImageOpenResult"/> handles owned by the debug-console
/// <c>disk insert</c> path so that the underlying file backends are released on eject,
/// re-mount, or context teardown instead of leaking until process exit.
/// </summary>
/// <remarks>
/// <para>
/// The runtime <c>disk insert</c> subcommand opens an image through
/// <see cref="DiskImageFactory.Open"/> and mounts the resulting media into a live
/// controller. The <see cref="DiskImageOpenResult"/> owns the underlying storage backend
/// (and therefore the open <see cref="FileStream"/>); disposing it closes the file.
/// Because the controller keeps the media reference for the lifetime of the mount, the
/// result cannot simply be wrapped in <c>using</c>: the file must stay open until the
/// medium is ejected or the debug context is torn down.
/// </para>
/// <para>
/// Entries are keyed by a <see cref="ControllerAddress"/> plus the zero-based profile
/// unit index. One open result may be published under every address of that controller,
/// so <c>6:1</c> and <c>driveport:1</c> release the same file. The integer overloads are
/// the logical-slot form of that key.
/// </para>
/// </remarks>
public sealed class MountedDiskRegistry : IDisposable
{
    private readonly Dictionary<(ControllerAddress Address, int DriveIndex), MountGroup> index = [];
    private readonly List<MountGroup> groups = [];
    private bool disposed;

    /// <summary>
    /// Gets the number of currently tracked mounts.
    /// </summary>
    /// <value>The count of open results, not the count of addresses that point at them.</value>
    public int Count => this.groups.Count;

    /// <summary>
    /// Gets a value indicating whether <see cref="Dispose"/> has been called.
    /// </summary>
    /// <remarks>
    /// Callers (notably the <c>disk eject</c> path) should consult this before invoking
    /// <see cref="Track(int, int, DiskImageOpenResult)"/> or <see cref="Release(int, int)"/> when they would
    /// otherwise translate a thrown <see cref="ObjectDisposedException"/> into an emulator crash.
    /// The Disk II hardware itself has no latch interlock — opening the door during a read is always
    /// permitted (just unsafe for the data) — so eject paths must remain crash-free even
    /// when the surrounding registry has already been torn down.
    /// </remarks>
    /// <value><see langword="true"/> once <see cref="Dispose"/> has run.</value>
    public bool IsDisposed => this.disposed;

    /// <summary>
    /// Records <paramref name="open"/> for a logical slot and drive index.
    /// </summary>
    /// <param name="slot">Logical slot in <see cref="PeripheralSlots.Minimum"/>..<see cref="PeripheralSlots.Maximum"/>.</param>
    /// <param name="driveIndex">Zero-based profile unit index.</param>
    /// <param name="open">The open result whose lifetime should follow this mount.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="open"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="slot"/> is outside the peripheral range.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the registry has already been disposed.</exception>
    public void Track(int slot, int driveIndex, DiskImageOpenResult open)
        => this.Track([new LogicalSlotAddress(slot)], driveIndex, open);

    /// <summary>
    /// Records <paramref name="open"/> under every address in <paramref name="addresses"/>.
    /// A prior open result at any of those keys is disposed once.
    /// </summary>
    /// <param name="addresses">The controller addresses that should find this mount.</param>
    /// <param name="driveIndex">Zero-based profile unit index.</param>
    /// <param name="open">The open result whose lifetime should follow this mount.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="addresses"/> or <paramref name="open"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="addresses"/> is empty.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the registry has already been disposed.</exception>
    public void Track(IReadOnlyList<ControllerAddress> addresses, int driveIndex, DiskImageOpenResult open)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        ArgumentNullException.ThrowIfNull(open);
        ObjectDisposedException.ThrowIf(this.disposed, this);
        if (addresses.Count == 0)
        {
            throw new ArgumentException("At least one controller address is required.", nameof(addresses));
        }

        var priors = new HashSet<MountGroup>(ReferenceEqualityComparer.Instance);
        foreach (ControllerAddress address in addresses)
        {
            ArgumentNullException.ThrowIfNull(address);
            if (this.index.TryGetValue((address, driveIndex), out MountGroup? prior))
            {
                priors.Add(prior);
            }
        }

        foreach (MountGroup prior in priors)
        {
            this.RemoveGroup(prior, dispose: !ReferenceEquals(prior.Open, open));
        }

        var group = new MountGroup(open, [.. addresses], driveIndex);
        this.groups.Add(group);
        foreach (ControllerAddress address in group.Addresses)
        {
            this.index[(address, driveIndex)] = group;
        }
    }

    /// <summary>
    /// Attempts to retrieve the open result tracked for a logical slot without removing it.
    /// </summary>
    /// <param name="slot">Logical slot.</param>
    /// <param name="driveIndex">Zero-based profile unit index.</param>
    /// <param name="open">The tracked open result, or <see langword="null"/> when no entry exists.</param>
    /// <returns><see langword="true"/> when a tracked entry was found.</returns>
    public bool TryGet(int slot, int driveIndex, out DiskImageOpenResult? open)
    {
        if (slot < PeripheralSlots.Minimum || slot > PeripheralSlots.Maximum)
        {
            open = null;
            return false;
        }

        return this.TryGet(new LogicalSlotAddress(slot), driveIndex, out open);
    }

    /// <summary>
    /// Attempts to retrieve the open result tracked for <paramref name="address"/> without removing it.
    /// </summary>
    /// <param name="address">The controller address used at mount time, or any sibling address of that mount.</param>
    /// <param name="driveIndex">Zero-based profile unit index.</param>
    /// <param name="open">The tracked open result, or <see langword="null"/> when no entry exists.</param>
    /// <returns><see langword="true"/> when a tracked entry was found.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="address"/> is <see langword="null"/>.</exception>
    public bool TryGet(ControllerAddress address, int driveIndex, out DiskImageOpenResult? open)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (this.disposed)
        {
            open = null;
            return false;
        }

        if (!this.index.TryGetValue((address, driveIndex), out MountGroup? group))
        {
            open = null;
            return false;
        }

        open = group.Open;
        return true;
    }

    /// <summary>
    /// Attempts to find a mounted image whose resolved source path matches <paramref name="path"/>.
    /// </summary>
    /// <param name="path">Resolved image path to match.</param>
    /// <param name="slot">The logical slot containing the mounted image.</param>
    /// <param name="driveIndex">The zero-based profile unit index containing the mounted image.</param>
    /// <param name="open">The tracked open result, or <see langword="null"/> when not found.</param>
    /// <returns>
    /// <see langword="true"/> when a mounted image matches and one of its addresses is a logical slot.
    /// An alias-only mount returns <see langword="false"/> here; use
    /// <see cref="TryGetByPath(string, out ControllerAddress?, out int, out DiskImageOpenResult?)"/>.
    /// </returns>
    public bool TryGetByPath(string path, out int slot, out int driveIndex, out DiskImageOpenResult? open)
    {
        slot = 0;
        if (!this.TryGetByPath(path, out ControllerAddress? address, out driveIndex, out open) || address is null)
        {
            return false;
        }

        if (!this.index.TryGetValue((address, driveIndex), out MountGroup? group))
        {
            return false;
        }

        foreach (ControllerAddress candidate in group.Addresses)
        {
            if (candidate is LogicalSlotAddress logical)
            {
                slot = logical.Slot;
                return true;
            }
        }

        open = null;
        driveIndex = 0;
        return false;
    }

    /// <summary>
    /// Attempts to find a mounted image whose resolved source path matches <paramref name="path"/>.
    /// </summary>
    /// <param name="path">Resolved image path to match.</param>
    /// <param name="address">
    /// A logical-slot address when the mount has one; otherwise the first address the mount was tracked under.
    /// </param>
    /// <param name="driveIndex">The zero-based profile unit index containing the mounted image.</param>
    /// <param name="open">The tracked open result, or <see langword="null"/> when not found.</param>
    /// <returns><see langword="true"/> when a mounted image matches.</returns>
    public bool TryGetByPath(string path, out ControllerAddress? address, out int driveIndex, out DiskImageOpenResult? open)
    {
        address = null;
        driveIndex = 0;
        open = null;
        if (this.disposed)
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        foreach (MountGroup group in this.groups)
        {
            string mountedPath;
            try
            {
                mountedPath = Path.GetFullPath(group.Open.Path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!string.Equals(mountedPath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            address = PreferredAddress(group);
            driveIndex = group.DriveIndex;
            open = group.Open;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Disposes and removes the open result tracked for a logical slot.
    /// </summary>
    /// <param name="slot">Logical slot.</param>
    /// <param name="driveIndex">Zero-based profile unit index.</param>
    /// <returns><see langword="true"/> when an entry was disposed and removed.</returns>
    public bool Release(int slot, int driveIndex)
    {
        if (slot < PeripheralSlots.Minimum || slot > PeripheralSlots.Maximum)
        {
            return false;
        }

        return this.Release(new LogicalSlotAddress(slot), driveIndex);
    }

    /// <summary>
    /// Disposes and removes the open result tracked for <paramref name="address"/>.
    /// Sibling addresses of the same mount are removed with it.
    /// </summary>
    /// <param name="address">Any address the mount was tracked under.</param>
    /// <param name="driveIndex">Zero-based profile unit index.</param>
    /// <returns><see langword="true"/> when an entry was disposed and removed.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="address"/> is <see langword="null"/>.</exception>
    public bool Release(ControllerAddress address, int driveIndex)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (this.disposed)
        {
            return false;
        }

        if (!this.index.TryGetValue((address, driveIndex), out MountGroup? group))
        {
            return false;
        }

        this.RemoveGroup(group, dispose: true);
        return true;
    }

    /// <summary>
    /// Disposes every retained open result and clears the registry, but keeps the
    /// registry usable for subsequent <see cref="Track(int, int, DiskImageOpenResult)"/> calls. Intended for use when
    /// the underlying machine is being detached and re-attached without tearing down
    /// the surrounding <see cref="DebugContext"/>.
    /// </summary>
    public void Clear()
    {
        if (this.disposed)
        {
            return;
        }

        foreach (MountGroup group in this.groups)
        {
            group.Open.Dispose();
        }

        this.groups.Clear();
        this.index.Clear();
    }

    /// <summary>
    /// Disposes every retained open result, releasing every file handle the registry owns.
    /// Subsequent <see cref="Track(int, int, DiskImageOpenResult)"/> calls throw <see cref="ObjectDisposedException"/>.
    /// </summary>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        foreach (MountGroup group in this.groups)
        {
            group.Open.Dispose();
        }

        this.groups.Clear();
        this.index.Clear();
    }

    private static ControllerAddress PreferredAddress(MountGroup group)
    {
        foreach (ControllerAddress candidate in group.Addresses)
        {
            if (candidate is LogicalSlotAddress)
            {
                return candidate;
            }
        }

        return group.Addresses[0];
    }

    private void RemoveGroup(MountGroup group, bool dispose)
    {
        this.groups.Remove(group);
        foreach (ControllerAddress address in group.Addresses)
        {
            if (this.index.TryGetValue((address, group.DriveIndex), out MountGroup? current)
                && ReferenceEquals(current, group))
            {
                this.index.Remove((address, group.DriveIndex));
            }
        }

        if (dispose)
        {
            group.Open.Dispose();
        }
    }

    private sealed class MountGroup(DiskImageOpenResult open, ControllerAddress[] addresses, int driveIndex)
    {
        public DiskImageOpenResult Open { get; } = open;

        public ControllerAddress[] Addresses { get; } = addresses;

        public int DriveIndex { get; } = driveIndex;
    }
}