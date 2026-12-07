// <copyright file="DiskHeaderPatchPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// One data-safe byte patch from <c>disk repair</c>.
/// </summary>
/// <param name="Block">Volume block, or <see langword="null"/> for the 2MG header.</param>
/// <param name="Offset">Offset within the block, or the file offset of a 2MG field.</param>
/// <param name="FileOffset">Absolute file offset of the first byte.</param>
/// <param name="OldHex">Uppercase hex of the bytes now on disk, without separators.</param>
/// <param name="NewHex">Uppercase hex of the replacement bytes, without separators.</param>
/// <param name="Description">What the patch changes.</param>
public sealed record DiskHeaderPatchPayload(
    int? Block,
    int Offset,
    int FileOffset,
    string OldHex,
    string NewHex,
    string Description);