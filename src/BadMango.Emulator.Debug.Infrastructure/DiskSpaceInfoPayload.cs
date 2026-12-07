// <copyright file="DiskSpaceInfoPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// Used, free, and total space from <c>IAppleFileSystem.Allocation</c>.
/// </summary>
/// <param name="UsedUnits">Units the volume bitmap marks used.</param>
/// <param name="FreeUnits">Units the volume bitmap marks free.</param>
/// <param name="TotalUnits">Used plus free.</param>
/// <param name="BytesPerUnit">512 for a ProDOS or Pascal block, 256 for a DOS 3.3 sector.</param>
/// <param name="Unit"><c>block</c> or <c>sector</c>.</param>
/// <param name="Used">The friendly used size and unit count, such as <c>100K (200 blocks)</c>.</param>
/// <param name="Free">The friendly free size and unit count.</param>
/// <param name="Total">The friendly total size and unit count.</param>
public sealed record DiskSpaceInfoPayload(
    int UsedUnits,
    int FreeUnits,
    int TotalUnits,
    int BytesPerUnit,
    string Unit,
    string Used,
    string Free,
    string Total);