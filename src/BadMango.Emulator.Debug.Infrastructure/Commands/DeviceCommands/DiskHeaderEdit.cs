// <copyright file="DiskHeaderEdit.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

/// <summary>
/// One contiguous file patch.
/// </summary>
/// <param name="Block">Volume block, or <see langword="null"/> for the 2MG header.</param>
/// <param name="Offset">Offset within the block, or the file offset of a header field.</param>
/// <param name="FileOffset">Absolute file offset.</param>
/// <param name="OldBytes">Bytes currently in the file.</param>
/// <param name="NewBytes">Replacement bytes. The length matches <paramref name="OldBytes"/>.</param>
/// <param name="Description">What the patch changes.</param>
internal sealed record DiskHeaderEdit(
    int? Block,
    int Offset,
    int FileOffset,
    byte[] OldBytes,
    byte[] NewBytes,
    string Description);