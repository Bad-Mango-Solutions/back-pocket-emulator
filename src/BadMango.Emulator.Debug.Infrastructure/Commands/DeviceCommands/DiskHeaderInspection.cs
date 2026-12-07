// <copyright file="DiskHeaderInspection.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Infrastructure.Commands.DeviceCommands;

using BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// The read-only findings and the byte patches a repair would apply.
/// </summary>
/// <param name="Check">The findings for the original bytes.</param>
/// <param name="Edits">Data-safe patches. Nothing has been written.</param>
/// <param name="Notes">Notes that are not findings, including bitmap blocks left allocated.</param>
internal sealed record DiskHeaderInspection(
    DiskHeaderCheckPayload Check,
    IReadOnlyList<DiskHeaderEdit> Edits,
    IReadOnlyList<string> Notes);