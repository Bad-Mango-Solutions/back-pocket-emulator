// <copyright file="D64PartitionMapping.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Emulation.Cpu;

using BadMango.Emulator.Bus;
using BadMango.Emulator.Bus.Interfaces;

/// <summary>
/// Milestone 1 flat guest mapping for one partition.
/// </summary>
internal sealed class D64PartitionMapping
{
    private readonly Dictionary<int, D64PageMapping> pages = [];
    private readonly byte[]? identityBytes;
    private readonly IMemoryBus? bus;

    /// <summary>
    /// Initializes a new instance of the <see cref="D64PartitionMapping"/> class over identity-mapped guest bytes.
    /// </summary>
    /// <param name="guestBytes">The identity-mapped guest memory.</param>
    public D64PartitionMapping(byte[] guestBytes)
    {
        ArgumentNullException.ThrowIfNull(guestBytes);
        identityBytes = guestBytes;
        HostPageCount = Math.Max(1, (guestBytes.Length + D64Constants.MappingPageSize - 1) / D64Constants.MappingPageSize);
        GuestPageCount = HostPageCount;
        InstallIdentity();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="D64PartitionMapping"/> class over a partition bus.
    /// </summary>
    /// <param name="memoryBus">The partition bus.</param>
    public D64PartitionMapping(IMemoryBus memoryBus)
    {
        ArgumentNullException.ThrowIfNull(memoryBus);
        bus = memoryBus;
        HostPageCount = memoryBus.PageCount;
        GuestPageCount = memoryBus.PageCount;
        InstallIdentityFromBus();
    }

    /// <summary>Gets the guest page count.</summary>
    public int GuestPageCount { get; }

    /// <summary>Gets the host physical page count.</summary>
    public int HostPageCount { get; }

    /// <summary>
    /// Determines whether every byte of a guest range is mapped.
    /// </summary>
    /// <param name="guestAddress">The starting guest address.</param>
    /// <param name="length">The byte length.</param>
    /// <returns><see langword="true"/> when the whole range is mapped.</returns>
    public bool IsRangeMapped(ulong guestAddress, ulong length)
    {
        if (length == 0)
        {
            return true;
        }

        ulong last = guestAddress + length - 1;
        if (last < guestAddress)
        {
            return false;
        }

        int firstPage = (int)(guestAddress / D64Constants.MappingPageSize);
        int lastPage = (int)(last / D64Constants.MappingPageSize);
        for (int page = firstPage; page <= lastPage; page++)
        {
            if (!pages.ContainsKey(page))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Determines whether every byte of a guest range is mapped and allows the requested access.
    /// </summary>
    /// <param name="guestAddress">The starting guest address.</param>
    /// <param name="length">The byte length.</param>
    /// <param name="write">Whether the access is a store.</param>
    /// <returns><see langword="true"/> when the whole range can be accessed.</returns>
    public bool IsRangeAccessible(ulong guestAddress, ulong length, bool write)
    {
        if (length == 0)
        {
            return true;
        }

        if (!IsRangeMapped(guestAddress, length))
        {
            return false;
        }

        ulong last = guestAddress + length - 1;
        int firstPage = (int)(guestAddress / D64Constants.MappingPageSize);
        int lastPage = (int)(last / D64Constants.MappingPageSize);
        uint required = write ? 2u : 1u;
        for (int page = firstPage; page <= lastPage; page++)
        {
            if (!pages.TryGetValue(page, out D64PageMapping mapping) || (mapping.Permissions & required) == 0)
            {
                return false;
            }

            if (write && !IsHostWritable(mapping.HostPageAddress))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Reads one mapped guest byte without requiring the read permission bit.
    /// </summary>
    /// <param name="guestAddress">The guest address.</param>
    /// <param name="value">The byte when the read succeeds.</param>
    /// <returns><see langword="true"/> when the byte is mapped.</returns>
    public bool TryPeekByte(ulong guestAddress, out byte value)
    {
        value = 0;
        int guestPage = (int)(guestAddress / D64Constants.MappingPageSize);
        if (!pages.TryGetValue(guestPage, out D64PageMapping mapping))
        {
            return false;
        }

        ulong hostAddress = mapping.HostPageAddress + (guestAddress % D64Constants.MappingPageSize);
        return TryReadHostByte(hostAddress, out value);
    }

    /// <summary>
    /// Writes one mapped guest byte without requiring the write permission bit.
    /// </summary>
    /// <param name="guestAddress">The guest address.</param>
    /// <param name="value">The byte to write.</param>
    /// <returns><see langword="true"/> when the host write succeeds.</returns>
    public bool TryPokeByte(ulong guestAddress, byte value)
    {
        int guestPage = (int)(guestAddress / D64Constants.MappingPageSize);
        if (!pages.TryGetValue(guestPage, out D64PageMapping mapping))
        {
            return false;
        }

        ulong hostAddress = mapping.HostPageAddress + (guestAddress % D64Constants.MappingPageSize);
        return TryWriteHostByte(hostAddress, value);
    }

    /// <summary>
    /// Reads one mapped guest byte.
    /// </summary>
    /// <param name="guestAddress">The guest address.</param>
    /// <param name="value">The byte when the read succeeds.</param>
    /// <returns><see langword="true"/> when the byte is mapped and readable.</returns>
    public bool TryReadByte(ulong guestAddress, out byte value)
    {
        value = 0;
        if (!TryTranslate(guestAddress, out ulong hostAddress, write: false))
        {
            return false;
        }

        return TryReadHostByte(hostAddress, out value);
    }

    /// <summary>
    /// Writes one mapped guest byte.
    /// </summary>
    /// <param name="guestAddress">The guest address.</param>
    /// <param name="value">The byte to write.</param>
    /// <returns><see langword="true"/> when the byte is mapped and writable.</returns>
    public bool TryWriteByte(ulong guestAddress, byte value)
    {
        if (!TryTranslate(guestAddress, out ulong hostAddress, write: true))
        {
            return false;
        }

        return TryWriteHostByte(hostAddress, value);
    }

    /// <summary>
    /// Maps or remaps one guest page.
    /// </summary>
    /// <param name="guestPageAddress">The 4 KB-aligned guest address.</param>
    /// <param name="hostPageAddress">The 4 KB-aligned host physical address.</param>
    /// <param name="permissions">Permission bits 0–3.</param>
    /// <returns><see langword="true"/> when the mapping was installed.</returns>
    public bool TryMap(ulong guestPageAddress, ulong hostPageAddress, uint permissions)
    {
        int guestPage = (int)(guestPageAddress / D64Constants.MappingPageSize);
        int hostPage = (int)(hostPageAddress / D64Constants.MappingPageSize);
        if (guestPage < 0 || guestPage >= GuestPageCount || hostPage < 0 || hostPage >= HostPageCount)
        {
            return false;
        }

        if (bus is not null)
        {
            PageEntry hostEntry = bus.GetPageEntry((Addr)hostPageAddress);
            if (hostEntry.Target is null)
            {
                return false;
            }

            bus.MapPage(
                guestPage,
                hostEntry with
                {
                    Perms = ToPagePerms(permissions),
                    PhysicalBase = hostEntry.PhysicalBase,
                });
        }
        else if (identityBytes is not null && hostPageAddress + (ulong)D64Constants.MappingPageSize > (ulong)identityBytes.Length
            && hostPageAddress >= (ulong)identityBytes.Length)
        {
            return false;
        }

        pages[guestPage] = new(hostPageAddress, permissions);
        return true;
    }

    /// <summary>
    /// Unmaps one guest page.
    /// </summary>
    /// <param name="guestPageAddress">The 4 KB-aligned guest address.</param>
    /// <returns><see langword="true"/> when a mapping was removed.</returns>
    public bool TryUnmap(ulong guestPageAddress)
    {
        int guestPage = (int)(guestPageAddress / D64Constants.MappingPageSize);
        if (!pages.Remove(guestPage))
        {
            return false;
        }

        bus?.MapPage(guestPage, default);
        return true;
    }

    /// <summary>
    /// Determines whether a guest page is currently mapped.
    /// </summary>
    /// <param name="guestPageAddress">The 4 KB-aligned guest address.</param>
    /// <returns><see langword="true"/> when the page is mapped.</returns>
    public bool IsPageMapped(ulong guestPageAddress) =>
        pages.ContainsKey((int)(guestPageAddress / D64Constants.MappingPageSize));

    private static PagePerms ToPagePerms(uint permissions)
    {
        PagePerms perms = PagePerms.None;
        if ((permissions & 1) != 0)
        {
            perms |= PagePerms.Read;
        }

        if ((permissions & 2) != 0)
        {
            perms |= PagePerms.Write;
        }

        if ((permissions & 4) != 0)
        {
            perms |= PagePerms.Execute;
        }

        return perms;
    }

    private void InstallIdentity()
    {
        for (int page = 0; page < GuestPageCount; page++)
        {
            pages[page] = new((ulong)page * D64Constants.MappingPageSize, 0b1111);
        }
    }

    private void InstallIdentityFromBus()
    {
        if (bus is null)
        {
            return;
        }

        for (int page = 0; page < GuestPageCount; page++)
        {
            PageEntry entry = bus.GetPageEntryByIndex(page);
            if (entry.Target is not null)
            {
                pages[page] = new((ulong)page * D64Constants.MappingPageSize, 0b1111);
            }
        }
    }

    private bool TryTranslate(ulong guestAddress, out ulong hostAddress, bool write)
    {
        hostAddress = 0;
        int guestPage = (int)(guestAddress / D64Constants.MappingPageSize);
        if (!pages.TryGetValue(guestPage, out D64PageMapping mapping))
        {
            return false;
        }

        uint required = write ? 2u : 1u;
        if ((mapping.Permissions & required) == 0)
        {
            return false;
        }

        hostAddress = mapping.HostPageAddress + (guestAddress % D64Constants.MappingPageSize);
        return true;
    }

    private bool IsHostWritable(ulong hostPageAddress)
    {
        if (identityBytes is not null)
        {
            return hostPageAddress < (ulong)identityBytes.Length;
        }

        if (bus is null || hostPageAddress > uint.MaxValue)
        {
            return false;
        }

        PageEntry entry = bus.GetPageEntry((Addr)hostPageAddress);
        return entry.Target is not null && entry.CanWrite;
    }

    private bool TryReadHostByte(ulong hostAddress, out byte value)
    {
        value = 0;
        if (identityBytes is not null)
        {
            if (hostAddress >= (ulong)identityBytes.Length)
            {
                return false;
            }

            value = identityBytes[(int)hostAddress];
            return true;
        }

        if (bus is null || hostAddress > uint.MaxValue)
        {
            return false;
        }

        var access = new BusAccess(
            Address: (Addr)hostAddress,
            Value: 0,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DebugRead,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.NoSideEffects);
        BusResult<byte> result = bus.TryRead8(in access);
        if (!result.Ok)
        {
            return false;
        }

        value = result.Value;
        return true;
    }

    private bool TryWriteHostByte(ulong hostAddress, byte value)
    {
        if (identityBytes is not null)
        {
            if (hostAddress >= (ulong)identityBytes.Length)
            {
                return false;
            }

            identityBytes[(int)hostAddress] = value;
            return true;
        }

        if (bus is null || hostAddress > uint.MaxValue)
        {
            return false;
        }

        var access = new BusAccess(
            Address: (Addr)hostAddress,
            Value: value,
            WidthBits: 8,
            Mode: BusAccessMode.Decomposed,
            EmulationFlag: true,
            Intent: AccessIntent.DebugWrite,
            SourceId: 0,
            Cycle: 0,
            Flags: AccessFlags.NoSideEffects);
        return bus.TryWrite8(in access, value).Ok;
    }

    private readonly record struct D64PageMapping(ulong HostPageAddress, uint Permissions);
}