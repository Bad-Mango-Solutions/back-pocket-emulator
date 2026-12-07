// <copyright file="DiskHeaderFindingPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// One header finding from <c>disk check</c>.
/// </summary>
/// <param name="Code">Stable identifier, such as <c>prodos-eaea-signature</c>.</param>
/// <param name="Severity"><c>error</c>, <c>warning</c>, or <c>info</c>.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="Fix">The suggested repair. Report-only findings name that they are not patched.</param>
/// <param name="Block">ProDOS or Pascal block, or <see langword="null"/> for a container or DOS field.</param>
/// <param name="Offset">Byte offset within that block, or the file offset of a container field.</param>
public sealed record DiskHeaderFindingPayload(
    string Code,
    string Severity,
    string Message,
    string Fix,
    int? Block,
    int? Offset);