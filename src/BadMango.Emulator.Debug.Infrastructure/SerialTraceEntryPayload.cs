// <copyright file="SerialTraceEntryPayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// One PocketSerial debug-trace sample.
/// </summary>
/// <param name="Cycle">The machine cycle of the sample.</param>
/// <param name="AddressOrLine">A <c>$C0nX</c> address or a line name.</param>
/// <param name="Direction"><c>read</c>, <c>write</c>, or <c>line</c>.</param>
/// <param name="Value">The register byte, or 1/0 for a line.</param>
public sealed record SerialTraceEntryPayload(
    ulong Cycle,
    string AddressOrLine,
    string Direction,
    byte Value);