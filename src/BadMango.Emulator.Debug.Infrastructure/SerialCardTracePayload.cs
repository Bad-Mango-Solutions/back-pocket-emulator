// <copyright file="SerialCardTracePayload.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Debug.Abstractions;

/// <summary>
/// PocketSerial debug-trace state and ring for <c>serial trace</c>.
/// </summary>
/// <param name="Slot">The slot that holds the card.</param>
/// <param name="Enabled"><see langword="true"/> when recording is on.</param>
/// <param name="Entries">The ring in chronological order.</param>
public sealed record SerialCardTracePayload(
    int Slot,
    bool Enabled,
    IReadOnlyList<SerialTraceEntryPayload> Entries);